using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Abra.MatchControl
{
    /// <summary>
    /// Cadabra's figures for a match as comment lines in its PBN, after the lines that say what each team plays and reads.
    ///
    /// <para>Only figures the live page's data has too, as the PBN can be downloaded there. Which calls were not as explained, and
    /// the alerts, stay in the report (<see cref="MatchRunner.ForLivePage"/>).</para>
    /// </summary>
    internal static class PbnAnalysis
    {
        /// <summary>The block as <see cref="Add"/> writes it: its first line and the indented ones after it.</summary>
        private static readonly Regex Block = new(@"(?:^%\r?\n)?^% Analysis by [^\n]*(?:\n|\z)(?:^%   [^\n]*(?:\n|\z))*", RegexOptions.Multiline | RegexOptions.CultureInvariant);

        /// <summary>The PBN with the figures last in its header, in place of those of an earlier analysis. The boards are not touched.</summary>
        public static string Add(string pbn, JsonNode? report)
        {
            if (Lines(report) is not { Count: > 0 } lines) return pbn;
            int at = 0;
            while (at < pbn.Length && pbn[at] == '%')
            {
                int end = pbn.IndexOf('\n', at);
                at = end < 0 ? pbn.Length : end + 1;
            }
            string newline = pbn.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            string header = Block.Replace(pbn[..at], "");
            if (header.Length > 0 && !header.EndsWith('\n')) header += newline;
            return header + string.Concat(lines.Select(l => l + newline)) + pbn[at..];
        }

        private static List<string> Lines(JsonNode? report)
        {
            var lines = new List<string>();
            if (report is not JsonObject r || Text(r["team1"]) is not { Length: > 0 } team1) return lines;
            lines.Add("%");
            lines.Add($"% Analysis by {Text(r["generatedBy"]) ?? "Cadabra"}. Double dummy sees all four hands, so no figure is a verdict on a single decision.");

            if (r["split"] is JsonObject split)
            {
                int unsolved = Int(split["unsolved"]);
                Fact(lines, "Result", $"bidding {Signed(split["bidding"])}, card play {Signed(split["cardplay"])}, together {Signed(split["asPlayed"])} IMPs (+ is good for {team1})"
                    + (unsolved > 0 ? $"; {unsolved} board(s) could not be solved and are left out" : ""));
            }
            if (r["contracts"] is JsonObject contracts)
                Fact(lines, "Contracts", $"the same on {Int(contracts["same"]?["boards"])} boards ({Signed(contracts["same"]?["imps"])} IMPs), "
                    + $"different on {Int(contracts["different"]?["boards"])} ({Signed(contracts["different"]?["imps"])} IMPs)");
            if (r["confidence"] is JsonObject sure)
                Fact(lines, "Certainty", $"{Signed(sure["impsPerBoard"], "0.00")} IMPs a board, give or take {Number(sure["margin95"]).ToString("0.00", CultureInfo.InvariantCulture)} (95%): "
                    + ((bool?)sure["decided"] == true ? "more than chance" : "too few boards to say who is better"));

            foreach (var team in Items(r["teams"]))
            {
                string? name = Text(team["name"]);
                JsonObject? Own(string list, Func<JsonObject, bool>? which = null)
                    => Items(r[list]).FirstOrDefault(x => Text(x["team"]) == name && (which == null || which(x)));

                lines.Add($"%   {name}");
                if (Own("describedCalls") is { } calls)
                {
                    int known = Int(calls["checked"]);
                    TeamFact(lines, "Explained", $"{Int(calls["explained"])} of {Int(calls["calls"])} calls"
                        + (known == 0 ? "; none could be checked" : $"; {known} could be checked: {Part(calls["within"], known)} as explained, "
                            + $"{Part(calls["near"], known)} near (up to 2 points or 1 card outside), {Part(calls["far"], known)} far off"));
                }
                TeamFact(lines, "Declared", $"{Int(team["declared"])} contracts, {Int(team["made"])} made, {Int(team["makeableDd"])} makeable double dummy");
                TeamFact(lines, "Games", $"held {Int(team["gameAvailable"])}, bid {Int(team["gameBid"])} of them");
                TeamFact(lines, "Slams", $"held {Int(team["slamAvailable"])}, bid {Int(team["slamBid"])} of them");
                TeamFact(lines, "Doubled", $"{Int(team["doubled"])} contracts, {Int(team["doubledDown"])} down");
                TeamFact(lines, "Tricks", $"declarer {Signed(team["declarerVsDd"])}, defence {Signed(team["defenceVsDd"])} against double dummy");
                if (Own("leads", l => Text(l["strain"]) == "all") is { } leads)
                    TeamFact(lines, "Leads", $"{Int(leads["leads"])}, {Number(leads["ddolar"]).ToString("0.0", CultureInfo.InvariantCulture)}% cost nothing double dummy, {Int(leads["tricksLost"])} tricks lost");
            }
            return lines;
        }

        private static void Fact(List<string> lines, string label, string value) => lines.Add($"%   {label + ":",-11}{value}");
        private static void TeamFact(List<string> lines, string label, string value) => lines.Add($"%     {label + ":",-11}{value}");

        private static IEnumerable<JsonObject> Items(JsonNode? list) => (list as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();
        /// <summary>On one line, whatever it holds: a second line would not be a comment.</summary>
        private static string? Text(JsonNode? value) => value is JsonValue v && v.TryGetValue(out string? s) ? Regex.Replace(s, @"[\p{C}\s]+", " ").Trim() : null;
        private static double Number(JsonNode? value) => value is JsonValue v && v.TryGetValue(out double d) ? d : 0;
        private static int Int(JsonNode? value) => (int)Number(value);
        private static string Signed(JsonNode? value, string format = "0") => Number(value).ToString($"+{format};-{format};{format}", CultureInfo.InvariantCulture);
        private static string Part(JsonNode? value, int of) => $"{Int(value)} ({(100.0 * Int(value) / of).ToString("0.0", CultureInfo.InvariantCulture)}%)";
    }
}
