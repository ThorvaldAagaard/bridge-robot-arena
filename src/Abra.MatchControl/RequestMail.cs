using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Abra.Shared;

namespace Abra.MatchControl
{
    /// <summary>
    /// Mails the requester of an accepted match: once when it starts, once when it ends -- the result with the
    /// match PBN attached, or a note that it stopped. Sent through Resend (docs/Mail.md), from
    /// <see cref="From"/>, with replies going to the operator and a blind copy to <see cref="Bcc"/>. Only when
    /// the request's contact is an e-mail address. While the start and the result are posted on Discord (<see
    /// cref="DiscordPosts"/>, since 2026-12-15) neither is mailed: the form points there, and only a match that
    /// stopped is mailed.
    ///
    /// The operator is told too: a NEW (pending) request mails <see cref="Notify"/> (REQUEST_MAIL_NOTIFY,
    /// else REQUEST_MAIL_BCC) once, so nobody has to watch the Match Control page to
    /// see one arrive. A reply goes to the requester when they left an e-mail address.
    ///
    /// The two ENGINES' owners are told too (engines.json <c>ownerEmail</c>, or the robot's card): when the match finishes, each
    /// owner gets the result and the PBN, and -- only for an engine that runs on our site -- a zip of that
    /// engine's OWN logs (today Brill.Service's decision logs; nothing about the opponent). One mail per engine, to all its owner's
    /// addresses; owners of both engines at one address get one mail. Only matches that END after
    /// this was switched on are mailed (<see cref="OwnersSinceKey"/>), so no owner gets an old result.
    ///
    /// Each mail goes out ONCE: what was sent is kept in <c>request-mail.json</c> in the data folder, so a
    /// restart or a redeploy does not repeat it. A file that does not exist yet is SEEDED: matches that have
    /// already ended are recorded as told, so switching the feature on does not mail old results.
    /// </summary>
    public sealed class RequestMailer
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
        private static readonly Regex Email = new(@"^[^@\s<>,;]+@[^@\s<>,;]+\.[A-Za-z]{2,}$", RegexOptions.Compiled);
        /// <summary>Above this the PBN is not attached (Resend takes 40 MB a mail, base64 included).</summary>
        private const long MaxAttachmentBytes = 25L * 1024 * 1024;

        private readonly HttpClient _http;
        private readonly MatchRunner _runner;
        private readonly MatchRunnerOptions _options;
        private readonly ILogger<RequestMailer> _log;
        private readonly EngineLogs _logs;
        private readonly FtpLogDrop _ftp = new();
        private readonly string _file;
        private readonly string? _apiKey;
        private Dictionary<string, List<string>>? _sent;
        private bool _warnedNoKey;

        public string From { get; }
        public string? ReplyTo { get; }
        public string? Bcc { get; }
        public string? Notify { get; }
        /// <summary>Where the operator decides requests; named in the notice.</summary>
        public string ControlUrl { get; }

        public RequestMailer(IHttpClientFactory factory, MatchRunner runner, MatchRunnerOptions options, EngineLogs logs, ILogger<RequestMailer> log)
        {
            _logs = logs;
            _http = factory.CreateClient("resend");
            _runner = runner;
            _options = options;
            _log = log;
            _file = Path.Combine(options.DataDir, "request-mail.json");
            _apiKey = Environment.GetEnvironmentVariable("RESEND_API_KEY") is { Length: > 0 } k ? k : null;
            From = Environment.GetEnvironmentVariable("REQUEST_MAIL_FROM") is { Length: > 0 } f ? f : "";
            ReplyTo = Environment.GetEnvironmentVariable("REQUEST_MAIL_REPLY_TO") is { Length: > 0 } r ? r : null;
            Bcc = Environment.GetEnvironmentVariable("REQUEST_MAIL_BCC") is { Length: > 0 } b ? b : null;
            Notify = Environment.GetEnvironmentVariable("REQUEST_MAIL_NOTIFY") is { Length: > 0 } n ? n : Bcc;
            ControlUrl = Environment.GetEnvironmentVariable("MATCH_CONTROL_URL") is { Length: > 0 } u ? u : "http://localhost:8097/";
        }

        public bool Enabled => _apiKey != null && From.Length > 0;

        /// <summary>
        /// A pseudo-entry of request-mail.json holding when owner mails were switched on (ISO-8601 UTC): a
        /// match that ended before it is never mailed to its owners. Written the first time the mailer runs
        /// with this code, so an existing file does not set off mails about every old match.
        /// </summary>
        private const string OwnersSinceKey = "_ownersSince";
        /// <summary>Above this the logs zip goes to the FTP server instead (<see cref="FtpLogDrop"/>) and the mail says where; the PBN still goes.</summary>
        private const long MaxLogsBytes = 15L * 1024 * 1024;

        public static bool IsEmail(string? contact) => contact != null && Email.IsMatch(contact.Trim());

        /// <summary>
        /// An engine owner's recipient with their name. The bare address when there is no name, or when
        /// <paramref name="addresses"/> is several people (one engines.json <c>owner</c> cannot name them all).
        /// </summary>
        public static string[] OwnerRecipients(string? owner, IReadOnlyList<string> addresses)
        {
            string name = new string((owner ?? "").Where(c => c != '"' && c != '<' && c != '>' && c != '\\' && !char.IsControl(c)).ToArray()).Trim();
            if (addresses.Count != 1 || name.Length == 0) return addresses.ToArray();
            return new[] { $"\"{name}\" <{addresses[0]}>" };
        }

        /// <summary>
        /// The mail this request is owed now, if any: "started", "finished" or "stopped". With
        /// <paramref name="onDiscord"/> the first two are posted there instead; a requester who was mailed the start
        /// before that still gets the result it promised.
        /// </summary>
        internal static string? Due(MatchJob job, IReadOnlyCollection<string> sent, bool onDiscord)
        {
            if (sent.Contains("finished")) return null;
            switch (job.State)
            {
                case MatchState.Running: return onDiscord || sent.Contains("started") ? null : "started";
                case MatchState.Finished: return onDiscord && !sent.Contains("started") ? null : "finished";
                // Stopped, failed or interrupted: say so once. A Continue that later finishes still mails the result.
                case MatchState.Failed or MatchState.Cancelled or MatchState.Interrupted: return sent.Contains("stopped") ? null : "stopped";
                default: return null;
            }
        }

        /// <summary>One pass over the requests, from RequestSync's 30 s tick.</summary>
        public async Task SendDueAsync(IEnumerable<MatchRequestView> requests, CancellationToken ct)
        {
            var all = requests.ToList();
            var accepted = all.Where(r => r.Status == "accepted" && r.JobId != null && IsEmail(r.Contact)).ToList();
            if (_sent == null && !Load(accepted)) return;   // first run: seeded, nothing sent
            if (!_sent!.ContainsKey(OwnersSinceKey))
            {
                _sent[OwnersSinceKey] = new() { DateTime.UtcNow.ToString("o") };
                Save();
            }
            if (!Enabled)
            {
                if (!_warnedNoKey && accepted.Any()) _log.LogWarning("Request mail is off: no RESEND_API_KEY.");
                _warnedNoKey = true;
                return;
            }
            // The operator's notice of a new request: once each, while it is still pending.
            if (Notify != null)
                foreach (var r in requests.Where(r => r.Status == "pending"))
                {
                    if (!_sent!.TryGetValue(r.Id, out var told)) _sent[r.Id] = told = new();
                    if (told.Contains("requested")) continue;
                    if (!await NotifyAsync(r, ct).ConfigureAwait(false)) continue;
                    told.Add("requested");
                    Save();
                }
            // The engines' owners: the result, the PBN and their engine's logs, for every finished match started with
            // "Mail the owners" ticked (MatchJob.MailOwners) -- requested or not. Kept under "job:<id>".
            var ownersSince = DateTime.Parse(_sent[OwnersSinceKey][0], null, System.Globalization.DateTimeStyles.RoundtripKind);
            // A match still being reviewed waits: the review writes its audit into the PBN the mail attaches.
            foreach (var job in _runner.Snapshot().Where(j => j.MailOwners && j.State == MatchState.Finished && j.EndedUtc >= ownersSince
                                                            && j.Analysis != AnalysisState.Running))
            {
                string key = "job:" + job.Id;
                if (!_sent!.TryGetValue(key, out var told)) _sent[key] = told = new();
                if (told.Contains("owners")) continue;
                if (!await SendOwnersAsync(job, ct).ConfigureAwait(false)) continue;
                told.Add("owners");
                Save();
            }
            // A match paused for a technical problem: the operator and the owner of the engine at fault, once per run
            // of pauses (a pause that follows another with no board played between them is not mailed again), and only
            // when the run has lasted TechnicalMailGrace with the match still paused: a server back at the first resume
            // is not mailed.
            var now = DateTime.UtcNow;
            foreach (var job in _runner.Snapshot().Where(j => MatchRunner.TechnicalMailDue(j, now)))
            {
                var pause = job.Technical!;
                string key = "job:" + job.Id, mark = "paused:" + pause.RunSinceUtc.ToString("o", CultureInfo.InvariantCulture);
                if (!_sent!.TryGetValue(key, out var told)) _sent[key] = told = new();
                if (told.Contains(mark)) continue;
                if (!await SendTechnicalPauseAsync(job, pause, ct).ConfigureAwait(false)) continue;
                told.Add(mark);
                Save();
            }
            foreach (var r in accepted)
            {
                var job = _runner.Find(r.JobId!);
                if (job == null) continue;
                if (!_sent!.TryGetValue(r.Id, out var sent)) _sent[r.Id] = sent = new();
                // A table against a field is never on Discord (DiscordPosts.Due), so its requester is mailed the start and the result.
                string? kind = Due(job, sent, DiscordPosts.Configured && job.EntrantSeat == null);
                if (kind == null) continue;
                if (kind == "finished" && job.Analysis == AnalysisState.Running) continue;   // the PBN gets its audit first
                bool done = await SendAsync(r, job, kind, ct).ConfigureAwait(false);
                if (!done) continue;
                sent.Add(kind);
                // A match that finished before a "started" went out does not get one afterwards.
                if (kind == "finished" && !sent.Contains("started")) sent.Add("started");
                Save();
            }
        }

        /// <summary>Reads what was sent; with no file yet, records the present as already told and returns false.</summary>
        private bool Load(List<MatchRequestView> accepted)
        {
            try
            {
                if (File.Exists(_file))
                {
                    _sent = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(_file), Json) ?? new();
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // Unreadable is not "nothing sent": stay off rather than mail everyone again.
                _log.LogError("Request mail is off: cannot read {File}: {Message}", _file, ex.Message);
                return false;
            }
            // Only a match that has already ENDED is recorded as told: mailing its old result now would be news
            // to nobody. One still running is left alone, so its requester gets the "started" mail late and the
            // result when it ends -- that is the match accepted just before this feature went live.
            _sent = new();
            foreach (var r in accepted)
            {
                var job = _runner.Find(r.JobId!);
                if (job == null || job.State is MatchState.Queued or MatchState.Running) continue;
                var sent = new List<string> { "started" };
                sent.Add(job.State == MatchState.Finished ? "finished" : "stopped");
                _sent[r.Id] = sent;
            }
            Save();
            _log.LogInformation("Request mail: started {File}; {Count} ended request(s) recorded as already told.", _file, _sent.Count);
            return true;
        }

        private void Save()
        {
            try
            {
                string tmp = _file + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_sent, Json));
                File.Move(tmp, _file, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogError("Request mail: cannot save {File}: {Message}", _file, ex.Message);
            }
        }

        /// <summary>
        /// The match PBN as it is mailed. SeatMatch numbers generated boards 1, 2, ... itself (since 2026-12-01,
        /// with the deal number on a "% BoardNumber" line), so such a file goes out as it is. One from before then
        /// is numbered by the deal generator (90100585 ...): the mailed copy numbers its boards 1, 2, ... in file
        /// order, as the live page shows them, with a header line giving the deal numbers. A PBN the requester
        /// uploaded keeps its own numbers.
        /// </summary>
        internal static byte[] MailedPbn(string path, MatchJob job)
        {
            // ReadAllText drops a BOM, so the "% PBN" line is found at the start.
            return job.PbnName == null ? Encoding.UTF8.GetBytes(RenumberBoards(File.ReadAllText(path))) : File.ReadAllBytes(path);
        }

        /// <summary>Numbers the boards 1, 2, ... in order of first appearance (<see cref="Abra.Shared.PbnBoardNumbers"/>, shared with Abra.LiveHost's download).</summary>
        internal static string RenumberBoards(string pbn) => Abra.Shared.PbnBoardNumbers.Renumber(pbn);

        /// <summary>True when the mail is settled: sent, or refused for good (a bad address). False = try again next tick.</summary>
        private async Task<bool> SendAsync(MatchRequestView r, MatchJob job, string kind, CancellationToken ct)
        {
            string to = r.Contact!.Trim();
            var (subject, text, attach) = Compose(r, job, kind);
            var mail = new Dictionary<string, object> { ["from"] = From, ["to"] = new[] { to }, ["subject"] = subject, ["text"] = text };
            if (ReplyTo != null) mail["reply_to"] = ReplyTo;
            if (Bcc != null) mail["bcc"] = new[] { Bcc };
            if (attach != null)
            {
                var file = new FileInfo(attach);
                if (file.Exists && file.Length <= MaxAttachmentBytes)
                    mail["attachments"] = new[] { new { filename = $"{job.Home}-vs-{job.Away}.pbn", content = Convert.ToBase64String(MailedPbn(attach, job)) } };
                else
                    _log.LogWarning("Request mail {Id}: {File} not attached ({Why}).", r.Id, attach, file.Exists ? $"{file.Length / 1048576} MB" : "missing");
            }
            return await PostAsync(r.Id, subject, $"sent to {r.Name}", mail, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Mails each engine's owner (engines.json <c>ownerEmail</c>) the result, the PBN and their engine's logs.
        /// True when settled -- sent, refused for good, or nobody to mail; false = try again next tick.
        /// </summary>
        private async Task<bool> SendOwnersAsync(MatchJob job, CancellationToken ct)
        {
            List<EngineDef> catalog;
            try { catalog = EngineCatalog.Load(_options.DataDir); }
            catch (InvalidOperationException ex)
            {
                _log.LogWarning("Owner mail {Id}: engines.json unreadable ({Message}); retried next tick.", job.Id, ex.Message);
                return false;
            }
            var engines = new[] { job.Home, job.Away }.Distinct(StringComparer.OrdinalIgnoreCase)
                // As the match played it: BBAZBridge on its backupUrl (zbridge.club) is the author's server, whose logs it keeps.
                .Select(name => catalog.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.For(job))
                .OfType<EngineDef>();
            foreach (var (addresses, owned) in OwnerMails(engines))
            {
                var (subject, text, attachments) = await ComposeOwnerAsync(job, owned, ct).ConfigureAwait(false);
                // Named only when every engine in the mail has the same owner and the mail goes to one address.
                var names = owned.Select(e => e.Owner?.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var to = OwnerRecipients(names.Count == 1 ? names[0] : null, addresses);
                var mail = new Dictionary<string, object> { ["from"] = From, ["to"] = to, ["subject"] = subject, ["text"] = text };
                if (ReplyTo != null) mail["reply_to"] = ReplyTo;
                if (Bcc != null) mail["bcc"] = new[] { Bcc };
                if (attachments.Count > 0) mail["attachments"] = attachments;
                // Resend unreachable: the whole set again next tick. In practice it is down for all or none.
                if (!await PostAsync(job.Id, subject, $"sent to the owner of {string.Join(" and ", owned.Select(e => e.Name))}", mail, ct).ConfigureAwait(false))
                    return false;
            }
            return true;
        }

        /// <summary>
        /// The owners' result mails for a match: one per robot, to all its owner's addresses together, and one for both robots
        /// at an address that owns both (Brill v BrilliaNN). An address that owns both gets only that mail; the other owners of
        /// each robot get their robot's.
        /// </summary>
        internal static List<(string[] Addresses, List<EngineDef> Owned)> OwnerMails(IEnumerable<EngineDef> engines)
        {
            // Address -> the engines of this match it owns.
            var byAddress = new Dictionary<string, List<EngineDef>>(StringComparer.OrdinalIgnoreCase);
            foreach (var engine in engines)
            {
                if (string.IsNullOrWhiteSpace(engine.OwnerEmail)) continue;
                foreach (var address in engine.OwnerEmail.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(IsEmail))
                {
                    if (!byAddress.TryGetValue(address, out var owned)) byAddress[address] = owned = new();
                    if (!owned.Contains(engine)) owned.Add(engine);
                }
            }
            // Addresses that own the same engines share one mail.
            return byAddress.GroupBy(a => string.Join("\n", a.Value.Select(e => e.Name)), StringComparer.OrdinalIgnoreCase)
                .Select(g => (g.Select(a => a.Key).ToArray(), g.First().Value))
                .ToList();
        }

        /// <summary>
        /// The link to a finished match in a result mail. Every finished match is filed in the past matches, streamed or not.
        /// Empty without a live page.
        /// </summary>
        internal static string SeeTheMatch(MatchJob job, MatchRunnerOptions options) =>
            !string.IsNullOrEmpty(options.PublishUrl) && options.MatchUrl(job.Id) is { } url ? $"\nSee the match, board by board:\n\n  {url}\n" : "";

        private async Task<(string Subject, string Text, List<object> Attachments)> ComposeOwnerAsync(MatchJob job, List<EngineDef> owned, CancellationToken ct)
        {
            string folder = _runner.FolderOf(job);
            string names = string.Join(" and ", owned.Select(e => e.Name));
            string? who = owned.Select(e => e.Owner).FirstOrDefault(o => !string.IsNullOrWhiteSpace(o));
            var sb = new StringBuilder();
            sb.Append(who != null ? $"Hello {who},\n\n" : "Hello,\n\n");
            // The title says what the match was ("... (requested by X)", a tournament's round).
            sb.Append($"{names} has played a robot match: \"{job.Title}\".\n\n");
            sb.Append($"Cards: {CardsText(job.Home, job.HomeCard, job.Away, job.AwayCard, job.EntrantSeat != null)}.\n\n");
            if (job.EntrantSeat != null)
                sb.Append($"  {job.Away}: {job.FieldResult ?? "no result"}   ({job.Played ?? job.Boards} boards" + (job.Void > 0 ? $", {job.Void} void)\n\n" : ")\n\n"));
            else
            {
                sb.Append($"  {job.Home} {job.HomeImps} - {job.AwayImps} {job.Away}   ({job.Played ?? job.Boards} boards, IMPs");
                sb.Append(job.Void > 0 ? $", {job.Void} void)\n\n" : ")\n\n");
            }
            var attachments = new List<object>();
            var pbn = job.Pbn != null ? new FileInfo(Path.Combine(folder, job.Pbn)) : null;
            if (pbn is { Exists: true } && pbn.Length <= MaxAttachmentBytes)
            {
                attachments.Add(new { filename = $"{job.Home}-vs-{job.Away}.pbn", content = Convert.ToBase64String(MailedPbn(pbn.FullName, job)) });
                sb.Append("Attached: the PBN with every board, both rooms' auctions, explanations and play. Its header has a\n");
                sb.Append("block per team: the build its server reported, the systems, and the parameters every request carried.\n");
                sb.Append("Please check your team's block and tell me if anything in it is not what your robot should have had.\n");
            }
            bool anyLogs = false;
            foreach (var engine in owned)
            {
                var (zip, note) = await LogsZipAsync(folder, engine, job, ct).ConfigureAwait(false);
                if (zip != null)
                {
                    attachments.Add(new { filename = $"{engine.Name}-logs.zip", content = Convert.ToBase64String(zip) });
                    anyLogs = true;
                }
                if (note != null) sb.Append($"\n{engine.Name}-logs.zip: {note}\n");
            }
            sb.Append(SeeTheMatch(job, _options));
            sb.Append("\nReply to this mail with any question.\n");
            sb.Append($"\n-- \nABRA - {AbraInfo.FullName}\n");
            return ((job.EntrantSeat != null ? $"Result: {job.Away} against the field" : $"Match result: {job.Home} {job.HomeImps} - {job.AwayImps} {job.Away}") + (anyLogs ? $" (logs for {names})" : ""), sb.ToString(), attachments);
        }

        /// <summary>
        /// The engine's OWN logs from this match, zipped -- only for an engine that runs on our site
        /// (<see cref="EngineDef.IsHostedHere"/>), and only logs that are that engine's alone -- what
        /// <see cref="EngineLogs"/> collects (decision logs, container log, trace files).
        /// A robot on our site with none of these (Lia, the Table Manager robots) gets a line saying its logs could
        /// not be collected, so the owner knows to ask -- never silence.
        /// Nothing that describes the opponent goes out: not SeatMatch's run log or match context, which name both
        /// teams' servers and every request. Zip null when there is nothing to send; Note null when the mail need
        /// not mention it.
        /// </summary>
        private async Task<(byte[]? Zip, string? Note)> LogsZipAsync(string folder, EngineDef engine, MatchJob job, CancellationToken ct)
        {
            // An author's own server keeps its own logs.
            if (!engine.IsHostedHere) return (null, null);
            try
            {
                var (files, what, containerWhy) = await _logs.CollectAsync(folder, engine, job, ct).ConfigureAwait(false);
                // Never silent: an owner who gets no logs is told why, and that they can have them on request.
                if (files.Count == 0)
                    return engine.Kind == "brill" || containerWhy != null
                        ? (null, $"no logs to send for this match{(containerWhy != null ? $" ({containerWhy})" : "")}. Reply to this mail if you need them.")
                        : (null, $"not attached: Match Control cannot collect {engine.Name}'s logs yet. Reply to this mail and we will send them.");
                using var ms = new MemoryStream();
                using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                    foreach (var (entry, open) in files)
                    {
                        await using var source = open();
                        await using var target = archive.CreateEntry(entry, CompressionLevel.SmallestSize).Open();
                        await source.CopyToAsync(target, ct).ConfigureAwait(false);
                    }
                if (ms.Length > MaxLogsBytes)
                {
                    // Too large to mail: onto the FTP server the developers already collect from, and the mail says where.
                    string fileName = $"{engine.Name}-logs-{Path.GetFileName(folder.TrimEnd('/', '\\'))}.zip";
                    var (url, why) = await _ftp.UploadAsync(engine.Name, fileName, ms.ToArray(), ct).ConfigureAwait(false);
                    if (url != null)
                    {
                        _log.LogInformation("Owner mail: logs for {Engine} ({Mb} MB zipped) uploaded to {Url}", engine.Name, ms.Length / 1048576, url);
                        return (null, $"{ms.Length / 1048576} MB zipped is too large to mail, so it is on our FTP server instead:\n  {url}\n"
                                      + $"(anonymous login; it holds {string.Join("; ", what)}). Please delete it once you have it.");
                    }
                    _log.LogWarning("Owner mail: logs for {Engine} too large to mail and not uploaded: {Why}", engine.Name, why);
                    return (null, $"not attached: {ms.Length / 1048576} MB zipped is too large to mail, and the upload to our FTP server failed ({why}). Reply and we will send it another way.");
                }
                return (ms.ToArray(), string.Join("; ", what) + ".");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning("Owner mail: logs for {Engine} not zipped: {Message}", engine.Name, ex.Message);
                return (null, $"could not be put together ({ex.Message}).");
            }
        }

        /// <summary>
        /// Mails that <paramref name="job"/> is paused for a technical problem: to the owner of the engine at fault
        /// (engines.json ownerEmail), with the operator (<see cref="Notify"/>) on copy; to the operator alone when
        /// no engine is named or it has no owner address. True when settled, false = try again next tick.
        /// </summary>
        private async Task<bool> SendTechnicalPauseAsync(MatchJob job, TechnicalPause pause, CancellationToken ct)
        {
            EngineDef? engine = null;
            if (pause.Engine != null)
            {
                try { engine = EngineCatalog.Load(_options.DataDir).FirstOrDefault(e => e.Name.Equals(pause.Engine, StringComparison.OrdinalIgnoreCase))?.For(job); }
                catch (InvalidOperationException) { /* engines.json unreadable: the operator alone is told */ }
            }
            var owners = (engine?.OwnerEmail ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(IsEmail).ToList();
            if (owners.Count == 0 && Notify == null) return true;   // nobody to tell

            var sb = new StringBuilder();
            sb.Append(owners.Count > 0 && !string.IsNullOrWhiteSpace(engine!.Owner) ? $"Hello {engine.Owner},\n\n" : "Hello,\n\n");
            sb.Append($"The robot match \"{job.Title}\" is paused because of a technical problem on board {pause.Board}");
            sb.Append(pause.Engine != null ? $": {pause.Engine}'s server did not answer as it should" : "");
            int minutes = (int)Math.Round((DateTime.UtcNow - pause.RunSinceUtc).TotalMinutes);
            sb.Append($", and it has not got going again in the {minutes} minutes since.\n\n");
            sb.Append($"  {pause.Reason}\n\n");
            if (pause.Requests.Count > 0)
            {
                // The exact request, so the owner can repeat it and start debugging at once.
                sb.Append(pause.Requests.Count == 1 ? "The request that failed, in full:\n\n" : "The requests that failed, in full:\n\n");
                foreach (string url in pause.Requests) sb.Append($"  {url}\n\n");
            }
            if (job.Live is { } live)
                sb.Append($"Score so far: {job.Home} {live.HomeImps} - {live.AwayImps} {job.Away} after {live.Played} of {live.Total} boards (IMPs).\n\n");
            sb.Append($"Nothing is lost: every board played so far is kept, and board {pause.Board} is not voided but played again\n");
            sb.Append("when the match goes on. ");
            sb.Append(pause.Engine != null
                ? $"Match Control asks {pause.Engine}'s server every minute and carries on by itself as soon as\nit answers again"
                  + (engine?.HealthCheck == false ? $" (this server is not checked, so it simply tries again after {MatchRunner.TechnicalWait(pause.Streak).TotalMinutes:0} min)" : "") + ".\n"
                : "The operator resumes it once the problem is found.\n");
            if (owners.Count > 0) sb.Append("\nIf the server needs a restart on your side, the match will continue once it is back. Reply to this mail with any question.\n");
            else sb.Append($"\nMatch Control: {ControlUrl}\n");
            sb.Append($"\n-- \nABRA - {AbraInfo.FullName}\n");

            string subject = $"Match paused (technical problem): {job.Home} v {job.Away}, board {pause.Board}";
            var mail = new Dictionary<string, object> { ["from"] = From, ["subject"] = subject, ["text"] = sb.ToString() };
            if (owners.Count > 0)
            {
                mail["to"] = OwnerRecipients(engine!.Owner, owners);
                if (Notify != null) mail["cc"] = new[] { Notify };
                if (ReplyTo != null) mail["reply_to"] = ReplyTo;
            }
            else mail["to"] = new[] { Notify! };
            return await PostAsync(job.Id, subject, owners.Count > 0 ? $"sent to the owner of {pause.Engine} and the operator" : "sent to the operator", mail, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// The cards a match is played with, for a mail: "Brill GIB-BBO, BEN BEN-21GF". A card nobody chose is the robot's
        /// default, which this side does not know by name. At a table against a field all four seats play one card.
        /// </summary>
        internal static string CardsText(string home, string? homeCard, string away, string? awayCard, bool field) =>
            field ? $"all four seats play {(string.IsNullOrWhiteSpace(homeCard) ? $"{home}'s default card" : homeCard)}"
                  : $"{home} {(string.IsNullOrWhiteSpace(homeCard) ? "its default card" : homeCard)}, {away} {(string.IsNullOrWhiteSpace(awayCard) ? "its default card" : awayCard)}";

        /// <summary>Mails the operator that a request is waiting. True when settled, false = try again next tick.</summary>
        private async Task<bool> NotifyAsync(MatchRequestView r, CancellationToken ct)
        {
            string boards = r.PbnName != null ? $"{r.Boards} from {r.PbnName} (attached to the request)" : $"{r.Boards} (generated deals)";
            var sb = new StringBuilder();
            sb.Append("A robot match has been requested on the live page.\n\n");
            bool field = r.Field == true;
            sb.Append(field
                ? $"  Match:    {r.Away} (South) against the field{(r.FieldEvent != null ? " of " + r.FieldEvent : "")}, {r.Home} in the other three seats\n"
                : $"  Match:    {r.Home} v {r.Away}\n");
            sb.Append($"  Cards:    {CardsText(r.Home, r.HomeCard, r.Away, r.AwayCard, field)}\n");
            sb.Append($"  Boards:   {boards}\n");
            sb.Append($"  From:     {r.Name}{(string.IsNullOrWhiteSpace(r.Contact) ? "" : " <" + r.Contact!.Trim() + ">")}\n");
            if (!string.IsNullOrWhiteSpace(r.User)) sb.Append($"  User:     {r.User!.Trim()} (Bridge Challenge, unverified)\n");
            if (!string.IsNullOrWhiteSpace(r.ClientAddress)) sb.Append($"  IP:       {r.ClientAddress!.Trim()}\n");
            sb.Append($"  Asked:    {r.CreatedUtc:yyyy-MM-dd HH:mm} UTC\n");
            if (!string.IsNullOrWhiteSpace(r.Comment)) sb.Append($"  Comment:  {r.Comment!.Trim()}\n");
            sb.Append($"\nAccept or reject it on Match Control:\n\n  {ControlUrl}\n");
            if (IsEmail(r.Contact)) sb.Append("\nReplying to this mail reaches the requester.\n");
            string subject = field ? $"Match request: {r.Away} against the field ({r.Boards} boards) from {r.Name}"
                                   : $"Match request: {r.Home} v {r.Away} ({r.Boards} boards) from {r.Name}";
            var mail = new Dictionary<string, object> { ["from"] = From, ["to"] = new[] { Notify! }, ["subject"] = subject, ["text"] = sb.ToString() };
            if (IsEmail(r.Contact)) mail["reply_to"] = r.Contact!.Trim();
            return await PostAsync(r.Id, subject, "sent to the operator", mail, ct).ConfigureAwait(false);
        }

        private async Task<bool> PostAsync(string id, string subject, string whom, Dictionary<string, object> mail, CancellationToken ct)
        {
            try
            {
                using var msg = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails") { Content = JsonContent.Create(mail) };
                msg.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _apiKey);
                using var response = await _http.SendAsync(msg, ct).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    _log.LogInformation("Request mail {Id}: \"{Subject}\" {Whom}.", id, subject, whom);
                    return true;
                }
                string body = (await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)) is var b && b.Length > 300 ? b[..300] : b;
                // 4xx other than 429 will not get better by retrying (a refused address, a bad request): give up on it.
                bool permanent = (int)response.StatusCode is >= 400 and < 500 && response.StatusCode != HttpStatusCode.TooManyRequests;
                _log.LogWarning("Request mail {Id}: Resend {Status}{Retry}: {Body}", id, (int)response.StatusCode, permanent ? ", not retried" : ", retried next tick", body);
                return permanent;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (ct.IsCancellationRequested) throw;
                _log.LogWarning("Request mail {Id}: could not reach Resend ({Message}); retried next tick.", id, ex.Message);
                return false;
            }
        }

        private (string Subject, string Text, string? Attach) Compose(MatchRequestView r, MatchJob job, string kind)
        {
            bool field = job.EntrantSeat != null;
            string match = field ? $"{job.Away} against the field" : $"{job.Home} v {job.Away}";
            string cards = $"Cards: {CardsText(job.Home, job.HomeCard, job.Away, job.AwayCard, field)}.\n\n";
            string page = _options.PublicUrl ?? "";
            var sb = new StringBuilder();
            sb.Append($"Hello {r.Name},\n\n");
            string subject;
            string? attach = null;
            switch (kind)
            {
                case "started":
                    subject = $"Your robot match {match} has started";
                    if (job.Stream)
                        sb.Append($"The match you asked for, {match} ({job.Boards} boards), has started. You can watch it live at\n\n  {page}\n\n");
                    else   // asked for off the live page (MatchRequest.Stream false): played beside the streamed match
                        sb.Append($"The match you asked for, {match} ({job.Boards} boards), has started. As you asked, it is played off the live page, "
                                  + $"so it did not wait for its turn there; it may still be shown at {page} while that page is free.\n\n");
                    sb.Append(cards);
                    sb.Append("We will mail you the result, with the boards and the play as a PBN file, when it is over.\n");
                    break;
                case "finished" when job.EntrantSeat != null:
                    // A table against a field: no IMPs between the robots, a standing against the field.
                    subject = $"Result: {job.Away} against the field";
                    sb.Append($"The table you asked for is over: {job.Away} in South, {job.Home} in the other three seats.\n\n  {job.FieldResult ?? "No result."}\n\n");
                    sb.Append(cards);
                    if (job.Pbn != null) attach = Path.Combine(_runner.FolderOf(job), job.Pbn);
                    sb.Append("The attached PBN file holds every board, its auction and play, and its score against the field.\n");
                    sb.Append(SeeTheMatch(job, _options));
                    break;
                case "finished":
                    subject = $"Result: {job.Home} {job.HomeImps} - {job.AwayImps} {job.Away}";
                    sb.Append($"The match you asked for is over.\n\n  {job.Home} {job.HomeImps} - {job.AwayImps} {job.Away}");
                    sb.Append($"   ({job.Played ?? job.Boards} boards, IMPs)\n\n");
                    int diff = (job.HomeImps ?? 0) - (job.AwayImps ?? 0);
                    sb.Append(diff == 0 ? "A tie.\n\n" : $"{(diff > 0 ? job.Home : job.Away)} won by {Math.Abs(diff)} IMPs.\n\n");
                    sb.Append(cards);
                    if (job.Pbn != null) attach = Path.Combine(_runner.FolderOf(job), job.Pbn);
                    sb.Append("The attached PBN file holds every board, both rooms' auctions and play, and the scores.\n");
                    sb.Append(SeeTheMatch(job, _options));
                    break;
                default:
                    subject = $"Your robot match {match} was stopped";
                    sb.Append($"The match you asked for, {match}, stopped before the end");
                    if (job.Played is > 0) sb.Append(field ? $", after {job.Played} of {job.Total ?? job.Boards} boards" : $", after {job.Played} of {job.Total ?? job.Boards} boards ({job.Home} {job.HomeImps} - {job.AwayImps} {job.Away})");
                    // Why, when it is known: an interrupted match was cut off by a restart of the arena, not by a robot.
                    sb.Append(job.State == MatchState.Interrupted ? ", because the arena was restarted while it played. Nothing is wrong with the robots"
                              : job.State == MatchState.Failed && job.Error != null ? $": {job.Error}" : "");
                    sb.Append(".\n\nIf it is carried on, " + (DiscordPosts.Configured && !field ? "the result is posted on Discord" : "we will mail you the result") + " when it is over. You can reply to this mail to ask about it.\n");
                    break;
            }
            sb.Append($"\nThank you for your request.\n\n-- \nABRA - {AbraInfo.FullName}\n").Append(page).Append('\n');
            return (subject, sb.ToString(), attach);
        }
    }
}
