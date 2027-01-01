using System.Text.RegularExpressions;
using Abra.Pbn;

namespace Cadabra
{
    /// <summary>
    /// Artificial bids that were not alerted. In the Seat API an alert means that the call is artificial, so a bid without one is
    /// taken as natural by the opponents. That it was artificial is known from the robot's own explanation, or from the hand: a
    /// suit nobody in the partnership has shown, bid on two cards or fewer.
    ///
    /// <para>Not counted: a suit the partnership has bid before, completing a transfer, and a short suit the explanation tells about
    /// ("2+ clubs"). Doubles and redoubles are left out, because robots do not agree on which of them to alert. Of the passes only
    /// the strong pass is looked for.</para>
    /// </summary>
    public static class Alerts
    {
        private const int ShortSuit = 2, StrongPass = 14, ExamplesShown = 5;

        private sealed record Seen(string Team, string After, string Call, bool Alerted, string? Why, string Text, string Hand, MismatchExample Example);

        public static (IReadOnlyList<TeamAlerts> Teams, IReadOnlyList<UnalertedBid> Bids) Check(IEnumerable<(Match Match, string? Title)> matches)
        {
            var teams = new Dictionary<string, TeamAlerts>();
            var seen = new List<Seen>();
            foreach (var (match, title) in matches)
            {
                foreach (string team in new[] { match.Team1, match.Team2 }) teams.TryAdd(team, new TeamAlerts(team, 0, 0));
                foreach (var board in match.Boards)
                {
                    string[] hands = board.Deal[2..].Split(' ');
                    foreach (var table in new[] { board.Open, board.Closed })
                        for (int i = 0; i < table.Calls.Count; i++)
                        {
                            var c = table.Calls[i];
                            bool bid = char.IsDigit(c.Call[0]), opening = table.Calls.Take(i).All(x => x.Call == "Pass");
                            if (!bid && !(opening && c.Call == "Pass")) continue;
                            string team = match.TeamOf(table.Room, c.Player), hand = hands[(int)c.Player];
                            if (bid) teams[team] = teams[team] with { Bids = teams[team].Bids + 1, Alerted = teams[team].Alerted + (c.Alerted ? 1 : 0) };
                            string? why = c.Alerted ? null : Artificial(table.Calls, i, hand);
                            // The passes before the opening do not change what a bid means.
                            string after = string.Join('-', table.Calls.Take(i).SkipWhile(x => x.Call == "Pass").Select(x => x.Call));
                            seen.Add(new Seen(team, after, c.Call, c.Alerted, why, c.Explanation ?? "", hand, new MismatchExample(board.Number, table.Room, c.Player.ToString(),
                                string.Join('-', table.Calls.Take(i).Select(x => x.Call)), hand, why ?? "", title)));
                        }
                }
            }

            var bids = seen.GroupBy(s => (s.Team, s.After, s.Call)).Select(g =>
            {
                // The same hand counts once, as in Descriptions: the boards of a round robin come again in every match.
                var unalerted = g.Where(s => !s.Alerted).GroupBy(s => s.Hand).Select(h => h.FirstOrDefault(s => s.Why != null) ?? h.First()).ToList();
                var artificial = unalerted.Where(s => s.Why != null).ToList();
                bool said = artificial.Any(s => s.Why!.StartsWith(Said, StringComparison.Ordinal));
                // A natural bid is now and then made on a short suit. The hands prove something only when that is usual, or too often to be chance.
                bool told = said || artificial.Count * 2 >= unalerted.Count && g.Key.Call != "Pass" || Descriptions.IsPattern(artificial.Count, unalerted.Count);
                return artificial.Count == 0 || !told ? null : new UnalertedBid(g.Key.Team, g.Key.Call, g.Key.After, said ? "explanation" : "hand",
                    artificial[0].Text, artificial.Count, unalerted.Count, g.Count(s => s.Alerted), artificial.Take(ExamplesShown).Select(s => s.Example).ToList());
            }).OfType<UnalertedBid>().OrderByDescending(b => b.Times).ThenBy(b => b.Evidence, StringComparer.Ordinal).ThenBy(b => b.After.Length).ToList();
            return (teams.Values.ToList(), bids);
        }

        private const string Said = "The explanation";

        /// <summary>Why the call at <paramref name="index"/> is artificial; null when nothing says so.</summary>
        internal static string? Artificial(IReadOnlyList<TableCall> calls, int index, string hand)
        {
            string call = calls[index].Call, text = calls[index].Explanation ?? "";
            if (call == "Pass")
            {
                int points = hand.Sum(c => c switch { 'A' => 4, 'K' => 3, 'Q' => 2, 'J' => 1, _ => 0 });
                return points >= StrongPass ? $"{points} HCP" : null;
            }
            char suit = call[1];
            bool noTrump = suit == 'N';
            if (!noTrump && (Shown(calls, index, suit) || CompletesTransfer(calls, index))) return null;

            var limit = noTrump ? default : Descriptions.Read(text).FirstOrDefault(l => l.What[0] == suit && l.What.Length == 1);
            bool stated = limit.What != null;
            if (stated && limit.Max <= ShortSuit) return $"{Said} says {limit}";
            if (stated && limit.Min > 0) return null;   // natural, or a short suit that is told about
            if (SaysArtificial(text, noTrump)) return $"{Said} names a convention";
            if (noTrump) return null;
            int held = hand.Split('.')["SHDC".IndexOf(suit, StringComparison.Ordinal)].Length;
            return held <= ShortSuit ? $"{held} {(held == 1 ? "card" : "cards")} in the suit" : null;
        }

        /// <summary>The suit has been bid before by partner, or by the player: then it is no news, however short it is.</summary>
        private static bool Shown(IReadOnlyList<TableCall> calls, int index, char suit)
        {
            for (int i = index - 2; i >= 0; i -= 2)
                if (calls[i].Call.Length == 2 && calls[i].Call[1] == suit) return true;
            return false;
        }

        /// <summary>After a no-trump bid of one's own: hearts over partner's diamonds, spades over hearts; at the four level also hearts over clubs and spades over diamonds.</summary>
        private static bool CompletesTransfer(IReadOnlyList<TableCall> calls, int index)
        {
            if (index < 4 || !calls[index - 4].Call.EndsWith("NT", StringComparison.Ordinal) || !char.IsDigit(calls[index - 2].Call[0])) return false;
            string asked = calls[index - 2].Call, answer = calls[index].Call;
            return (asked[1], answer[1]) is ('D', 'H') or ('H', 'S') || asked[0] == '4' && (asked[1], answer[1]) is ('C', 'H') or ('D', 'S');
        }

        // ------------------------------------------------------------------ What an explanation says

        private const RegexOptions Plain = RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.IgnoreCase;
        /// <summary>The marks several robots write before " :: ".</summary>
        private static readonly Regex Marks = new(@"(?<=,)\s*(ART|TRF|ASK)\s*(?=,|$)", RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex NaturalMarks = new(@"(?<=,)\s*(NAT|S/O)\s*(?=,|$)", RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex Natural = new(@"^\s*natural\b|\bto play\b|\bsign[- ]?off\b", Plain);
        /// <summary>A convention's name where a statement begins, so "answer to Stayman" and "at most 2 keycards" are not taken for one; nor is "Stayman: 4-5 hearts", an answer.</summary>
        private static readonly Regex Convention = new(
            @"(?:^|[,;:.(·]\s*|--\s*)(?:artificial\b|relay\b|(?:puppet\s+)?stayman\b(?!\s*:)|(?:jacoby\s+|texas\s+|minor\s+suit\s+)?transfer\b(?!\s+(?:complet|accept|break))|splinter\b|michaels\b|(?:bergen|drury|ogust|gerber|blackwood|lebensohl)\b"
            + @"|(?:roman\s+)?key\s?card\s+(?:ask|blackwood)|asks?\s+(?:for|partner)\b|(?:strength\s+)?cue[- ]?(?:bid|raise)\b|[0-5]\s*(?:or|/)\s*[0-5]\s+(?:aces|key\s?cards)\b)", Plain);
        /// <summary>The conventions a no-trump bid can be: "Stayman: game" on 3NT is a contract.</summary>
        private static readonly Regex NoTrumpConvention = new(@"(?:^|[,;:.(·]\s*)(?:artificial\b|relay\b|blackwood\b|lebensohl\b(?!\s*:)|(?:roman\s+)?key\s?card\s+(?:ask|blackwood)|asks?\s+for\b)", Plain);

        internal static bool SaysArtificial(string text, bool noTrump)
        {
            int people = text.IndexOf("::", StringComparison.Ordinal);
            string marks = people < 0 ? text : text[..people].TrimEnd(), words = (people < 0 ? text : text[(people + 2)..]).Trim();
            if (NaturalMarks.IsMatch(marks) || Natural.IsMatch(words)) return false;
            return Marks.IsMatch(marks) || (noTrump ? NoTrumpConvention : Convention).IsMatch(words);
        }
    }
}
