using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Abra.MatchControl
{
    /// <summary>
    /// Tells a tournament site what happens (docs/MatchApi.md, "Be told instead of asking"): every change of a match the
    /// site made (<see cref="MatchJob.Reference"/>), and the list of robots. ABRA calls out to SITE_UPDATE_URL, so it can
    /// stay off the internet itself.
    ///
    /// <para>Each message holds the whole state, not a step, so the last one is always enough: one that is lost, late or
    /// sent twice does no harm. What the site has taken is kept in <c>site-updates.json</c>; what it has not is sent again.
    /// A site that is down never holds up a match.</para>
    /// </summary>
    public sealed class SiteUpdates : BackgroundService
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private static readonly TimeSpan Tick = TimeSpan.FromSeconds(3), LongestWait = TimeSpan.FromMinutes(5);
        private const string RobotsKey = "robots";

        private readonly HttpClient _http;
        private readonly Func<List<MatchJob>> _matches;
        private readonly Func<CancellationToken, Task<List<SiteRobot>>> _robots;
        private readonly ILogger _log;
        private readonly string _file;
        private readonly string? _url, _token;
        private Kept _kept = new();
        private DateTime _notBefore = DateTime.MinValue;
        private TimeSpan _wait = TimeSpan.Zero;

        /// <summary>What the site has taken: a fingerprint of the last message by match, and the robots as they were sent.</summary>
        private sealed class Kept
        {
            public Dictionary<string, string> Taken { get; set; } = new();
            public List<SiteRobot> Robots { get; set; } = new();
        }

        public SiteUpdates(MatchRunner runner, EngineCards cards, MatchRunnerOptions options, ILogger<SiteUpdates> log)
            : this(Environment.GetEnvironmentVariable("SITE_UPDATE_URL"), Environment.GetEnvironmentVariable("SITE_UPDATE_TOKEN"), options.DataDir,
                   runner.Snapshot, ct => RobotsAsync(options.DataDir, cards, ct), log, new SocketsHttpHandler { AllowAutoRedirect = false }) { }

        /// <summary>For the tests.</summary>
        internal SiteUpdates(string? url, string? token, string dataDir, Func<List<MatchJob>> matches,
                             Func<CancellationToken, Task<List<SiteRobot>>> robots, ILogger log, HttpMessageHandler handler)
        {
            _url = string.IsNullOrWhiteSpace(url) ? null : url.Trim();
            _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
            _file = Path.Combine(dataDir, "site-updates.json");
            (_matches, _robots, _log) = (matches, robots, log);
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        }

        public bool Enabled => _url != null;
        /// <summary>Why the site does not get the updates now; null = it does.</summary>
        public string? Error { get; private set; }
        public DateTime? LastSentUtc { get; private set; }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (_url == null) return;
            try { SeatRobotTransport.RequireSecureTransport(_url, "SITE_UPDATE_URL"); }
            catch (ArgumentException) { Stop("SITE_UPDATE_URL must be an https address, or one on your own network."); return; }
            if (_token == null) { Stop("SITE_UPDATE_URL needs SITE_UPDATE_TOKEN, so the site can tell that the updates are from you."); return; }
            if (!Load()) return;
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await SendDueAsync(stoppingToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                // Never fatal: an exception out of a BackgroundService would stop Match Control and its matches.
                catch (Exception ex) { _log.LogError(ex, "The site's updates: a pass failed."); }
                try { await Task.Delay(Tick, stoppingToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }

        private void Stop(string why) { Error = why; _log.LogError("The tournament site gets no updates: {Why}", why); }

        /// <summary>One pass: everything the site has not taken yet. Public for the tests.</summary>
        internal async Task SendDueAsync(CancellationToken ct)
        {
            if (DateTime.UtcNow < _notBefore) return;
            var robots = KeepKnown(await _robots(ct).ConfigureAwait(false), _kept.Robots);
            if (robots.Count > 0 && !await SendAsync(RobotsKey, new { type = "robots", robots }, () => _kept.Robots = robots, ct).ConfigureAwait(false)) return;
            foreach (var job in _matches().Where(j => j.Reference != null).OrderBy(j => j.CreatedUtc))
                if (!await SendAsync(job.Id, new { type = "match", match = View(job) }, null, ct).ConfigureAwait(false)) return;
        }

        /// <summary>
        /// A robot that does not answer is known by one system only (<see cref="EngineCards.For"/>): the site keeps the
        /// list it had, or every restart beside a sleeping robot would take its systems off the site's forms.
        /// </summary>
        internal static List<SiteRobot> KeepKnown(List<SiteRobot> now, List<SiteRobot> before) => now.Select(r =>
            r.Guessed && before.FirstOrDefault(b => b.Name == r.Name) is { Systems.Count: > 1 } b ? r with { Systems = b.Systems, DefaultSystem = b.DefaultSystem, Guessed = false } : r with { Guessed = false }).ToList();

        /// <summary>Sends <paramref name="message"/> unless the site has taken the same one. False: the site does not answer, so the rest waits.</summary>
        private async Task<bool> SendAsync(string key, object message, Action? taken, CancellationToken ct)
        {
            string body = JsonSerializer.Serialize(message, Json), print = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)))[..24];
            if (_kept.Taken.TryGetValue(key, out var last) && last == print) return true;
            string? why;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, _url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                request.Headers.UserAgent.ParseAdd("ABRA");
                using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
                int code = (int)response.StatusCode;
                if (response.IsSuccessStatusCode) why = null;
                // "I do not know this match" or "I cannot read this": the same message again would get the same answer.
                else if (code is 400 or 404 or 409 or 410 or 413 or 422)
                {
                    string said = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    _log.LogWarning("The site did not want the update of {Key}: HTTP {Code} {Said}", key, code, said.Length > 300 ? said[..300] : said);
                    why = null;
                }
                else why = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    ? "The site does not accept SITE_UPDATE_TOKEN." : $"The site answered HTTP {code}.";
            }
            catch (HttpRequestException ex) { why = $"The site does not answer: {ex.Message}"; }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { why = "The site does not answer."; }

            if (why != null)
            {
                _wait = _wait == TimeSpan.Zero ? TimeSpan.FromSeconds(5) : _wait * 2 > LongestWait ? LongestWait : _wait * 2;
                _notBefore = DateTime.UtcNow + _wait;
                if (Error != why) _log.LogWarning("{Why} Its updates wait, and are sent when it does.", why);
                Error = why;
                return false;
            }
            if (Error != null) _log.LogInformation("The site takes the updates again.");
            (Error, _wait, LastSentUtc) = (null, TimeSpan.Zero, DateTime.UtcNow);
            _kept.Taken[key] = print;
            taken?.Invoke();
            Save();
            return true;
        }

        /// <summary>For the tests: the next pass does not wait for a site that was down.</summary>
        internal void RetryNow() => _notBefore = DateTime.MinValue;

        /// <summary>A match as a site is told of it.</summary>
        internal static SiteMatch View(MatchJob j)
        {
            var live = j.State is MatchState.Running or MatchState.Queued ? j.Live : null;
            return new SiteMatch(j.Id, j.Reference!, j.State.ToString(), j.Paused, j.Closed, j.Continued + 1, j.Home, j.Away, j.HomeCard, j.AwayCard,
                j.HomeImps ?? live?.HomeImps ?? j.Live?.HomeImps, j.AwayImps ?? live?.AwayImps ?? j.Live?.AwayImps, j.CarryHome, j.CarryAway,
                j.Played ?? j.Live?.Played ?? 0, j.Total ?? j.Live?.Total ?? j.Boards, j.State == MatchState.Finished ? j.Void : j.Live?.Void ?? 0,
                j.OnAir || (j.Stream && !j.Parallel && j.State == MatchState.Running), j.Technical?.Reason ?? j.Error, j.Waiting, j.VoidPenaltyTeam,
                j.StartedUtc, j.EndedUtc, j.State == MatchState.Finished ? j.Pbn : null);
        }

        private static async Task<List<SiteRobot>> RobotsAsync(string dataDir, EngineCards cards, CancellationToken ct)
        {
            var engines = EngineCatalog.Load(dataDir);
            await cards.RefreshAsync(engines, ct).ConfigureAwait(false);
            return engines.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).Select(e =>
            {
                var c = cards.For(e);
                return new SiteRobot(e.Name, e.OfferedToVisitors, c.Cards, c.Default, e.Hours, c.Source == "its default card");
            }).ToList();
        }

        private bool Load()
        {
            try { if (File.Exists(_file)) _kept = JsonSerializer.Deserialize<Kept>(File.ReadAllText(_file), Json) ?? new(); }
            catch (JsonException) { _kept = new(); }   // all of it is sent once more, which does no harm
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Stop($"{_file} cannot be read: {ex.Message}"); return false; }
            return true;
        }

        private void Save()
        {
            try
            {
                File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_kept, Json));
                File.Move(_file + ".tmp", _file, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.LogWarning("{File} cannot be written: {Message}", _file, ex.Message); }
        }
    }

    /// <param name="Run">1, and one more each time the match is continued: a result with a higher run replaces the one before.</param>
    /// <param name="HomeImps">The boards' own IMPs so far, without the carry-over.</param>
    /// <param name="Pbn">The name of its PBN file when it has ended: GET /api/matches/{id}/files/{pbn}.</param>
    public sealed record SiteMatch(string Id, string Reference, string State, bool Paused, bool Closed, int Run, string Home, string Away, string? HomeCard, string? AwayCard,
        int? HomeImps, int? AwayImps, decimal CarryHome, decimal CarryAway, int Played, int Total, int Void, bool OnLivePage, string? Error, string? Waiting,
        string? VoidPenaltyTeam, DateTime? StartedUtc, DateTime? EndedUtc, string? Pbn);

    /// <param name="Available">It may be chosen by visitors now: not closed, and not kept for the operator.</param>
    /// <param name="Guessed">It has not said what it plays. Never sent as true (<see cref="SiteUpdates.KeepKnown"/>).</param>
    public sealed record SiteRobot(string Name, bool Available, IReadOnlyList<string> Systems, string DefaultSystem, string? Hours,
                                   [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Guessed = false);
}
