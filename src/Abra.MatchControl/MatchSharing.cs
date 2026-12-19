using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Abra.Shared;

namespace Abra.MatchControl
{
    /// <summary>
    /// Gives finished matches to others (docs/Sharing.md). A match is shared as a file the operator downloads and sends on, or it
    /// is sent to SHARE_MATCHES_URL, the live page of an arena that collects matches: with the button, or by itself with
    /// SHARE_MATCHES_AUTO=yes. What is shared is <see cref="SharedMatch"/>. With no settings nothing leaves ABRA.
    /// </summary>
    public sealed class MatchSharing : BackgroundService
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
        private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30), LongestWait = TimeSpan.FromHours(1);

        private readonly HttpClient _http;
        private readonly Func<List<MatchJob>> _matches;
        private readonly Func<MatchJob, string?> _pbn;
        private readonly ILogger _log;
        private readonly string _file;
        private readonly bool _wantsAuto;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly object _lock = new();
        private Kept _kept = new();
        private DateTime _notBefore = DateTime.MinValue;
        private TimeSpan _wait = TimeSpan.Zero;

        /// <param name="Run">How many times the match had been continued: one continued later is sent again.</param>
        /// <param name="Refused">Why the other side did not want it; null = it has it.</param>
        public sealed record Sent(int Run, DateTime AtUtc, string? Refused);

        private sealed class Kept
        {
            /// <summary>When sharing by itself was turned on. Matches that ended before are not sent.</summary>
            public DateTime? AutoSinceUtc { get; set; }
            public Dictionary<string, Sent> Matches { get; set; } = new();
        }

        public MatchSharing(MatchRunner runner, MatchRunnerOptions options, ILogger<MatchSharing> log)
            : this(Environment.GetEnvironmentVariable("SHARE_MATCHES_URL"), Environment.GetEnvironmentVariable("SHARE_MATCHES_AUTO"), options.DataDir,
                   runner.Snapshot, runner.MatchPbnPath, log, new SocketsHttpHandler { AllowAutoRedirect = false }) { }

        /// <summary>For the tests.</summary>
        internal MatchSharing(string? url, string? auto, string dataDir, Func<List<MatchJob>> matches, Func<MatchJob, string?> pbn, ILogger log, HttpMessageHandler handler)
        {
            (_matches, _pbn, _log) = (matches, pbn, log);
            _file = Path.Combine(dataDir, "shared-matches.json");
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
            _wantsAuto = auto?.Trim().ToLowerInvariant() is "yes" or "true" or "1" or "on";
            if (!string.IsNullOrWhiteSpace(url))
            {
                try
                {
                    SeatRobotTransport.RequireSecureTransport(url.Trim(), "SHARE_MATCHES_URL");
                    To = new Uri(url.Trim().TrimEnd('/') + "/api/shared-matches");
                }
                catch (Exception ex) when (ex is ArgumentException or UriFormatException) { Error = "SHARE_MATCHES_URL must be an https address, or one on your own network."; }
            }
            else if (_wantsAuto) Error = "SHARE_MATCHES_AUTO needs SHARE_MATCHES_URL: where to send the matches.";
            if (Error != null) _log.LogError("Matches are not shared: {Why}", Error);
            Load();
        }

        internal Uri? To { get; }
        public bool Auto => To != null && _wantsAuto;
        /// <summary>Why matches are not shared now; null = nothing is wrong.</summary>
        public string? Error { get; private set; }

        /// <summary>The matches that have been sent, as they are now.</summary>
        public Dictionary<string, Sent> Done()
        {
            var runs = _matches().ToDictionary(j => j.Id, j => j.Continued);
            lock (_lock) return _kept.Matches.Where(m => runs.TryGetValue(m.Key, out int run) && run == m.Value.Run).ToDictionary(m => m.Key, m => m.Value);
        }

        /// <summary>The match as it may be shared; null with the reason.</summary>
        private (SharedMatch.Match? Match, string? Why) Prepare(MatchJob job)
        {
            if (job.State != MatchState.Finished || job.Played is not > 0) return (null, "Only a finished match can be shared.");
            if (job.Recorded) return (null, "The match was played elsewhere and shown from a file: it is not yours to give away.");
            if (_pbn(job) is not { } path || !File.Exists(path)) return (null, "The match's PBN file is missing.");
            try { return SharedMatch.From(PbnBoardNumbers.Renumber(File.ReadAllText(path))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, ex.Message); }
        }

        /// <summary>The file to send to somebody: the match and a few words about it.</summary>
        public (byte[]? Zip, string Name, string? Why) Zip(MatchJob job)
        {
            var (match, why) = Prepare(job);
            if (match == null) return (null, "", why);
            string name = SharedMatch.FileName(match);
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                Add(name + ".pbn", match.Text);
                Add("README.txt", $"{match.Home} v {match.Away}, {match.Boards} boards, played with {AbraInfo.Title}.\n\n"
                    + "The PBN file has every board from both tables: the auctions with explanations, the play, the time used, and the\n"
                    + "robots' versions and systems. The servers' addresses and the event's name are left out, and there are no logs.\n\n"
                    + "Whoever shared this match lets anybody use it for anything (CC0 1.0):\nhttps://creativecommons.org/publicdomain/zero/1.0/\n");

                void Add(string entry, string text)
                {
                    using var to = zip.CreateEntry(entry, CompressionLevel.Optimal).Open();
                    to.Write(Encoding.UTF8.GetBytes(text));
                }
            }
            return (ms.ToArray(), name + ".zip", null);
        }

        /// <summary>Sends one match. <c>Why</c> is null when the other side has it; <c>Again</c>: it may take it later.</summary>
        public async Task<(string? Why, bool Again)> SendAsync(MatchJob job, CancellationToken ct)
        {
            if (To == null) return (Error ?? "SHARE_MATCHES_URL is not set.", false);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var (match, why) = Prepare(job);
                if (match == null) { Keep(job, why); return (why, false); }
                using var request = new HttpRequestMessage(HttpMethod.Post, To) { Content = new StringContent(match.Text, Encoding.UTF8, "text/plain") };
                request.Headers.UserAgent.ParseAdd("ABRA");
                using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    Keep(job, null);
                    _log.LogInformation("Match {Id} shared with {Host}.", job.Id, To.Host);
                    return (null, false);
                }
                int code = (int)response.StatusCode;
                // 405: a live page that does not collect them only answers GET.
                if (code is 404 or 405) return ($"{To.Host} does not collect matches.", true);
                string said = (await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
                // A web server or a proxy on the way answers with a page or with nothing: then no match gets through, and all wait.
                bool own = said.Length is > 0 and <= 300 && !said.StartsWith('<');
                if (!own) said = $"{To.Host} answered HTTP {code}.";
                // About this match: the same match again would get the same answer.
                bool final = code == 413 || own && code is 400 or 403;
                if (final) Keep(job, said);
                return (said, !final);
            }
            catch (HttpRequestException ex) { return ($"{To.Host} does not answer: {ex.Message}", true); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return ($"{To.Host} does not answer.", true); }
            finally { _gate.Release(); }
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!Auto) return;
            if (_kept.AutoSinceUtc == null) Since(DateTime.UtcNow);
            _log.LogInformation("Finished matches are shared with {Host}.", To!.Host);
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await SendDueAsync(stoppingToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                // Never fatal: an exception out of a BackgroundService would stop Match Control and its matches.
                catch (Exception ex) { _log.LogError(ex, "Sharing matches: a pass failed."); }
                try { await Task.Delay(Tick, stoppingToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }

        internal async Task SendDueAsync(CancellationToken ct)
        {
            if (DateTime.UtcNow < _notBefore) return;
            var all = _matches();
            var done = Done();
            foreach (var job in all.Where(j => Due(j, all) && j.EndedUtc >= _kept.AutoSinceUtc && !done.ContainsKey(j.Id)).OrderBy(j => j.EndedUtc))
            {
                var (why, again) = await SendAsync(job, ct).ConfigureAwait(false);
                if (why != null && again)
                {
                    _wait = _wait == TimeSpan.Zero ? TimeSpan.FromMinutes(1) : _wait * 2 > LongestWait ? LongestWait : _wait * 2;
                    _notBefore = DateTime.UtcNow + _wait;
                    if (Error != why) _log.LogWarning("Matches are not shared now: {Why} They are sent later.", why);
                    Error = why;
                    return;
                }
                if (why != null) _log.LogWarning("Match {Id} was not shared: {Why}", job.Id, why);
                (Error, _wait) = (null, TimeSpan.Zero);
            }
        }

        /// <summary>
        /// Whether a match may go by itself. Not one with boards from the operator's own file: they may not be theirs to give away.
        /// And not while another match has the same boards to play, or somebody could see the cards first.
        /// </summary>
        internal static bool Due(MatchJob job, List<MatchJob> all)
            => job.State == MatchState.Finished && job.Played > 0 && job.PbnName == null && !job.Recorded
               && !all.Any(o => o.Id != job.Id && o.State is MatchState.Queued or MatchState.Running && SameBoards(job, o));

        private static bool SameBoards(MatchJob a, MatchJob b)
            => a.BoardsFile != null && a.EventId == b.EventId && a.BoardsFile == b.BoardsFile
               || (a.Seed != null ? a.Seed == b.Seed && a.Session == b.Session : b.Seed == null && b.PbnName == null);

        /// <summary>Matches that end from now on are sent.</summary>
        internal void Since(DateTime utc)
        {
            lock (_lock) _kept.AutoSinceUtc = utc;
            Save();
        }

        private void Keep(MatchJob job, string? refused)
        {
            lock (_lock) _kept.Matches[job.Id] = new(job.Continued, DateTime.UtcNow, refused);
            Save();
        }

        private void Load()
        {
            try { if (File.Exists(_file)) _kept = JsonSerializer.Deserialize<Kept>(File.ReadAllText(_file), Json) ?? new(); }
            // Sharing then begins from now; a match that is sent twice is kept once.
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { _log.LogError("Cannot read {File}: {Message}", _file, ex.Message); }
        }

        private void Save()
        {
            try
            {
                lock (_lock)
                {
                    File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_kept, Json));
                    File.Move(_file + ".tmp", _file, overwrite: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.LogError("Cannot write {File}: {Message}", _file, ex.Message); }
        }
    }
}
