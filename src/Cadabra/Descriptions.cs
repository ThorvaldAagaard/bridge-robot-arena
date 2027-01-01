using System.Globalization;
using System.Text.RegularExpressions;
using Abra.Pbn;

namespace Cadabra
{
    /// <summary>
    /// Were the calls as described? Each explanation is compared with the hand that made the call: the high-card points and
    /// the suit lengths it states. One call off its description may be judgement, so a small difference is allowed and a
    /// pattern is told only when it happens too often to be chance.
    ///
    /// <para>Only what can be read with certainty is checked. Total points are not: every robot counts them in its own way.
    /// Alternatives ("5+ spades or 5+ hearts") and hedged text ("typically", "may have") are left out.</para>
    /// </summary>
    public static class Descriptions
    {
        /// <summary>Up to this many points or cards outside is "near": an upgrade or a judgement.</summary>
        private const int PointsAllowed = 2, CardsAllowed = 1;
        /// <summary>A robot may be far off this often before it is a pattern, and a pattern must be this unlikely to be chance.</summary>
        private const double UsualRate = 0.05, Chance = 0.01;
        private const int ExamplesShown = 5;
        private const string Points = "HCP";

        internal readonly record struct Limit(string What, int Min, int Max)
        {
            public bool Says => Min > 0 || Max < (What == Points ? 37 : 13);
            /// <summary>Below the range: negative; above it: positive; inside: 0.</summary>
            public int Off(int value) => value < Min ? value - Min : value > Max ? value - Max : 0;
            public bool IsFar(int value) => Math.Abs(Off(value)) > (What == Points ? PointsAllowed : CardsAllowed);
            public override string ToString() => $"{What} {(Max == int.MaxValue ? $"{Min}+" : Min == Max ? $"{Min}" : $"{Min}-{Max}")}";
        }

        private sealed record Checked(string Team, string Situation, string Call, string Text, string Limits, string? Match, string Board, string Room, PbnPlayer Player,
            string Auction, string Hand, string Off);

        public static (IReadOnlyList<DescribedCalls> Teams, IReadOnlyList<Mismatch> Mismatches) Check(Match match) => Check(new[] { (match, (string?)null) });

        /// <summary>The same over several matches, a team being known by its name. The title goes with the examples.</summary>
        public static (IReadOnlyList<DescribedCalls> Teams, IReadOnlyList<Mismatch> Mismatches) Check(IEnumerable<(Match Match, string? Title)> matches)
        {
            var figures = new Dictionary<string, DescribedCalls>();
            var calls = new List<Checked>();
            foreach (var (match, title) in matches) Collect(match, title, figures, calls);
            return (figures.Values.ToList(), MismatchesOf(calls));
        }

        private static void Collect(Match match, string? title, Dictionary<string, DescribedCalls> figures, List<Checked> calls)
        {
            foreach (string team in new[] { match.Team1, match.Team2 }) figures.TryAdd(team, new DescribedCalls(team, 0, 0, 0, 0, 0, 0));
            foreach (var board in match.Boards)
            {
                string[] hands = board.Deal[2..].Split(' ');   // "N:" and the hands from North
                foreach (var table in new[] { board.Open, board.Closed })
                {
                    var told = new HashSet<(PbnPlayer, string, bool)>();
                    for (int i = 0; i < table.Calls.Count; i++)
                    {
                        var (player, call, text, _) = table.Calls[i];
                        string team = match.TeamOf(table.Room, player);
                        var f = figures[team] with { Calls = figures[team].Calls + 1 };
                        figures[team] = f = f with { Explained = f.Explained + (text == null ? 0 : 1) };
                        var limits = Read(text);
                        if (limits.Count == 0) continue;

                        string hand = hands[(int)player];
                        var outside = limits.Select(l => (Limit: l, Value: Value(hand, l.What))).Where(x => x.Limit.Off(x.Value) != 0).ToList();
                        var far = outside.Where(x => x.Limit.IsFar(x.Value)).ToList();
                        // Many robots repeat in every later explanation what the first one said: one wrong description counts once.
                        bool isNew = false;
                        foreach (var x in far) isNew |= told.Add((player, x.Limit.What, x.Limit.Off(x.Value) > 0));
                        if (far.Count > 0 && !isNew) continue;

                        figures[team] = f with
                        {
                            Checked = f.Checked + 1, Within = f.Within + (outside.Count == 0 ? 1 : 0),
                            Near = f.Near + (outside.Count > 0 && far.Count == 0 ? 1 : 0), Far = f.Far + (far.Count > 0 ? 1 : 0),
                        };
                        calls.Add(new Checked(team, Situation(table.Calls, i), call, text!, string.Join(", ", limits), title, board.Number, table.Room, player,
                            string.Join('-', table.Calls.Take(i).Select(c => c.Call)), hand,
                            string.Join(", ", far.Select(x => $"{x.Limit} described, {x.Value} held"))));
                    }
                }
            }

        }

        /// <summary>
        /// The same call in the same situation with the same limits is one agreement, whatever else its text says. The same
        /// hand counts once: a player repeats a call in one auction, and a round robin may play the same boards in every match,
        /// where a robot makes one decision many times.
        /// </summary>
        private static List<Mismatch> MismatchesOf(List<Checked> calls)
            => calls.GroupBy(c => (c.Team, c.Situation, c.Call, c.Limits)).Select(g =>
            {
                var hands = g.GroupBy(c => c.Hand).Select(h => h.FirstOrDefault(c => c.Off != "") ?? h.First()).ToList();
                var far = hands.Where(c => c.Off != "").ToList();
                return new Mismatch(g.Key.Team, g.Key.Situation, g.Key.Call, far.FirstOrDefault()?.Text ?? "", g.Key.Limits, far.Count, hands.Count, IsPattern(far.Count, hands.Count),
                    far.Take(ExamplesShown).Select(c => new MismatchExample(c.Board, c.Room, c.Player.ToString(), c.Auction, c.Hand, c.Off, c.Match)).ToList());
            }).Where(m => m.Far > 0).OrderByDescending(m => m.Pattern).ThenByDescending(m => m.Far).ThenBy(m => m.Uses).ToList();

        /// <summary>Whether <paramref name="far"/> or more of <paramref name="uses"/> is too many for a robot that is far off one time in twenty.</summary>
        internal static bool IsPattern(int far, int uses)
        {
            if (far < 2) return false;
            double fewer = 0, term = Math.Pow(1 - UsualRate, uses);
            for (int k = 0; k < far; k++)
            {
                fewer += term;
                term *= (double)(uses - k) / (k + 1) * UsualRate / (1 - UsualRate);
            }
            return 1 - fewer < Chance;
        }

        /// <summary>A 1NT opening and a 1NT overcall are two agreements, also when they promise the same.</summary>
        private static string Situation(IReadOnlyList<TableCall> calls, int index)
        {
            bool ours = false, theirs = false;
            for (int i = 0; i < index; i++)
                if (calls[i].Call != "Pass") { if ((index - i) % 2 == 0) ours = true; else theirs = true; }
            return (ours, theirs) switch { (false, false) => "opening", (false, true) => "overcall", (true, false) => "uncontested", _ => "contested" };
        }

        private static int Value(string hand, string what)
        {
            if (what == Points) return hand.Sum(c => c switch { 'A' => 4, 'K' => 3, 'Q' => 2, 'J' => 1, _ => 0 });
            return hand.Split('.')["SHDC".IndexOf(what[0], StringComparison.Ordinal)].Length;
        }

        // ------------------------------------------------------------------ Reading an explanation

        private const RegexOptions Plain = RegexOptions.CultureInvariant | RegexOptions.Compiled;
        /// <summary>"S=2-5,H=0+,HCP=(14)15-17": what several robots write, before " :: " and the text for people. "Stop_C=1" is no length.</summary>
        private static readonly Regex Keyed = new(@"(?<!\w)(HCP|[SHDC])=(?:\((\d+)\))?(\d+)(?:-(\d+)|(\+))?", Plain);
        private const string Number = @"(?<![\d+\-])(\d+)(?:\s*(?:-|–|to)\s*(\d+)|\s*(\+))?\s*";
        private static readonly Regex PointsText = new(Number + @"HCP\b", Plain | RegexOptions.IgnoreCase);
        private static readonly Regex LengthText = new(Number + @"(?:cards?\s+in\s+)?(?:(spade|heart|diamond|club)s?\b|!([SHDC])(?![a-z])|([♠♥♦♣]))", Plain | RegexOptions.IgnoreCase);
        private static readonly Regex UpTo = new(@"\bup\s+to\s+(?=\d)", Plain | RegexOptions.IgnoreCase);
        /// <summary>
        /// RoboBridge: "* Stayman: At least 8 points. At most 4H. 2-5S." Its points are high-card points: 1643 of 1709 ranges fitted
        /// the hand exactly (60 match files, 2027-01-01), and it writes "total points" for the others.
        /// </summary>
        private static readonly Regex Sentence = new(@"^[\s*]*(?:(?<about>[^:]+):\s*)?(?:(?<bound>At least|At most|Exactly)\s+)?(?<min>\d+)(?:-(?<max>\d+))?\s*(?<what>points|[SHDC])\s*$", Plain);
        /// <summary>Text that does not promise what it names, or promises one of several things.</summary>
        private static readonly Regex Uncertain = new(@"\b(or|either|typical(ly)?|usually|often|may|might|can|could|possibl[ey]|probably|partner|opener|combined|denies|no|not|without|unless|if|asks?|asking|less|fewer|under|over|most|max(imum)?|min(imum)?|least)\b|[<>/]", Plain | RegexOptions.IgnoreCase);

        /// <summary>The limits an explanation states, those that say nothing ("0+") left out. Empty when it states none that is certain.</summary>
        internal static IReadOnlyList<Limit> Read(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Array.Empty<Limit>();
            int people = text.IndexOf("::", StringComparison.Ordinal);
            var found = Keyed.Matches(people < 0 ? text : text[..people])
                .Select(m => ToLimit(m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2] : m.Groups[3], m.Groups[4], m.Groups[5])).ToList();
            if (found.Count == 0)
            {
                var sentences = text.Split('.').Select(s => Sentence.Match(s)).Where(m => m.Success && !Uncertain.IsMatch(m.Groups["about"].Value)).ToList();
                // "15-17 points" alone may be total points; a text in this style says "total points" when it means them.
                if (sentences.Any(m => m.Groups["bound"].Success || m.Groups["what"].Value != "points")) found.AddRange(sentences.Select(SentenceLimit));
                // A full stop or a bracket ends what a doubtful word is about; a comma does not ("5+ spades, or 5+ hearts").
                foreach (string part in Regex.Split(text, @"[.;()]"))
                {
                    if (Uncertain.IsMatch(part)) continue;
                    string stated = UpTo.Replace(part, "0-");
                    found.AddRange(PointsText.Matches(stated).Select(m => ToLimit(Points, m.Groups[1], m.Groups[2], m.Groups[3])));
                    found.AddRange(LengthText.Matches(stated).Select(m => ToLimit(SuitOf(m), m.Groups[1], m.Groups[2], m.Groups[3])));
                }
            }
            // Two different ranges for one thing: which of them is meant cannot be known.
            return found.Distinct().GroupBy(l => l.What).Where(g => g.Count() == 1).Select(g => g.First()).Where(l => l.Says && l.Min <= l.Max).ToList();
        }

        private static Limit SentenceLimit(System.Text.RegularExpressions.Match m)
        {
            string what = m.Groups["what"].Value == "points" ? Points : m.Groups["what"].Value;
            return m.Groups["bound"].Value switch
            {
                "At least" => ToLimit(what, m.Groups["min"], m.Groups["max"], m.Groups["bound"]),
                "At most" => ToLimit(what, m.Groups["min"], m.Groups["max"], m.Groups["max"]) with { Min = 0 },
                _ => ToLimit(what, m.Groups["min"], m.Groups["max"], m.Groups["max"]),
            };
        }

        private static string SuitOf(System.Text.RegularExpressions.Match m)
        {
            string name = m.Groups[4].Success ? m.Groups[4].Value : m.Groups[5].Success ? m.Groups[5].Value : m.Groups[6].Value;
            return name[0] switch { '♠' => "S", '♥' => "H", '♦' => "D", '♣' => "C", var c => char.ToUpperInvariant(c).ToString() };
        }

        private static Limit ToLimit(string what, Group min, Group max, Group plus)
        {
            static int N(Group g) => int.TryParse(g.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : int.MaxValue;
            return new Limit(what, N(min), max.Success ? N(max) : plus.Success ? int.MaxValue : N(min));
        }
    }
}
