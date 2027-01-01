using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Abra.MatchControl
{
    /// <summary>A tournament among the matches: a round robin made here, or the matches another program gave the same tournament.</summary>
    /// <param name="Key">What the page asks for it by.</param>
    /// <param name="Waiting">Matches queued or playing: while there are any, a report covers what has been played.</param>
    public sealed record TournamentGroup(string Key, string Title, IReadOnlyList<MatchJob> Finished, int Waiting, DateTime LastUtc);

    /// <summary>
    /// A report for each robot over all its matches in a tournament: the matches' PBN files and Cadabra's reports on them go to
    /// Cadabra (<c>POST /api/analyse-tournament</c>), and every robot gets a page of its own that can be sent to its author.
    ///
    /// <para>Made when it is asked for and kept in &lt;data&gt;/tournament-reports until a match of the tournament changes, so it
    /// is never behind the results. It stays in Match Control: nothing here goes to the live page.</para>
    /// </summary>
    public sealed class TournamentReports
    {
        private static readonly HttpClient Cadabra = new() { Timeout = TimeSpan.FromMinutes(5) };

        private readonly MatchRunner _runner;
        private readonly MatchRunnerOptions _options;
        private readonly string _dir;
        private readonly SemaphoreSlim _oneAtATime = new(1, 1);

        public TournamentReports(MatchRunner runner, MatchRunnerOptions options)
        {
            (_runner, _options) = (runner, options);
            _dir = Path.Combine(options.DataDir, "tournament-reports");
        }

        public bool Enabled => !string.IsNullOrEmpty(_options.CadabraUrl);

        public List<TournamentGroup> Groups() => GroupsOf(_runner.Snapshot(), _runner.Events());

        /// <summary>Every tournament with a finished match, the latest first.</summary>
        internal static List<TournamentGroup> GroupsOf(IEnumerable<MatchJob> jobs, IReadOnlyList<RoundRobinEvent> events)
            => jobs.Where(j => !j.Recorded).Select(j => (Job: j, Key: KeyOf(j))).Where(x => x.Key != null).GroupBy(x => x.Key!, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var all = g.Select(x => x.Job).ToList();
                    var finished = all.Where(RoundRobinPlan.Scored).OrderBy(j => j.Round).ThenBy(j => j.MatchNo).ThenBy(j => j.EndedUtc).ToList();
                    string title = events.FirstOrDefault(e => e.Id == all[0].EventId)?.Title ?? all[0].Tournament ?? all[0].Title.Split(" - ")[0];
                    return new TournamentGroup(g.Key, title, finished, all.Count(j => j.State is MatchState.Queued or MatchState.Running),
                        finished.Max(j => j.EndedUtc) ?? default);
                })
                .Where(g => g.Finished.Count > 0).OrderByDescending(g => g.LastUtc).ToList();

        private static string? KeyOf(MatchJob job)
            => job.EventId is { Length: > 0 } e ? "event:" + e : job.TournamentId is { Length: > 0 } t ? "site:" + t : job.Tournament is { Length: > 0 } n ? "name:" + n : null;

        /// <summary>The teams as the tournament names them: a robot entered on two cards is two teams.</summary>
        internal static (string Home, string Away) TeamsOf(MatchJob job, RoundRobinEvent? evt)
            => evt != null ? (evt.Label(evt.HomeOf(job)), evt.Label(evt.AwayOf(job))) : (job.TournamentHomeName ?? job.Home, job.TournamentAwayName ?? job.Away);

        /// <summary>The report as Cadabra wrote it, or why there is none.</summary>
        public async Task<(JsonObject? Report, string? Error)> GetAsync(string key, CancellationToken ct)
        {
            if (!Enabled) return (null, "There is no Cadabra (CADABRA_URL), which makes the reports.");
            await _oneAtATime.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (Groups().FirstOrDefault(g => g.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) is not { } group) return (null, "There is no such tournament with a finished match.");
                string file = Path.Combine(_dir, Hash(group.Key)[..16] + ".json"), stamp = StampOf(group);
                if (Kept(file, stamp) is { } kept) return (kept, null);

                var evt = group.Key.StartsWith("event:", StringComparison.Ordinal) ? _runner.FindEvent(group.Key["event:".Length..]) : null;
                var matches = new List<object>();
                foreach (var job in group.Finished)
                {
                    if (_runner.MatchPbnPath(job) is not { } pbn || !File.Exists(pbn)) continue;
                    var (home, away) = TeamsOf(job, evt);
                    matches.Add(new { title = MatchTitle(job, home, away), home, away, pbn = await File.ReadAllTextAsync(pbn, ct).ConfigureAwait(false), report = ReportOf(job) });
                }
                if (matches.Count == 0) return (null, "The PBN files of its matches are missing.");

                JsonObject? report;
                try
                {
                    using var answer = await Cadabra.PostAsJsonAsync(_options.CadabraUrl!.TrimEnd('/') + "/api/analyse-tournament", new { title = group.Title, matches }, ct).ConfigureAwait(false);
                    string text = await answer.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    if (answer.StatusCode == HttpStatusCode.NotFound) return (null, "This Cadabra is too old to make tournament reports. Update it together with Match Control.");
                    if (!answer.IsSuccessStatusCode) return (null, $"Cadabra answered {(int)answer.StatusCode}: {(text.Length > 300 ? text[..300] : text)}");
                    report = JsonNode.Parse(text) as JsonObject;
                }
                catch (HttpRequestException ex) { return (null, $"Cadabra does not answer at {_options.CadabraUrl}: {ex.Message}"); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, "Cadabra did not answer in time."); }
                if (report == null) return (null, "Cadabra's answer is not a report.");

                report["waiting"] = group.Waiting;
                Directory.CreateDirectory(_dir);
                string part = file + ".part";
                await File.WriteAllTextAsync(part, new JsonObject { ["stamp"] = stamp, ["report"] = report.DeepClone() }.ToJsonString(), ct).ConfigureAwait(false);
                File.Move(part, file, overwrite: true);
                return (report, null);
            }
            finally { _oneAtATime.Release(); }
        }

        private static JsonObject? Kept(string file, string stamp)
        {
            try { return File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonObject o && (string?)o["stamp"] == stamp ? o["report"]?.DeepClone() as JsonObject : null; }
            catch (Exception ex) when (ex is JsonException or IOException) { return null; }   // made again
        }

        /// <summary>What the report depends on: which matches, which run of each, and whether each is analysed. And the program that made it.</summary>
        private static string StampOf(TournamentGroup group)
            => Hash(Abra.Shared.AbraInfo.Version + "|" + group.Title + "|" + group.Waiting + "|" + string.Join("|", group.Finished.Select(j => $"{j.Id},{j.Continued},{j.Played},{j.HomeImps},{j.AwayImps},{j.Analysis},{j.EndedUtc:O}")));

        private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

        /// <summary>A match's own analysis; null when it has none, or one that cannot be read.</summary>
        private JsonNode? ReportOf(MatchJob job)
        {
            if (job.Analysis != AnalysisState.Done || job.AnalysisFile is not { } name) return null;
            try { return JsonNode.Parse(File.ReadAllText(Path.Combine(_runner.FolderOf(job), name))); }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
        }

        private static string MatchTitle(MatchJob job, string home, string away)
        {
            string where = job.TournamentStage is { Length: > 0 } s ? TournamentDetails.StageText(s) : "";
            if (job.Round > 0) where += (where.Length > 0 ? ", round " : "Round ") + job.Round.ToString(CultureInfo.InvariantCulture);
            return (where.Length > 0 ? where + ": " : "") + $"{home} v {away}";
        }

        // ------------------------------------------------------------------ The pages

        public static string FileName(string robot) => new string(robot.Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '_').ToArray()) + ".html";

        /// <summary>Every robot's page in one zip.</summary>
        public static byte[] Zip(JsonObject report)
        {
            using var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string robot in Robots(report).Select(r => (string)r["name"]!))
                {
                    string name = FileName(robot);
                    for (int n = 2; !used.Add(name); n++) name = FileName($"{robot}-{n}");
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                    writer.Write(Page(report, robot));
                }
            }
            return memory.ToArray();
        }

        private static IEnumerable<JsonObject> Robots(JsonObject report) => List(report, "robots");
        private static IEnumerable<JsonObject> List(JsonObject o, string name) => (o[name] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();
        private static int N(JsonObject? o, string name) => o?[name] is JsonValue v && v.TryGetValue(out int n) ? n : 0;
        private static string H(JsonNode? text) => WebUtility.HtmlEncode(text?.ToString() ?? "");
        private static string Signed(int n) => n > 0 ? $"+{n}" : n.ToString(CultureInfo.InvariantCulture);

        /// <summary>One robot's page: a single file with nothing to fetch, so it can be mailed. Null when the robot is not in the report.</summary>
        public static string? Page(JsonObject report, string robot)
        {
            var all = Robots(report).ToList();
            if (all.FirstOrDefault(r => (string?)r["name"] == robot) is not { } me) return null;
            var f = me["figures"] as JsonObject;
            var d = me["describedCalls"] as JsonObject;
            var matches = List(me, "matches").ToList();
            int analysed = N(me, "analysed"), waiting = N(report, "waiting");
            var b = new StringBuilder();
            b.Append($$"""
                <!doctype html>
                <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
                <title>{{H(robot)}} - {{H(report["title"])}}</title>
                <style>
                  :root { color-scheme: light dark; }
                  body { font: 16px/1.5 system-ui, sans-serif; max-width: 1000px; margin: 2rem auto; padding: 0 1rem; }
                  h1 { margin-bottom: 0; } h2 { margin-top: 2rem; }
                  .note { opacity: .75; } .scroll { overflow-x: auto; }
                  table { border-collapse: collapse; } th, td { text-align: left; vertical-align: top; padding: .3rem .8rem .3rem 0; border-bottom: 1px solid #8886; }
                  .n { text-align: right; font-variant-numeric: tabular-nums; white-space: nowrap; }
                </style></head><body>
                <h1>{{H(robot)}}</h1>
                <p class="note">{{H(report["title"])}}: {{matches.Count}} {{(matches.Count == 1 ? "match" : "matches")}}, {{N(me, "boards")}} boards, {{Signed(N(me, "imps"))}} IMPs on the boards, without any carry-over.{{(waiting > 0 ? $" The tournament is not over: {waiting} of its matches are still to be finished." : "")}}</p>

                """);

            b.Append("<h2>Were the calls as explained?</h2>\n");
            if (N(d, "checked") == 0)
                b.Append($"<p>This could not be checked: {(N(d, "explained") == 0 ? "the calls had no explanations" : "no explanation stated high-card points or suit lengths that could be read with certainty")}.</p>\n");
            else
            {
                string Share(JsonObject? o, string name) => N(o, "checked") == 0 ? "-" : (100.0 * N(o, name) / N(o, "checked")).ToString("0.0", CultureInfo.InvariantCulture) + "%";
                var field = new JsonObject();
                foreach (string name in new[] { "checked", "within", "near", "far" }) field[name] = all.Sum(r => N(r["describedCalls"] as JsonObject, name));
                b.Append($"<p>{N(d, "calls")} calls, {N(d, "explained")} with an explanation. {N(d, "checked")} explanations stated high-card points or suit lengths, and were compared with the hand.</p>\n");
                b.Append("<div class=\"scroll\"><table><tr><th></th><th class=\"n\">").Append(H(robot)).Append("</th><th class=\"n\">All robots</th></tr>\n");
                foreach (var (label, name) in new[] { ("As explained", "within"), ("Near: up to 2 points or 1 card outside", "near"), ("Far off: more than that", "far") })
                    b.Append($"<tr><td>{label}</td><td class=\"n\">{N(d, name)} ({Share(d, name)})</td><td class=\"n\">{Share(field, name)}</td></tr>\n");
                b.Append("</table></div>\n");
                var mismatches = List(me, "mismatches").ToList();
                var patterns = mismatches.Where(m => (bool?)m["pattern"] == true).ToList();
                var single = mismatches.Except(patterns).ToList();
                if (patterns.Count > 0)
                {
                    b.Append("<h3>Too often to be chance</h3>\n<p>The explanation or the bidding is probably wrong; which of them, the hands may tell.</p>\n");
                    Mismatches(b, patterns);
                }
                else b.Append("<p>No call was far off so often that it cannot be chance.</p>\n");
                if (single.Count > 0)
                {
                    b.Append("<h3>Far off at least once</h3>\n<p>This may be judgement or a psych, and nothing to change.</p>\n");
                    Mismatches(b, single);
                }
            }

            if (me["alerts"] is JsonObject alerts && N(alerts, "bids") > 0)
            {
                int alerted = N(alerts, "alerted");
                b.Append("<h2>Artificial bids without an alert</h2>\n");
                b.Append($"<p>An alert tells the opponents that a bid is artificial. {(alerted == 0 ? $"None of the {N(alerts, "bids")} bids was alerted." : $"{alerted} of the {N(alerts, "bids")} bids were alerted.")}</p>\n");
                var bids = List(me, "unalertedBids").ToList();
                foreach (var (evidence, title, about) in new[]
                {
                    ("explanation", "The explanation says it is artificial", "The robot explains the bid as a convention, or as a short suit, but does not alert it."),
                    ("hand", "The hand says so", "The suit had not been bid by the partnership and the player held two cards or fewer, or passed with 14 points or more before anyone had opened. Now and then that is a natural bid."),
                })
                    if (bids.Where(x => (string?)x["evidence"] == evidence).ToList() is { Count: > 0 } some)
                    {
                        b.Append($"<h3>{title}</h3>\n<p>{about}</p>\n<div class=\"scroll\"><table><tr><th>Bid</th><th class=\"n\">Hands</th><th>Explanation</th><th>Examples</th></tr>\n");
                        foreach (var u in some)
                        {
                            b.Append($"<tr><td>{H(u["call"])} {((string?)u["after"] is { Length: > 0 } a ? "after " + H(a) : "as opening")}</td><td class=\"n\">{N(u, "times")} of {N(u, "uses")}{(N(u, "alsoAlerted") is > 0 and var also ? $"<br>alerted {also} other {(also == 1 ? "time" : "times")}" : "")}</td><td>{((string?)u["explanation"] is { Length: > 0 } text ? H(text) : "none")}</td><td>");
                            b.Append(string.Join("<br>", List(u, "examples").Select(e => $"{H(e["hand"])}: {H(e["difference"])} <span class=\"note\">({H(e["match"])}, board {H(e["board"])} {H(e["room"])}, {H(e["player"])})</span>")));
                            b.Append("</td></tr>\n");
                        }
                        b.Append("</table></div>\n");
                    }
                if (bids.Count == 0) b.Append("<p>No artificial bid without an alert was found. A bid that is artificial but made on three cards or more can only be seen from its explanation.</p>\n");
            }

            if (f != null)
            {
                b.Append("<h2>Bidding and play</h2>\n");
                if (analysed < matches.Count) b.Append($"<p>From the {analysed} of {matches.Count} matches that are analysed.</p>\n");
                b.Append("<div class=\"scroll\"><table><tr><th></th><th class=\"n\">").Append(H(robot)).Append("</th><th class=\"n\">All robots</th></tr>\n");
                var figures = all.Select(r => r["figures"] as JsonObject).Where(x => x != null).ToList();
                static string Rate(double top, double bottom, double factor, string format, string unit) => bottom == 0 ? "-" : (factor * top / bottom).ToString(format, CultureInfo.InvariantCulture) + unit;
                void Row(string label, string top, string bottom, double factor = 100, string format = "0.0", string unit = "%")
                    => b.Append($"<tr><td>{label}</td><td class=\"n\">{Rate(N(f, top), N(f, bottom), factor, format, unit)}</td><td class=\"n\">{Rate(figures.Sum(x => N(x, top)), figures.Sum(x => N(x, bottom)), factor, format, unit)}</td></tr>\n");
                b.Append($"<tr><td>IMPs won in the bidding: the contracts reached, scored double dummy</td><td class=\"n\">{Signed(N(f, "bidding"))}</td><td></td></tr>\n");
                b.Append($"<tr><td>IMPs won in the card play</td><td class=\"n\">{Signed(N(f, "cardplay"))}</td><td></td></tr>\n");
                Row("Contracts made", "made", "declared");
                Row("Games bid, of those that could be made double dummy", "gameBid", "gameAvailable");
                Row("Slams bid, of those that could be made double dummy", "slamBid", "slamAvailable");
                Row("Tricks as declarer against double dummy, per contract", "declarerVsDd", "declared", 1, "+0.00;-0.00;0.00", "");
                Row("Tricks in defence against double dummy, per opening lead", "defenceVsDd", "openingLeads", 1, "+0.00;-0.00;0.00", "");
                Row("Opening leads that cost a trick double dummy", "leadsThatCost", "openingLeads");
                b.Append("</table></div>\n<p class=\"note\">Double dummy sees all four hands. The right bid or card at the table may cost on the actual cards, so compare the two columns rather than reading one alone.</p>\n");
            }

            b.Append("<h2>Match by match</h2>\n<div class=\"scroll\"><table><tr><th>Match</th><th class=\"n\">Boards</th><th class=\"n\">IMPs</th><th class=\"n\">Bidding</th><th class=\"n\">Card play</th></tr>\n");
            foreach (var m in matches)
                b.Append($"<tr><td>{H(m["title"])}</td><td class=\"n\">{N(m, "boards")}</td><td class=\"n\">{Signed(N(m, "imps"))}</td><td class=\"n\">{(m["bidding"] == null ? "-" : Signed(N(m, "bidding")))}</td><td class=\"n\">{(m["cardplay"] == null ? "-" : Signed(N(m, "cardplay")))}</td></tr>\n");
            b.Append("</table></div>\n");
            b.Append($"<p class=\"note\">Made by {H(report["generatedBy"])} for {H(Abra.Shared.AbraInfo.Title)}.</p>\n</body></html>\n");
            return b.ToString();
        }

        private static void Mismatches(StringBuilder b, List<JsonObject> list)
        {
            b.Append("<div class=\"scroll\"><table><tr><th>Call</th><th class=\"n\">Far off</th><th>Explanation</th><th>Examples</th></tr>\n");
            foreach (var m in list)
            {
                b.Append($"<tr><td>{H(m["call"])}, {H(m["situation"])}</td><td class=\"n\">{N(m, "far")} of {N(m, "uses")}</td><td>{H(m["explanation"])}</td><td>");
                b.Append(string.Join("<br>", List(m, "examples").Select(e =>
                    $"{H(e["hand"])} after {((string?)e["auction"] is { Length: > 0 } a ? H(a) : "no call")}: {H(e["difference"])} <span class=\"note\">({H(e["match"])}, board {H(e["board"])} {H(e["room"])}, {H(e["player"])})</span>")));
                b.Append("</td></tr>\n");
            }
            b.Append("</table></div>\n");
        }
    }
}
