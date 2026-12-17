using System.Text.RegularExpressions;

namespace SeatApi
{
    /// <summary>
    /// Authoring provenance that leaked into rule `means` text: the board and the sample hand a
    /// rule was generated from, the generator tag, and the MakesSense verdict that prompted it --
    /// "Board: 529881, Hand: KQ98.AQ5.985.Q98 [MS=4-undisclosed-fit-game(...)]". ~48,000 of the
    /// shipped rules carry one.
    ///
    /// It is a debug handle, not a description: the hand it names comes from an unrelated deal, so an opponent
    /// reads it as a claim about the bidder's cards. It must never be SENT -- not to a Table Manager opponent,
    /// not to a seat robot.
    /// </summary>
    public static class ExplanationProvenance
    {
        /// <summary>A hand in PBN order, voids included: "KQ98.AQ5.985.Q98", "..A87632.QJT9853".</summary>
        private const string Hand = @"[AKQJT0-9]*(?:\.[AKQJT0-9]*){3}";

        /// <summary>
        /// Board: 46 (Open) / T1234 / 20260509_MP_003_X, or Hand: .... Anything glued to the front
        /// of "board:" is noise from a malformed stamp ("[Board: 268212, ...", "BBoard: T348213").
        /// </summary>
        private static readonly Regex Stamp = new(
            @"(?:^|\s)(?:[\[\w]*board\s*:\s*[^\s,;\[]+(?:\s*\((?:open|closed)\))?|hand\s*:\s*" + Hand + @")\s*,?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>The verdict/marker brackets, taken off first (see the JS original).</summary>
        private static readonly Regex Verdict = new(
            @"\s*\[(?:MS=[^\]]*|authored|user-edited)\]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>A stamp bracketed onto real prose: "... slam (Board: 82399, Hand: ...)".</summary>
        private static readonly Regex Paren = new(
            @"\s*\([^)]*board\s*:[^)]*\)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>Generator tag left on its own once the board/hand is gone: "(GameEval)".</summary>
        private static readonly Regex Tag = new(
            @"^\s*\([A-Za-z][A-Za-z0-9]*\)\s*$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
        private static readonly Regex DanglingSeparators = new(@"^[\s,;]+|[\s,;|\-–—]+$", RegexOptions.Compiled);

        /// <summary>
        /// Strips authoring provenance from one piece of text, keeping any real description it also
        /// carried ("Suit Preference in !C - Board: 20" -> "Suit Preference in !C"). Text with no
        /// stamp in it is returned untouched. Empty when the text was pure provenance.
        /// </summary>
        public static string Strip(string? text)
        {
            string raw = (text ?? string.Empty).Trim();
            string stripped = Stamp.Replace(Paren.Replace(Verdict.Replace(raw, " "), " "), " ");
            if (stripped == raw) return raw;
            string rest = Tag.IsMatch(stripped) ? string.Empty : stripped;
            return DanglingSeparators.Replace(Whitespace.Replace(rest, " "), string.Empty).Trim();
        }

        /// <summary>
        /// A composed bid explanation made safe to send to another engine. The explanation is built
        /// from LAYERS (joined by a separator) -- and an opponent's relayed
        /// text is joined to ours the same way -- so each layer is stripped on its own and a layer
        /// left empty is dropped with its separator, rather than leaving "Artificial -  :: hcp ...".
        /// </summary>
        public static string StripForSending(string? explanation)
        {
            if (string.IsNullOrWhiteSpace(explanation)) return string.Empty;
            foreach (var sep in new[] { " :: ", " | " })
            {
                if (!explanation.Contains(sep)) continue;
                return string.Join(sep, explanation.Split(sep)
                    .Select(StripForSending)
                    .Where(layer => layer.Length > 0));
            }
            return Strip(explanation);
        }
    }
}
