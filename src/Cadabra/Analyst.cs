using System.Globalization;
using Abra.Pbn;

namespace Cadabra
{
    /// <summary>
    /// Calculate, analyse, diagnose: from a played match to a <see cref="Report"/>.
    ///
    /// <para>Everything is measured against double dummy, where all four hands are seen. That is fair between two robots
    /// that played the same boards, but it is no verdict on one decision: the right play at the table may cost a trick
    /// on the actual cards. So the report says what a card cost, never that it was wrong.</para>
    /// </summary>
    public static class Analyst
    {
        public const int ReportVersion = 1;
        private const int SwingsShown = 8;
        private static readonly PbnSuit[] Strains = { PbnSuit.NoTrump, PbnSuit.Spades, PbnSuit.Hearts, PbnSuit.Diamonds, PbnSuit.Clubs };

        /// <summary>One table against double dummy: what was possible and where tricks were given away.</summary>
        private sealed record Solved(Table Table, int BestTricks, IReadOnlyList<Loss> Losses, bool Traced);
        /// <summary>A card that gave away <see cref="Tricks"/>: by declarer's side, or by the defence (the lead apart).</summary>
        private sealed record Loss(int Index, PbnPlayer Player, string Card, string Role, int Before, int After) { public int Tricks => Math.Abs(After - Before); }
        private sealed record Study(Board Board, IReadOnlyDictionary<(PbnPlayer, PbnSuit), int>? Best, Solved? Open, Solved? Closed)
        {
            public IEnumerable<Solved> Tables => new[] { Open, Closed }.Where(t => t != null)!;
        }

        public static Report Analyse(Match match, IDoubleDummy solver, DateTime utc, CancellationToken ct = default)
        {
            var studies = match.Boards.Select(b =>
            {
                ct.ThrowIfCancellationRequested();
                var best = solver.Table(b.Deal);
                return new Study(b, best, best == null ? null : Solve(b, b.Open, best, solver), best == null ? null : Solve(b, b.Closed, best, solver));
            }).ToList();
            var solved = studies.Where(s => s.Best != null).ToList();

            var findings = solved.SelectMany(s => Findings(match, s)).ToList();
            var split = SplitOf(studies, solved);
            var confidence = ConfidenceOf(match.Boards.Select(b => b.Imps).ToList());
            var leads = LeadsOf(match, solved);
            var (described, mismatches) = Descriptions.Check(match);
            var (alerts, unalerted) = Alerts.Check(new[] { (match, (string?)null) });
            return new Report(ReportVersion, "Cadabra " + Abra.Shared.AbraInfo.Version, utc, match.Team1, match.Team2, match.Boards.Count,
                confidence, split, ContractsOf(match.Boards), new[] { FiguresOf(match, match.Team1, solved), FiguresOf(match, match.Team2, solved) },
                InsightsOf(match, split, confidence, findings, mismatches), BlundersOf(match, solved), leads,
                match.Boards.Where(b => b.Imps != 0).OrderByDescending(b => Math.Abs(b.Imps)).Take(SwingsShown)
                    .Select(b => new Swing(b.Number, b.Imps, ResultOf(b.Open), ResultOf(b.Closed), findings.Where(f => f.Board == b.Number).ToList())).ToList(),
                findings, described, mismatches, alerts, unalerted);
        }

        // ------------------------------------------------------------------ Calculate

        private static Solved Solve(Board board, Table table, IReadOnlyDictionary<(PbnPlayer, PbnSuit), int> best, IDoubleDummy solver)
        {
            if (table.PassedOut) return new Solved(table, 0, Array.Empty<Loss>(), true);
            int possible = best[(table.Declarer, table.Contract.Suit)];
            var trace = table.Cards.Count == 0 ? null : solver.Trace(board.Deal, table.Declarer, table.Contract.Suit, table.Cards.Select(c => c.Card).ToList());
            var losses = new List<Loss>();
            for (int i = 0; trace != null && i < table.Cards.Count; i++)
            {
                var (player, card) = table.Cards[i];
                bool declaring = player == table.Declarer || player == table.Declarer.GetPartner();
                int change = trace[i + 1] - trace[i];
                if (declaring ? change < 0 : change > 0)
                    losses.Add(new Loss(i, player, card, i == 0 ? "lead" : declaring ? "declarer" : "defence", trace[i], trace[i + 1]));
            }
            return new Solved(table, possible, losses, trace != null);
        }

        // ------------------------------------------------------------------ Analyse

        private static Split SplitOf(List<Study> all, List<Study> solved)
        {
            int bidding = solved.Sum(s => Scoring.DifferenceToImps(s.Board.Open.ScoreWith(s.Open!.BestTricks) - s.Board.Closed.ScoreWith(s.Closed!.BestTricks)));
            int played = solved.Sum(s => s.Board.Imps);
            return new Split(played, bidding, played - bidding, solved.Count, all.Count - solved.Count);
        }

        private static Contracts ContractsOf(IReadOnlyList<Board> boards)
        {
            static bool Same(Board b) => b.Open.Contract.Level == b.Closed.Contract.Level && b.Open.Contract.Suit == b.Closed.Contract.Suit
                && (b.Open.PassedOut || b.Open.Declarer.IsNorthSouth() == b.Closed.Declarer.IsNorthSouth());
            static Share Of(IEnumerable<Board> part) { var list = part.ToList(); return new Share(list.Count, list.Sum(b => b.Imps)); }
            return new Contracts(Of(boards.Where(Same)), Of(boards.Where(b => !Same(b))));
        }

        /// <summary>The mean IMPs a board with its 95% margin, and how many boards it takes to show a difference
        /// this size four times out of five.</summary>
        internal static Confidence? ConfidenceOf(IReadOnlyList<int> imps)
        {
            int n = imps.Count;
            if (n < 2) return null;
            double mean = imps.Average(), sd = Math.Sqrt(imps.Sum(x => (x - mean) * (x - mean)) / (n - 1));
            // Student's t for 95%, close enough for every n: 1.96 + 2.4/(n-1) + ... (t = 4.30 at 3 boards, 2.20 at 12).
            double df = n - 1, t = df == 1 ? 12.71 : 1.96 + 2.37 / df + 2.82 / (df * df) + 2.56 / (df * df * df) + 1.7 / (df * df * df * df);
            double margin = t * sd / Math.Sqrt(n);
            bool decided = Math.Abs(mean) > margin && sd > 0;
            int? needed = decided || Math.Abs(mean) < 0.05 ? null : (int)Math.Min(100000, Math.Ceiling(Math.Pow(2.8 * sd / mean, 2)));
            return new Confidence(Math.Round(mean, 2), Math.Round(margin, 2), decided, needed);
        }

        /// <summary>Whether the side holding <paramref name="player"/> can make a contract worth <paramref name="game"/> (else a small slam).</summary>
        private static bool Available(IReadOnlyDictionary<(PbnPlayer, PbnSuit), int> best, PbnPlayer player, bool game)
            => Strains.Any(s => Math.Max(best[(player, s)], best[(player.GetPartner(), s)]) >= (game ? GameLevel(s) + 6 : 12));

        private static int GameLevel(PbnSuit strain) => strain switch { PbnSuit.NoTrump => 3, PbnSuit.Spades or PbnSuit.Hearts => 4, _ => 5 };
        private static bool IsGame(PbnContract c) => c.Level >= GameLevel(c.Suit);

        private static TeamFigures FiguresOf(Match match, string team, List<Study> solved)
        {
            var declared = solved.SelectMany(s => s.Tables).Where(t => !t.Table.PassedOut && match.TeamOf(t.Table.Room, t.Table.Declarer) == team).ToList();
            var defended = solved.SelectMany(s => s.Tables).Where(t => !t.Table.PassedOut && match.TeamOf(t.Table.Room, t.Table.Declarer) != team).ToList();
            // Both sides of the team's seats: the pair it holds at each table.
            var held = solved.SelectMany(s => s.Tables.Select(t => (Study: s, t.Table, Seat: match.TeamOf(t.Table.Room, PbnPlayer.N) == team ? PbnPlayer.N : PbnPlayer.E))).ToList();
            bool Ours((Study Study, Table Table, PbnPlayer Seat) h) => !h.Table.PassedOut && match.TeamOf(h.Table.Room, h.Table.Declarer) == team;
            var games = held.Where(h => Available(h.Study.Best!, h.Seat, game: true)).ToList();
            var slams = held.Where(h => Available(h.Study.Best!, h.Seat, game: false)).ToList();
            var contracts = declared.Select(d => d.Table).ToList();
            return new TeamFigures(team, declared.Count, contracts.Count(t => t.Made), declared.Count(d => d.BestTricks >= d.Table.Contract.Level + 6),
                contracts.Count(t => !IsGame(t.Contract)),
                contracts.Count(t => IsGame(t.Contract)), contracts.Count(t => IsGame(t.Contract) && t.Made),
                contracts.Count(t => t.Contract.Level >= 6), contracts.Count(t => t.Contract.Level >= 6 && t.Made),
                games.Count, games.Count(h => Ours(h) && IsGame(h.Table.Contract)),
                slams.Count, slams.Count(h => Ours(h) && h.Table.Contract.Level >= 6),
                contracts.Count(t => t.Contract.IsDoubled || t.Contract.IsRedoubled), contracts.Count(t => (t.Contract.IsDoubled || t.Contract.IsRedoubled) && !t.Made),
                declared.Sum(d => d.Table.Tricks - d.BestTricks), defended.Sum(d => d.BestTricks - d.Table.Tricks));
        }

        private static string StrainOf(Table t) => t.Contract.Suit == PbnSuit.NoTrump ? "NT" : "suit";

        private static List<Blunders> BlundersOf(Match match, List<Study> solved)
        {
            var tables = solved.SelectMany(s => s.Tables).Where(t => !t.Table.PassedOut && t.Traced).ToList();
            return (from team in new[] { match.Team1, match.Team2 }.Distinct()
                    from role in new[] { "declarer", "defence" }
                    from strain in new[] { "NT", "suit" }
                    let own = tables.Where(t => StrainOf(t.Table) == strain && (match.TeamOf(t.Table.Room, t.Table.Declarer) == team) == (role == "declarer")).ToList()
                    where own.Count > 0
                    select new Blunders(team, role, strain, own.Sum(t => t.Losses.Where(l => l.Role == role).Sum(l => l.Tricks)), own.Count)).ToList();
        }

        private static List<Leads> LeadsOf(Match match, List<Study> solved)
        {
            var tables = solved.SelectMany(s => s.Tables).Where(t => !t.Table.PassedOut && t.Traced).ToList();
            return (from team in new[] { match.Team1, match.Team2 }.Distinct()
                    from strain in new[] { "NT", "suit", "all" }
                    let own = tables.Where(t => (strain == "all" || StrainOf(t.Table) == strain) && match.TeamOf(t.Table.Room, t.Table.Declarer) != team).ToList()
                    where own.Count > 0
                    let bad = own.SelectMany(t => t.Losses).Where(l => l.Role == "lead").ToList()
                    select new Leads(team, strain, own.Count, Math.Round(100.0 * (own.Count - bad.Count) / own.Count, 1), null, bad.Count, bad.Sum(l => l.Tricks))).ToList();
        }

        private static TableResult ResultOf(Table t) => new(t.ContractText, t.PassedOut ? "" : t.Declarer.ToString(), t.ResultText);

        // ------------------------------------------------------------------ Diagnose

        private static IEnumerable<Finding> Findings(Match match, Study study)
        {
            if (BiddingFinding(match, study) is { } bidding) yield return bidding;
            foreach (var solved in study.Tables)
            {
                var t = solved.Table;
                foreach (var loss in solved.Losses)
                {
                    int imps = Math.Abs(Scoring.DifferenceToImps(t.ScoreWith(loss.Before) - t.ScoreWith(loss.After)));
                    int need = t.Contract.Level + 6;
                    string contract = loss.Before >= need && loss.After < need ? ", and the contract" : loss.Before < need && loss.After >= need ? ", and lets the contract through" : "";
                    string where = loss.Role == "lead" ? "The lead of " : "";
                    string when = loss.Role == "lead" ? "" : $" in trick {loss.Index / 4 + 1}";
                    yield return new Finding(study.Board.Number, t.Room, match.TeamOf(t.Room, loss.Player), loss.Role, Severity(imps),
                        $"{where}{CardText(loss.Card)} by {loss.Player}{when} costs {Count(loss.Tricks, "trick")}{contract} ({t.ContractText} by {t.Declarer})", loss.Tricks, imps);
                }
            }
        }

        /// <summary>
        /// The two contracts, each worth what it makes double dummy: told when they differ by 3 IMPs or more, once for
        /// the board, for the team that came off worse. What neither table found is no difference between the robots.
        /// </summary>
        private static Finding? BiddingFinding(Match match, Study study)
        {
            static string Say(Table t) => t.PassedOut ? "passed out" : $"{t.ContractText} by {t.Declarer}";
            int imps = Scoring.DifferenceToImps(study.Board.Open.ScoreWith(study.Open!.BestTricks) - study.Board.Closed.ScoreWith(study.Closed!.BestTricks));
            if (Math.Abs(imps) < 3) return null;
            return new Finding(study.Board.Number, "Both", imps < 0 ? match.Team1 : match.Team2, "bidding", Severity(Math.Abs(imps)),
                $"The bidding ({Say(study.Board.Open)} in the Open room, {Say(study.Board.Closed)} in the Closed) costs {Count(Math.Abs(imps), "IMP")} with best play at both tables", 0, Math.Abs(imps));
        }

        private static string Severity(int imps) => imps >= 10 ? "big" : imps >= 5 ? "medium" : "small";
        private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";
        private static string CardText(string card) => (card[0] switch { 'S' => "♠", 'H' => "♥", 'D' => "♦", _ => "♣" }) + (card[1] == 'T' ? "10" : card[1].ToString());

        private static List<Insight> InsightsOf(Match match, Split split, Confidence? sure, List<Finding> findings, IReadOnlyList<Mismatch> mismatches)
        {
            var list = new List<Insight>();
            static string N(double x) => x.ToString("0.0", CultureInfo.InvariantCulture);
            if (sure != null)
            {
                string ahead = sure.ImpsPerBoard > 0 ? match.Team1 : match.Team2;
                string detail = $"{N(Math.Abs(sure.ImpsPerBoard))} IMPs a board, give or take {N(sure.Margin95)}.";
                if (sure.Decided) list.Add(new Insight($"{ahead} is the better team on these boards, and by more than luck explains.", detail));
                else if (Math.Abs(sure.ImpsPerBoard) < 0.05) list.Add(new Insight("The match says nothing about who is better.", detail));
                else list.Add(new Insight($"{Count(match.Boards.Count, "board")} {(match.Boards.Count == 1 ? "is" : "are")} too few to say who is better.",
                    detail + (sure.BoardsNeeded is { } n ? $" If the difference is real, it takes about {Round(n)} boards to show it." : "")));
            }
            if (split.Bidding != 0 || split.Cardplay != 0)
                list.Add(new Insight(Math.Abs(split.Bidding).CompareTo(Math.Abs(split.Cardplay)) switch
                    { > 0 => "The bidding decided more than the card play.", < 0 => "The card play decided more than the bidding.", _ => "The bidding and the card play decided equally much." },
                    $"Bidding {Math.Abs(split.Bidding)} IMPs to {(split.Bidding >= 0 ? match.Team1 : match.Team2)}, card play {Math.Abs(split.Cardplay)} to {(split.Cardplay >= 0 ? match.Team1 : match.Team2)}."));
            foreach (string team in new[] { match.Team1, match.Team2 }.Distinct())
                if (findings.Where(f => f.Team == team && f.Imps >= 5).MaxBy(f => f.Imps) is { } worst)
                    list.Add(new Insight($"{team}'s most expensive moment: board {worst.Board}{(worst.Room == "Both" ? "" : $", {worst.Room} room")}.", worst.Kind == "bidding" ? worst.Message + "." : $"{worst.Message}: {Count(worst.Imps, "IMP")}."));
            foreach (var m in mismatches.Where(m => m.Pattern).GroupBy(m => m.Team).Select(g => g.First()))
                list.Add(new Insight($"{m.Team}'s {m.Call} ({m.Situation}) is often not what its explanation says.",
                    $"The hand was far from \"{m.Limits}\" {m.Far} of {m.Uses} times."));
            return list;
        }

        private static int Round(int n) => n < 100 ? (n + 9) / 10 * 10 : n < 1000 ? (n + 49) / 50 * 50 : (n + 499) / 500 * 500;
    }
}
