using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>
    /// After the match: every call a FOREIGN engine ALERTED that Brill's model of that engine's
    /// system does not know is artificial. WBridge5 alerts with no text at all (the PBN note is a
    /// bare <c>*</c>), so the alert is the only evidence that a call is conventional -- and where
    /// the model reads the same call as natural, Brill has misread the auction. Board 91 of
    /// SeatMatch 20261007: WBridge5 alerted <c>1D-(1H)-2S</c>, a weak jump shift on a 4-count,
    /// while the model read 4+ spades forcing.
    ///
    /// <para>The model is asked, not loaded: SeatMatch carries no rule tree, so a Brill.Service
    /// that played in the match answers <c>/getresponses</c> (the authored rules for the call)
    /// and, where no rule makes the call, <c>/inferresponses</c> (the meaning inference gives it),
    /// both for the alerting engine's system. The call counts as KNOWN when any reading is marked
    /// artificial or belongs to a convention. The model reads the whole auction through that one
    /// system -- the same approximation <c>/getresponses</c> always makes.</para>
    ///
    /// <para>Printed in red at the end of the run and written to <c>&lt;out&gt;_alerts.txt</c>.
    /// Best effort: a service that cannot be asked costs the report, never the match.</para>
    /// </summary>
    internal sealed class AlertCheck
    {
        private sealed record AlertedCall(
            string Board, string Room, PbnPlayer Seat, string Team, string System,
            string Prefix, string Call, string? Explanation, PbnPlayer Dealer, PbnVulnerability Vulnerable);

        private sealed record Reading(string Means, string Requires, string? Convention, string? PostCondition, bool Artificial, bool Inferred);

        private readonly List<AlertedCall> _calls = new();
        private readonly object _gate = new();

        /// <summary>Records the alerted foreign calls of one room's auction.</summary>
        public void Add(RoomResult room, MatchOptions options)
        {
            var game = room.Game;
            var bids = room.Table.Auction.Bids;
            var calls = room.Table.Calls;
            // The final contract and the passes that close the auction are to play, whatever the
            // engine announces with them: Lia alerts a 7N with "no key cards missing, 13 tricks"
            // and the pass of partner's 5C with its own two-suiter -- a description, not an
            // agreement, and no later call reads them. A double of the contract is still checked.
            int finalBid = -1;
            for (int i = 0; i < calls.Count; i++)
                if (Token(calls[i]) is not ("P" or "X" or "XX")) finalBid = i;

            var seat = game.Dealer;
            for (int i = 0; i < calls.Count; i++, seat = seat.GetNextPlayer())
            {
                var bid = i < bids.Count ? bids[i] : null;
                if (bid == null || !bid.IsAlerted || bid.Origin != BidOrigin.External) continue;
                if (i == finalBid || (i > finalBid && Token(calls[i]) == "P")) continue;
                var team = TeamAt(seat, room.Room, options);
                if (team.Kind == SeatRobotKind.BrillService) continue;

                string? text = bid.Explanation?.Trim();
                if (text != null && text.StartsWith(PbnBid.ArtificialNoteMarker, StringComparison.Ordinal))
                    text = text[PbnBid.ArtificialNoteMarker.Length..].Trim();

                lock (_gate)
                    _calls.Add(new AlertedCall(
                        game.Board ?? "", room.Room, seat, team.Name, team.SystemName,
                        string.Join("-", calls.Take(i).Select(Token)), Token(calls[i]),
                        string.IsNullOrEmpty(text) ? null : text, game.Dealer, game.Vulnerable));
            }
        }

        /// <summary>
        /// Asks the model about every recorded call and prints those it does not know are
        /// artificial, in red. Returns the report file, or null when nothing was written.
        /// </summary>
        public async Task<string?> ReportAsync(MatchOptions options, string outPath, CancellationToken cancellationToken)
        {
            List<AlertedCall> calls;
            lock (_gate) calls = _calls.ToList();
            if (calls.Count == 0) return null;

            // Any Brill.Service that played can read any system it carries.
            string? server = new[] { options.Home, options.Away }
                .Where(t => t.Kind == SeatRobotKind.BrillService)
                .Select(t => t.BaseUrl.TrimEnd('/'))
                .FirstOrDefault();

            Console.WriteLine();
            if (server == null)
            {
                Console.WriteLine($"Alert check skipped: {calls.Count} alerted call(s) by a foreign engine, but no Brill.Service played to ask how the model reads them.");
                return null;
            }

            using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true })
            {
                Timeout = TimeSpan.FromSeconds(60),
            };

            HashSet<string> systems;
            try
            {
                systems = await GetSystemsAsync(http, server, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                Console.WriteLine($"Alert check skipped: {server}/systems did not answer ({ex.Message}).");
                return null;
            }

            // One question per (system, auction, call): the two rooms often reach the same position.
            var unknown = new List<(AlertedCall Call, List<Reading> Readings)>();
            var unchecked_ = new List<(AlertedCall Call, string Why)>();
            var cache = new Dictionary<string, List<Reading>?>(StringComparer.OrdinalIgnoreCase);
            int known = 0, asAnnounced = 0;
            foreach (var call in calls)
            {
                if (!systems.Contains(call.System))
                {
                    // /getresponses falls back to Brill's own system for a name it does not carry,
                    // which would judge the engine by Brill's agreements -- say so instead.
                    unchecked_.Add((call, $"{server} carries no system '{call.System}'"));
                    continue;
                }

                string key = $"{call.System}|{call.Dealer}|{call.Vulnerable}|{call.Prefix}|{call.Call}";
                if (!cache.TryGetValue(key, out var readings))
                {
                    try
                    {
                        readings = await ReadingsAsync(http, server, call, cancellationToken);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
                    {
                        readings = null;
                        unchecked_.Add((call, ex.Message));
                    }
                    cache[key] = readings;
                }
                if (readings == null) continue;

                if (readings.Any(r => r.Artificial || !string.IsNullOrWhiteSpace(r.Convention))) known++;
                else if (ReadAsAnnounced(call, readings)) asAnnounced++;
                else unknown.Add((call, readings));
            }

            // The model is asked WITHOUT the announcement, but at the table it is not always ignored:
            // ProcessBid hands the text to InferUndefinedBidMeaning only when no authored rule makes
            // the call. So an authored natural reading is a misreading Brill actually played with
            // (the text only records an ARTIFICIAL-DIVERGENCE gap), while an inferred one was read
            // through the announcement and is a defect of the model alone.
            var atTable = unknown.Where(u => u.Readings.Count > 0 && u.Readings.All(r => !r.Inferred)).ToList();
            var modelOnly = unknown.Except(atTable).ToList();

            var report = new StringBuilder();
            report.AppendLine($"Alerted calls by a foreign engine: {calls.Count}; the model knows {known} as artificial, "
                + $"{asAnnounced} it reads as announced, "
                + $"{unknown.Count} it reads as natural{(unchecked_.Count > 0 ? $", {unchecked_.Count} not checked" : "")}"
                + (unknown.Count > 0 ? $"; {atTable.Count} misread at the table, {modelOnly.Count} in the model only" : "")
                + ".");
            AppendSection(report, atTable,
                $"MISREAD AT THE TABLE ({atTable.Count}) -- an authored rule of the model makes the call, so the announcement was ignored:");
            AppendSection(report, modelOnly,
                $"MODEL ONLY ({modelOnly.Count}) -- no authored rule; at the table inference read the call WITH the announcement:");
            foreach (var (call, why) in unchecked_)
                report.AppendLine($"  not checked: board {call.Board} ({call.Room}) {call.Prefix}-{call.Call}*: {why}");
            string text = PlainSuits(report.ToString());

            string path = Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(outPath)) ?? ".",
                Path.GetFileNameWithoutExtension(outPath) + "_alerts.txt");
            try
            {
                File.WriteAllText(path, text);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"  {path} could not be written ({ex.Message})");
                path = "";
            }

            var previous = Console.ForegroundColor;
            if (unknown.Count > 0) Console.ForegroundColor = ConsoleColor.Red;
            try
            {
                Console.Write(text);
            }
            finally
            {
                Console.ForegroundColor = previous;
            }
            if (path.Length > 0) Console.WriteLine($"  (written to {path})");
            return path.Length > 0 ? path : null;
        }

        /// <summary>
        /// The model has no artificial reading, but its natural one IS what the engine announced. Some
        /// engines alert descriptions, not only conventions: Meadowlark announces every takeout
        /// double ("Takeout double") and its weak jump overcalls ("Weak jump overcall. Showing a 6
        /// card or longer spades..."), and 9 of its 34 alerts in the 2026-11-09 match were reported
        /// as misreadings though the model read every one of them correctly.
        /// <list type="bullet">
        /// <item>A <b>double</b> is never "natural": the only misreading an alert can expose is
        /// PENALTY for a call announced as something else. Read as announced unless every reading
        /// is a penalty double (and the announcement is not one).</item>
        /// <item>A <b>suit bid</b> whose announcement describes length in THAT suit and names no
        /// artificial device is natural by the engine's own account. A "weak"/"preemptive"
        /// announcement must also find a weak reading in the model, so a weak jump shift read as
        /// 4+ forcing (board 91 of SeatMatch 20261007) is still reported.</item>
        /// </list>
        /// A call with no announcement (WBridge5's bare alert) is never excused.
        /// </summary>
        private static bool ReadAsAnnounced(AlertedCall call, List<Reading> readings)
        {
            if (readings.Count == 0 || call.Explanation is not { } raw) return false;
            // Meadowlark opens an alerted text with "!" ("!Takeout double"); left on, "!secondary
            // support" would read as the PBN spade symbol "!S".
            string text = PlainSuits(raw).TrimStart('!', ' ').ToLowerInvariant();

            if (call.Call is "X" or "XX")
            {
                if (text.Contains("penalt")) return true;
                return !readings.All(r => Mentions(r, "penalt"));
            }

            if (call.Call.Length != 2 || !char.IsDigit(call.Call[0])) return false;
            char strain = call.Call[1];
            if (strain == 'N') return false;
            if (ArtificialWords.Any(text.Contains)) return false;

            string[] names = strain switch
            {
                'S' => new[] { "spade", "!s" },
                'H' => new[] { "heart", "!h" },
                'D' => new[] { "diamond", "!d" },
                _ => new[] { "club", "!c" },
            };
            if (!names.Any(text.Contains)) return false;

            if (text.Contains("weak") || text.Contains("preempt"))
                return readings.Any(r => Mentions(r, "weak") || Mentions(r, "preempt") || Mentions(r, "hcp <")
                                         || Mentions(r, "hcp<") || Mentions(r, "maxhcp") || Mentions(r, "loserlevel"));
            return true;
        }

        private static bool Mentions(Reading r, string word)
            => (r.Means + " " + r.Requires + " " + r.PostCondition).Contains(word, StringComparison.OrdinalIgnoreCase);

        /// <summary>Words in an announcement that make a suit bid conventional whatever suit it names.</summary>
        private static readonly string[] ArtificialWords =
        {
            "artificial", "transfer", "relay", "ask", "cue", "splinter", "stayman", "puppet", "michaels",
            "unusual", "two-suit", "two suit", "other major", "other minor", "shortness", "singleton", "void",
            "control", "keycard", "key card", "forcing", "drury", "truscott", "jordan", "bergen", "gerber",
            "ogust", "lebensohl", "help suit", "game try", "fourth suit", "4th suit", "new minor", "checkback",
        };

        private static void AppendSection(StringBuilder report, List<(AlertedCall Call, List<Reading> Readings)> section, string heading)
        {
            if (section.Count == 0) return;
            report.AppendLine();
            report.AppendLine("  " + heading);
            foreach (var (call, readings) in section.OrderBy(u => BoardOrder(u.Call.Board)).ThenBy(u => u.Call.Room))
            {
                report.AppendLine();
                report.AppendLine($"  Board {call.Board} ({call.Room}), {call.Team} at {call.Seat}, model {call.System}: "
                    + $"{(call.Prefix.Length == 0 ? "" : call.Prefix + "-")}{call.Call}*"
                    + (call.Explanation != null ? $"  -- announced \"{call.Explanation}\"" : "  -- no explanation"));
                if (readings.Count == 0)
                    report.AppendLine("      model: no rule, and inference gives no meaning");
                foreach (var r in readings)
                    report.AppendLine($"      model{(r.Inferred ? " (inferred)" : "")}: "
                        + (string.IsNullOrWhiteSpace(r.Means) ? "" : r.Means + " :: ")
                        + r.Requires
                        + (string.IsNullOrWhiteSpace(r.PostCondition) ? "" : $"  [{r.PostCondition}]"));
            }
        }

        private static async Task<HashSet<string>> GetSystemsAsync(HttpClient http, string server, CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync($"{server}/systems", ct));
            return doc.RootElement.EnumerateArray()
                .Select(e => e.GetString() ?? "")
                .Where(s => s.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private static async Task<List<Reading>> ReadingsAsync(HttpClient http, string server, AlertedCall call, CancellationToken ct)
        {
            string auction = WebUtility.UrlEncode(call.Prefix);
            string system = WebUtility.UrlEncode(call.System);

            var authored = await GetAsync(http, $"{server}/getresponses?auction={auction}&system={system}", ct);
            var mine = authored.Where(r => SameCall(r, call.Call)).Select(r => ToReading(r, inferred: false)).ToList();
            if (mine.Count > 0) return mine;

            // No authored rule makes the call: what inference gives it is what Brill reads.
            var inferred = await GetAsync(http,
                $"{server}/inferresponses?auction={auction}&bids={WebUtility.UrlEncode(call.Call)}&system={system}"
                + $"&dealer={call.Dealer}&vul={WebUtility.UrlEncode(call.Vulnerable.ToPbnString())}", ct);
            return inferred.Where(r => SameCall(r, call.Call)).Select(r => ToReading(r, inferred: true)).ToList();
        }

        private static async Task<List<JsonElement>> GetAsync(HttpClient http, string url, CancellationToken ct)
        {
            using var response = await http.GetAsync(url, ct);
            string body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{(int)response.StatusCode} from {url}: {body}");
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToList()
                : new List<JsonElement>();
        }

        private static bool SameCall(JsonElement r, string call)
            => string.Equals(Token(Str(r, "bid") ?? ""), call, StringComparison.OrdinalIgnoreCase);

        private static Reading ToReading(JsonElement r, bool inferred)
            => new(Str(r, "means") ?? "", Str(r, "requires") ?? "", Str(r, "convention"), Str(r, "postCondition"),
                   r.TryGetProperty("artificial", out var a) && a.ValueKind == JsonValueKind.True, inferred);

        private static string? Str(JsonElement e, string name)
            => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        /// <summary>
        /// Suit symbols as PBN's "!S"/"!H"/"!D"/"!C". Foreign announcements mix the two forms
        /// (Lia: "At least 4♠" beside "shortness !C"), and a paste into a chat input drops the
        /// symbols as invisible characters -- the announcement then names no suit.
        /// </summary>
        private static string PlainSuits(string text)
            => text.Replace("♠", "!S").Replace("♥", "!H").Replace("♦", "!D").Replace("♣", "!C");

        /// <summary>The rule files' spelling of a call: "Pass" is "P".</summary>
        private static string Token(string call)
        {
            string c = call.Trim().ToUpperInvariant();
            return c is "PASS" or "AP" ? "P" : c;
        }

        private static int BoardOrder(string board)
            => int.TryParse(board, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : int.MaxValue;

        /// <summary>The team seated at <paramref name="seat"/> in <paramref name="room"/> -- as the PBN's player tags name it.</summary>
        private static TeamSpec TeamAt(PbnPlayer seat, string room, MatchOptions options)
        {
            if (options.EntrantSeat is PbnPlayer entrant)
                return seat == entrant ? options.Away : options.Home;
            bool homeIsNs = room == MatchRunner.OpenRoom;
            bool ns = seat is PbnPlayer.N or PbnPlayer.S;
            return ns == homeIsNs ? options.Home : options.Away;
        }
    }
}
