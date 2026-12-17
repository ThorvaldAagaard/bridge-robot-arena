using System.Text.Json;

namespace SeatApi
{
    /// <summary>
    /// Keeps a request's <c>meanings</c> within what the robot's web server takes on one URL. Every explanation
    /// of the auction so far rides on each later request (SeatApiRobot.AppendMeaningsAsync), and the servers
    /// refuse a long request line. A 414 voids the board -- board 1 of RoboBridge v WBridge5, 2026-11-25, with
    /// RoboBridge's 2 KB rule formulas in the explanations. SeatApiRobot.TidyExplanation caps each explanation
    /// at 300 characters; this caps the whole array.
    ///
    /// <para>Shortening goes in rounds -- every entry over 120 characters cut to 120, then 60, then 30, then
    /// emptied -- and within a round the OLDEST entry first, stopping as soon as the array fits: the calls
    /// just made matter most to the decision in hand. An emptied alerted entry keeps its marker <c>*</c>, so the
    /// robot still knows the call was artificial. Entries are cut, never dropped: entry i still describes
    /// ctx token i.</para>
    /// </summary>
    public static class SeatMeaningsBudget
    {
        /// <summary>The longest request URL (path and query) sent: under the 8 KB request line, with room for the method and version.</summary>
        public const int MaxUrlLength = 8000;
        /// <summary>Kept free for the parameters appended after <c>meanings</c> (clock, systems, names, event, extras).</summary>
        public const int TailReserve = 1000;

        private static readonly int[] Caps = { 120, 60, 30, 0 };
        private const string AlertMarker = "*";

        /// <summary>Room for the escaped <c>meanings</c> value when the URL is <paramref name="urlLengthSoFar"/> long before it.</summary>
        public static int Budget(int urlLengthSoFar) => Math.Max(0, MaxUrlLength - TailReserve - urlLengthSoFar - "&meanings=".Length);

        /// <summary>
        /// <paramref name="meaningsJson"/> as it is when its escaped form fits <paramref name="maxEscapedLength"/>;
        /// otherwise shortened until it does. <c>Shortened</c> counts the entries cut. Meanings null when nothing
        /// with text is left.
        /// </summary>
        public static (string? Meanings, int Shortened) Fit(string meaningsJson, int maxEscapedLength)
        {
            if (Uri.EscapeDataString(meaningsJson).Length <= maxEscapedLength) return (meaningsJson, 0);
            var entries = JsonSerializer.Deserialize<string?[]>(meaningsJson) ?? Array.Empty<string?>();
            var cut = new HashSet<int>();
            foreach (int cap in Caps)
                for (int i = 0; i < entries.Length; i++)
                {
                    string text = entries[i] ?? "";
                    string shorter = Shorten(text, cap);
                    if (shorter == text) continue;
                    entries[i] = shorter;
                    cut.Add(i);
                    string json = JsonSerializer.Serialize(entries);
                    if (Uri.EscapeDataString(json).Length <= maxEscapedLength)
                        return (entries.Any(e => !string.IsNullOrEmpty(e)) ? json : null, cut.Count);
                }
            // Even a row of blanks and markers does not fit: send none.
            return (null, cut.Count);
        }

        private static string Shorten(string text, int cap)
        {
            if (text.Length <= cap) return text;
            if (cap == 0) return text.TrimStart().StartsWith(AlertMarker, StringComparison.Ordinal) ? AlertMarker : "";
            return text[..(cap - 3)].TrimEnd() + "...";
        }
    }
}
