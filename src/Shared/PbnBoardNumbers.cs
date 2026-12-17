using System.Globalization;
using System.Text.RegularExpressions;

namespace Abra.Shared
{
    /// <summary>
    /// A match PBN as it is handed to people (mailed by Abra.MatchControl, downloaded from Abra.LiveHost's live
    /// page and past matches). Generated deals are numbered by the deal generator (90100585 ...), which is what
    /// reproduces them, so the file on disk keeps those numbers; the copy handed out numbers the boards 1, 2, ...
    /// in file order, as the live page shows them (<c>--watch-board-from 1</c>), and a header line gives the deal
    /// numbers. [Dealer] and [Vulnerable] are the deal's own and are left as they are.
    /// </summary>
    public static class PbnBoardNumbers
    {
        private static readonly Regex BoardTag = new(@"^\[Board ""([^""]*)""\]", RegexOptions.Multiline | RegexOptions.CultureInvariant);

        /// <summary>
        /// Numbers the boards 1, 2, ... in order of first appearance (both rooms of a board get the same number).
        /// A file already numbered 1, 2, ... comes back unchanged, so applying it twice is harmless.
        /// </summary>
        public static string Renumber(string pbn)
        {
            var labels = new Dictionary<string, int>(StringComparer.Ordinal);
            var order = new List<string>();
            string renumbered = BoardTag.Replace(pbn, m =>
            {
                string number = m.Groups[1].Value;
                if (!labels.TryGetValue(number, out int label))
                {
                    labels[number] = label = labels.Count + 1;
                    order.Add(number);
                }
                return $"[Board \"{label}\"]";
            });
            if (order.Count == 0 || order.Select((n, i) => n == (i + 1).ToString(CultureInfo.InvariantCulture)).All(same => same)) return pbn;

            // Where the deal numbers went: one range when they run on, else every pair.
            bool consecutive = order.All(n => long.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                && order.Select((n, i) => long.Parse(n, CultureInfo.InvariantCulture) - i).Distinct().Count() == 1;
            string note = consecutive
                ? $"% Boards numbered 1-{order.Count} as on the live page; board n is deal {order[0]} + n - 1 ({order[0]}-{order[^1]})."
                : "% Boards numbered 1-" + order.Count + " as on the live page; deals: "
                    + string.Join(" ", order.Select((n, i) => $"{i + 1}={n}")) + ".";
            // After the leading % comment lines, so "% PBN 2.1" / "% EXPORT" stay first.
            int at = 0;
            while (at < renumbered.Length && renumbered[at] == '%')
            {
                int eol = renumbered.IndexOf('\n', at);
                if (eol < 0) { at = renumbered.Length; break; }
                at = eol + 1;
            }
            string newline = renumbered.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            return renumbered.Insert(at, note + newline);
        }
    }
}
