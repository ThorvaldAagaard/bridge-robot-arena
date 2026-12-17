using Abra.Pbn;

namespace Cadabra.Tests
{
    public class AnalystTests
    {
        private const string Deal = "N:AT876.J93.QJ3.K2 2.Q642.T954.AT76 KQJ9.875.76.J985 543.AKT.AK82.Q43";

        private static string Record(string room, string contract, string declarer, int tricks, string play = "", string board = "1") => $"""
            [Event "Test"]
            [Board "{board}"]
            [Room "{room}"]
            [HomeTeam "Alpha"]
            [VisitTeam "Beta"]
            [Dealer "N"]
            [Vulnerable "None"]
            [Deal "{Deal}"]
            [Declarer "{declarer}"]
            [Contract "{contract}"]
            [Result "{(contract == "Pass" ? "" : tricks)}"]
            [Play "N"]
            {play}
            *

            """;

        /// <summary>Every strain makes 9 for East/West and 4 for North/South; a trace is what the test says.</summary>
        private sealed class Solver(params int[] trace) : IDoubleDummy
        {
            public IReadOnlyDictionary<(PbnPlayer Declarer, PbnSuit Strain), int>? Table(string deal)
                => (from p in Enumerable.Range(0, 4) from s in Enumerable.Range(0, 5) select (p, s)).ToDictionary(x => ((PbnPlayer)x.p, (PbnSuit)x.s), x => x.p % 2 == 1 ? 9 : 4);
            public IReadOnlyList<int>? Trace(string deal, PbnPlayer declarer, PbnSuit strain, IReadOnlyList<string> cards)
                => trace.Length == 0 ? null : Enumerable.Range(0, cards.Count + 1).Select(i => trace[Math.Min(i, trace.Length - 1)]).ToList();
        }

        private static Report Analyse(string pbn, params int[] trace) => Analyst.Analyse(Match.Read(pbn), new Solver(trace), DateTime.UnixEpoch);

        [Fact]
        public void The_result_is_split_into_contracts_and_play()
        {
            // Beta stops in 1NT making what it is worth (+150); Alpha bids the cold 3NT in the other room and goes one down.
            var r = Analyse(Record("Open", "1N", "W", 9) + Record("Closed", "3N", "W", 8));
            Assert.Equal(("Alpha", "Beta", 1), (r.Team1, r.Team2, r.Boards));
            Assert.Equal(-5, r.Split.AsPlayed);     // -150 against +50: 200 = 5 IMPs
            Assert.Equal(6, r.Split.Bidding);       // -150 against -400: 250 = 6 IMPs
            Assert.Equal(-11, r.Split.Cardplay);
            Assert.Equal(-1, r.Teams[0].DeclarerVsDd);
            var bidding = Assert.Single(r.Findings);
            Assert.Equal(("bidding", "Beta", 6), (bidding.Kind, bidding.Team, bidding.Imps));
        }

        [Fact]
        public void A_trick_is_charged_to_the_card_that_gave_it_away()
        {
            // The lead gives a trick (9 -> 10), dummy's or declarer's second card gives it back.
            var r = Analyse(Record("Open", "1N", "W", 9, "C2 C6 C5 C3\nS6 S2 S9 S3") + Record("Closed", "1N", "W", 9), 9, 10, 9);
            Assert.Equal(new[] { ("lead", "Alpha", 1), ("declarer", "Beta", 1) }, r.Findings.Select(f => (f.Kind, f.Team, f.Tricks)));
            Assert.StartsWith("The lead of ♣2 by N costs 1 trick", r.Findings[0].Message);
            Assert.Equal((1, 1, 0.0), r.Leads.Where(l => l.Team == "Alpha" && l.Strain == "all").Select(l => (l.Count, l.Bad, l.Ddolar)).Single());
        }

        [Fact]
        public void Cards_are_put_in_the_order_they_were_played()
        {
            // Trick 2 is led by the winner of trick 1 (East, the club ace), though the file writes North's card first.
            var cards = Match.Read(Record("Open", "1N", "W", 9, "C2 CA C5 C3\nCK C6 C8 C4") + Record("Closed", "1N", "W", 9)).Boards[0].Open.Cards;
            Assert.Equal("C2 CA C5 C3 C6 C8 C4 CK", string.Join(' ', cards.Select(c => c.Card)));
        }

        [Fact]
        public void A_board_played_at_one_table_only_is_left_out()
            => Assert.Empty(Match.Read(Record("Open", "1N", "W", 9) + Record("Closed", "1N", "W", 9, board: "2")).Boards);

        [Fact]
        public void Passed_out_boards_count_as_boards_and_nothing_else()
        {
            var r = Analyse(Record("Open", "Pass", "", 0) + Record("Closed", "Pass", "", 0));
            Assert.Equal((1, 0, 0), (r.Boards, r.Split.AsPlayed, r.Teams[0].Declared));
            Assert.Empty(r.Findings);
        }

        [Fact]
        public void A_short_match_does_not_decide_who_is_better()
        {
            var sure = Analyst.ConfidenceOf(new[] { 1, -7, -2, 0, -2, -10, 3, -3, 0, 0, 0, 0 })!;
            Assert.Equal((-1.67, false), (sure.ImpsPerBoard, sure.Decided));
            Assert.InRange(sure.Margin95, 2.25, 2.35);   // t = 2.20 at 12 boards
            Assert.InRange(sure.BoardsNeeded!.Value, 30, 45);
            Assert.True(Analyst.ConfidenceOf(Enumerable.Range(0, 400).Select(i => i % 2 == 0 ? 6 : -3).ToList())!.Decided);
        }
    }
}
