using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Abra.MatchControl
{
    /// <summary>
    /// Posts to a Discord channel when a match goes on the live page, and its result when it ends. The channel's
    /// webhook is <c>DISCORD_LIVE_WEBHOOK</c>; without one nothing is posted. The URL is a password -- whoever
    /// has it can post in the channel -- so it is never logged.
    ///
    /// <para>Each post goes out ONCE: what was posted is kept in <c>discord.json</c> in the data folder, so a
    /// restart, a pause or a Continue does not repeat it. Only a match whose start was posted gets a result, so
    /// switching this on does not post old results.</para>
    /// </summary>
    public sealed class DiscordPosts : BackgroundService
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
        private static readonly Regex Webhook = new(@"^https://(\w+\.)?discord(app)?\.com/api/(v\d+/)?webhooks/\d+/[\w-]+$", RegexOptions.Compiled);
        /// <summary>A result Discord would not take for this long is no longer news.</summary>
        internal static readonly TimeSpan ResultMaxAge = TimeSpan.FromHours(12);
        private const string Start = "start";

        private readonly HttpClient _http;
        private readonly MatchRunner _runner;
        private readonly MatchRunnerOptions _options;
        private readonly ILogger<DiscordPosts> _log;
        private readonly string _file;
        private readonly string? _webhook;
        private Dictionary<string, List<string>> _posted = new();
        private DateTime _notBefore = DateTime.MinValue;
        private string? _lastError;

        public DiscordPosts(IHttpClientFactory factory, MatchRunner runner, MatchRunnerOptions options, ILogger<DiscordPosts> log)
        {
            _http = factory.CreateClient("discord");
            _runner = runner;
            _options = options;
            _log = log;
            _file = Path.Combine(options.DataDir, "discord.json");
            _webhook = Environment.GetEnvironmentVariable("DISCORD_LIVE_WEBHOOK")?.Trim() is { Length: > 0 } w ? w : null;
        }

        /// <summary>
        /// Whether the live matches are posted: the requester's "started" and "result" mails are then not sent
        /// (<see cref="RequestMailer"/>), as the request form points to Discord instead.
        /// </summary>
        public static bool Configured => Environment.GetEnvironmentVariable("DISCORD_LIVE_WEBHOOK")?.Trim() is { Length: > 0 } w && IsWebhook(w);

        internal static bool IsWebhook(string url) => Webhook.IsMatch(url);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (_webhook == null) { _log.LogInformation("Discord: no DISCORD_LIVE_WEBHOOK, nothing is posted."); return; }
            if (!IsWebhook(_webhook)) { _log.LogError("Discord is off: DISCORD_LIVE_WEBHOOK is not a Discord webhook URL."); return; }
            if (!Load()) return;
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await PostDueAsync(stoppingToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                // Never fatal: an exception out of a BackgroundService would stop Match Control and its matches.
                catch (Exception ex) { _log.LogError(ex, "Discord: a pass failed."); }
                try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>
        /// The post this match is owed now: "start" while it plays on the live page, or anywhere for a requested match
        /// (<see cref="MatchJob.Requested"/>), then "result:&lt;run&gt;" when it
        /// has finished (a Continue of a finished match gives a new result). Null when there is none.
        /// </summary>
        internal static string? Due(MatchJob job, IReadOnlyCollection<string> posted, string? publishUrl, DateTime utc)
        {
            // A table against a field is a robot author's own test, not a match: never on Discord (the arena's choice, 2026-12-25).
            if (job.EntrantSeat != null) return null;
            if (!posted.Contains(Start))
            {
                bool onPage = job.OnAir || job.Beside || (job.Stream && !string.IsNullOrEmpty(publishUrl));
                return (onPage || job.Requested) && job.State == MatchState.Running && !job.Paused ? Start : null;
            }
            if (job.State != MatchState.Finished || job.Played is not > 0 || utc - job.EndedUtc > ResultMaxAge) return null;
            string result = "result:" + job.Continued.ToString(CultureInfo.InvariantCulture);
            return posted.Contains(result) ? null : result;
        }

        /// <summary>The message: one embed, mentioning nobody (a title can hold text from a public request).</summary>
        internal static object Compose(MatchJob job, string kind, MatchRunnerOptions options)
        {
            string home = job.TournamentHomeName ?? job.Home, away = job.TournamentAwayName ?? job.Away;
            string title = string.IsNullOrWhiteSpace(job.Title) ? $"{home} v {away}" : job.Title.Trim();
            var lines = new List<string>();
            // A requested match the visitor wanted off the live page: no link to a page that shows another match.
            bool shown = job.Stream || job.OnAir || job.Beside;
            // The match's own address, not the live page's: that shows another match when this one is paused or over.
            string? url = kind == Start && !shown ? null : options.MatchUrl(job.Id);
            if (kind == Start)
            {
                lines.Add($"**{Plain(home)}** v **{Plain(away)}**, {Boards(job.Boards - Math.Max(0, job.Start - 1))}" + (shown ? "" : ", played off the live page"));
            }
            else
            {
                lines.Add($"**{Plain(home)} {TournamentDetails.Score(job)} {Plain(away)}** (IMPs, {Boards(job.Played ?? 0)})");
                if (job.Void > 0) lines.Add($"{Boards(job.Void)} void");
            }
            if (MatchRunner.TournamentLink(job, options.SiteUrl) is { } link) lines.Add($"[{link.Text}]({link.Url})");

            string heading = (kind != Start ? "Result: " : job.Recorded ? "On the live page now, recorded: " : shown ? "Live now: " : "Started: ") + Plain(title);
            var embed = new Dictionary<string, object>
            {
                ["title"] = heading.Length <= 256 ? heading : heading[..255] + "…",
                ["description"] = string.Join("\n", lines),
                ["color"] = kind == Start ? 0xD92D20 : 0x2563EB,
            };
            if (url != null) embed["url"] = url;
            return new { username = "ABRA Live", allowed_mentions = new { parse = Array.Empty<string>() }, embeds = new[] { embed } };
        }

        private static string Boards(int n) => n == 1 ? "1 board" : $"{n} boards";

        /// <summary>Text with Discord's markdown characters escaped.</summary>
        internal static string Plain(string text) => Regex.Replace(text, @"([\\*_~`|\[\]<>])", @"\$1");

        private async Task PostDueAsync(CancellationToken ct)
        {
            if (DateTime.UtcNow < _notBefore) return;
            foreach (var job in _runner.Snapshot())
            {
                var posted = _posted.TryGetValue(job.Id, out var p) ? p : new List<string>();
                if (Due(job, posted, _options.PublishUrl, DateTime.UtcNow) is not { } kind) continue;
                if (!await SendAsync(job, kind, ct).ConfigureAwait(false)) return;   // Discord is down or busy: all of it later
                posted.Add(kind);
                _posted[job.Id] = posted;
                Save();
            }
        }

        /// <summary>True when the post is settled: taken, or refused for good. False = try again later.</summary>
        private async Task<bool> SendAsync(MatchJob job, string kind, CancellationToken ct)
        {
            string error;
            var wait = TimeSpan.FromMinutes(1);
            try
            {
                using var r = await _http.PostAsJsonAsync(_webhook + "?wait=true", Compose(job, kind, _options), ct).ConfigureAwait(false);
                if (r.IsSuccessStatusCode)
                {
                    _lastError = null;
                    _log.LogInformation("Discord: {Kind} of match {Id} ({Title}) posted.", kind, job.Id, job.Title);
                    return true;
                }
                if (r.StatusCode == HttpStatusCode.BadRequest)   // this message is at fault; the next one may be fine
                {
                    _log.LogError("Discord refused the {Kind} of match {Id}: {Body}", kind, job.Id, await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    return true;
                }
                if (r.Headers.RetryAfter?.Delta is { } after && after > wait) wait = after;
                error = $"HTTP {(int)r.StatusCode}" + (r.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized ? " (is the webhook deleted?)" : "");
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                error = ex is HttpRequestException h ? h.HttpRequestError.ToString() : "no answer in time";
            }
            _notBefore = DateTime.UtcNow + wait;
            if (error != _lastError) _log.LogWarning("Discord: not posted, tried again every minute: {Error}", error);
            _lastError = error;
            return false;
        }

        private bool Load()
        {
            try
            {
                if (File.Exists(_file)) _posted = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(_file), Json) ?? new();
                return true;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // Unreadable is not "nothing posted": stay off rather than post everything again.
                _log.LogError("Discord is off: cannot read {File}: {Message}", _file, ex.Message);
                return false;
            }
        }

        private void Save()
        {
            try
            {
                string tmp = _file + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_posted, Json));
                File.Move(tmp, _file, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogError("Discord: cannot save {File}: {Message}", _file, ex.Message);
            }
        }
    }
}
