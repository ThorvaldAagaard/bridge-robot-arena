namespace Cadabra.Tests
{
    public class TournamentTests
    {
        private const string Hand1 = "AT876.J93.QJ3.K2 2.Q642.T954.AT76 KQJ9.875.76.J985 543.AKT.AK82.Q43", Hand2 = "AT876.J93.QJ3.K2 3.Q642.T954.AT76 KQJ9.875.76.J985 542.AKT.AK82.Q43";

        /// <summary>East in the Open room overcalls 1NT on 6 points: the away team's. West declares; +90 in both rooms.</summary>
        private static string Pbn(string hands) => string.Concat(new[] { "Open", "Closed" }.Select(room => $"""
            [Event "Test"]
            [Board "1"]
            [Room "{room}"]
            [HomeTeam "BBA"]
            [VisitTeam "BBA"]
            [Dealer "N"]
            [Vulnerable "None"]
            [Deal "N:{hands}"]
            [Declarer "E"]
            [Contract "1N"]
            [Result "{(room == "Open" ? 7 : 9)}"]
            [Auction "N"]
            1S 1NT {(room == "Open" ? "=1= " : "")}Pass Pass
            Pass
            {(room == "Open" ? "[Note \"1:15-18 HCP\"]" : "")}


            """));

        private static TournamentReport Analyse(params TournamentMatch[] matches) => TournamentAnalyst.Analyse(new TournamentRequest("Cup", matches), DateTime.UnixEpoch);

        [Fact]
        public void A_call_off_once_in_each_match_is_a_pattern_over_the_tournament()
        {
            var r = Analyse(new("Round 1", "Alpha", "Beta", Pbn(Hand1)), new("Round 2", "Gamma", "Beta", Pbn(Hand2)));
            var beta = r.Robots.Single(x => x.Name == "Beta");
            var call = Assert.Single(beta.Mismatches);
            Assert.Equal((2, 2, true), (call.Far, call.Uses, call.Pattern));
            Assert.Equal(new[] { "Round 1", "Round 2" }, call.Examples.Select(e => e.Match));
            Assert.All(r.Robots.Where(x => x.Name != "Beta"), x => Assert.Empty(x.Mismatches));
        }

        [Fact]
        public void The_same_hand_in_every_match_is_one_decision()
        {
            var r = Analyse(new("Round 1", "Alpha", "Beta", Pbn(Hand1)), new("Round 2", "Gamma", "Beta", Pbn(Hand1)));
            var call = Assert.Single(r.Robots.Single(x => x.Name == "Beta").Mismatches);
            Assert.Equal((1, 1, false), (call.Far, call.Uses, call.Pattern));
        }

        [Fact]
        public void Each_robot_has_its_own_signs_and_a_match_without_a_report_only_its_result()
        {
            // North/South lose 90 in the Open room and 150 in the Closed: 2 IMPs to home.
            TeamFigures Team(string name, int declared) => new(name, declared, 1, 1, 1, 0, 0, 0, 0, 4, 2, 0, 0, 0, 0, 3, -1);
            var own = new Report(1, "", DateTime.UnixEpoch, "x", "y", 1, null, new Split(2, 5, -3, 1, 0), new Contracts(new Share(1, 2), new Share(0, 0)),
                new[] { Team("x", 7), Team("y", 8) }, [], [], new[] { new Leads("y", "all", 8, 75, null, 2, 2) }, [], [], [], []);
            var r = Analyse(new("Round 1", "Alpha", "Beta", Pbn(Hand1), own), new("Round 2", "Beta", "Gamma", Pbn(Hand2)));
            var beta = r.Robots.Single(x => x.Name == "Beta");
            Assert.Equal((2, 0, 1), (beta.Boards, beta.Imps, beta.Analysed));   // -2 away, +2 at home
            Assert.Equal((-5, 3, 8, 8, 2), (beta.Figures!.Bidding, beta.Figures.Cardplay, beta.Figures.Declared, beta.Figures.OpeningLeads, beta.Figures.LeadsThatCost));
            Assert.Equal(new int?[] { -5, null }, beta.Matches.Select(m => m.Bidding));
            Assert.Null(r.Robots.Single(x => x.Name == "Gamma").Figures);
        }
    }
}
