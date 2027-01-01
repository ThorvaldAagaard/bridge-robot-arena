namespace Cadabra.Tests
{
    public class DescriptionsTests
    {
        private static string Said(string text) => string.Join(", ", Descriptions.Read(text));

        [Theory]
        [InlineData("S=2-5,H=2-5,D=0+,C=0+,HCP=15-18,Total=15-18,NAT,BAL :: Natural 1NT overcall", "S 2-5, H 2-5, HCP 15-18")]
        [InlineData("* S=0+,HCP=(14)15-17,Total=(14)15-17,BAL", "HCP 14-17")]
        [InlineData("* 5-6 spades 1-4 hearts. 3-14 HCP.", "HCP 3-14, S 5-6", "H 1-4")]
        [InlineData("12-14 HCP, 3+ !C", "HCP 12-14, C 3+")]
        [InlineData("5+♠", "S 5+")]
        [InlineData("S=2-5,C=2-5,HCP=15-18,Stop_C=1 :: Natural", "S 2-5, C 2-5, HCP 15-18")]
        [InlineData("* 5 to 7 cards in spades, up to 6 cards in hearts, up to 11 HCP.", "S 5-7, H 0-6, HCP 0-11")]
        [InlineData("* 4 to 13 cards in diamonds, 10 to 35 total points.", "D 4-13")]
        [InlineData("10-21 points. At least 4D. At most 5H. At most 5S.", "HCP 10-21", "D 4+", "H 0-5", "S 0-5")]
        [InlineData("15-17 points. At least 2C. 2-5H.", "HCP 15-17", "C 2+", "H 2-5")]
        [InlineData("At most 12 points.", "HCP 0-12")]
        [InlineData("* Stayman: At least 8 points. At most 4H.", "HCP 8+", "H 0-4")]
        [InlineData("8-16 total points. Exactly 4D.", "D 4")]
        public void Limits_are_read_from_the_ways_robots_write_them(string text, params string[] expected)
            => Assert.All(expected, e => Assert.All(e.Split(", "), limit => Assert.Contains(limit, Said(text).Split(", "))));

        [Theory]
        [InlineData("S=0+,H=0+,D=0+,C=0+,HCP=0+,Total=0+ :: Pass")]
        [InlineData("5+ spades, or 5+ hearts")]
        [InlineData("Typical 9-17 HCP, 4-6 diamonds")]
        [InlineData("2-12 total points")]
        [InlineData("At least 13 total points.")]
        [InlineData("15-17 points")]
        [InlineData("* 6hcp or weak minor: At most 3H.")]
        [InlineData("?")]
        [InlineData("Denies 4 spades")]
        [InlineData("natural")]
        [InlineData("*")]
        [InlineData(null)]
        public void What_is_not_certain_is_not_checked(string? text) => Assert.Empty(Descriptions.Read(text));

        [Theory]
        [InlineData(1, 1, false)]
        [InlineData(2, 2, true)]
        [InlineData(2, 20, false)]
        [InlineData(3, 20, false)]
        [InlineData(5, 20, true)]
        public void A_pattern_is_more_than_chance(int far, int uses, bool pattern) => Assert.Equal(pattern, Descriptions.IsPattern(far, uses));

        // East has 2.Q642.T954.AT76 (6 points), West 543.AKT.AK82.Q43 (16).
        private static string Record(string board, string room, string auction, params string[] notes) => $"""
            [Event "Test"]
            [Board "{board}"]
            [Room "{room}"]
            [HomeTeam "Alpha"]
            [VisitTeam "Beta"]
            [Dealer "N"]
            [Vulnerable "None"]
            [Deal "N:AT876.J93.QJ3.K2 {(board == "1" ? "2" : "3")}.Q642.T954.AT76 KQJ9.875.76.J985 54{(board == "1" ? "3" : "2")}.AKT.AK82.Q43"]
            [Declarer "E"]
            [Contract "1N"]
            [Result "7"]
            [Auction "N"]
            {auction}
            {string.Join("\n", notes.Select((n, i) => $"[Note \"{i + 1}:{n}\"]"))}


            """;

        [Fact]
        public void A_call_that_is_never_as_explained_is_a_pattern_and_counted_once_an_auction()
        {
            const string Overcall = "S=2-5,H=2-5,D=2-5,C=2-5,HCP=15-18,Total=15-18,NAT,BAL :: Natural 1NT overcall";
            string pbn = string.Concat(new[] { "1", "2" }.Select(b =>
                Record(b, "Open", "1S =1= 1NT =2= Pass Pass\nX Pass =3= Pass Pass", "S=5+,HCP=11-21", Overcall, "HCP=15-18")
                + Record(b, "Closed", "Pass 1NT Pass Pass\nPass")));
            var (teams, mismatches) = Descriptions.Check(Match.Read(pbn));

            var overcall = Assert.Single(mismatches);
            Assert.Equal(("Beta", "overcall", "1NT", 2, 2, true), (overcall.Team, overcall.Situation, overcall.Call, overcall.Far, overcall.Uses, overcall.Pattern));
            Assert.Equal(new MismatchExample("1", "Open", "E", "1S", "2.Q642.T954.AT76", "HCP 15-18 described, 6 held"), overcall.Examples[0]);
            // The singleton spade is one card short: near on its own, and the pass that repeats the points is not counted again.
            Assert.Equal(new DescribedCalls("Beta", 14, 4, 2, 0, 0, 2), teams[1]);
            Assert.Equal((2, 2), (teams[0].Checked, teams[0].Within));
        }

        /// <summary>RoboBridge writes "?" for a call it has no explanation of.</summary>
        [Fact]
        public void A_question_mark_is_no_explanation()
        {
            string pbn = Record("1", "Open", "1S =1= 1NT =2= Pass =3= Pass\nPass", "S=5+,HCP=11-21", "?", "At most 5 points.")
                + Record("1", "Closed", "Pass 1NT Pass Pass\nPass");
            var (teams, _) = Descriptions.Check(Match.Read(pbn));
            Assert.Equal(("Alpha", 2), (teams[0].Team, teams[0].Explained));
            Assert.Equal(("Beta", 0), (teams[1].Team, teams[1].Explained));
        }

        /// <summary>The form docs/SeatRobotApi.md recommends.</summary>
        [Fact]
        public void The_recommended_form_is_read_in_full() => Assert.Equal("HCP 15-17, H 2-5, S 2-5, C 0-3", Said("15-17 HCP, 2-5 hearts, 2-5 spades, up to 3 clubs"));
    }
}
