using Abra.Pbn;

namespace Cadabra.Tests
{
    public class AlertsTests
    {
        /// <summary>Why the last call of the auction is artificial, its player holding the hand.</summary>
        private static string? Why(string auction, string hand, string? explanation = null)
        {
            var calls = auction.Split('-').Select((c, i) => new TableCall((PbnPlayer)(i % 4), c, null)).ToList();
            calls[^1] = calls[^1] with { Explanation = explanation };
            return Alerts.Artificial(calls, calls.Count - 1, hand);
        }

        [Theory]
        [InlineData("1NT-Pass-2D", "S=0-6,H=5+,HCP=0-25,ART,TRF,F1 :: Transfer")]
        [InlineData("1NT-Pass-2D", "transfer · 25 HCP or less · 5+ H")]
        [InlineData("1NT-Pass-2C", "S=0-13,C=0-13,HCP=7-11 :: Stayman")]
        [InlineData("1S-Pass-2C-Pass-3C-Pass-4D", "18+ total points, cue-bid, slam try")]
        [InlineData("1S-Pass-4NT", "HCP=21-37 :: Blackwood 0314, for !S")]
        [InlineData("1S-Pass-4NT-Pass-5C", "1 or 4 key cards")]
        [InlineData("1S-Pass-2NT-Pass-3H", "shortness; 5+ spades; 0-1 hearts; forcing")]
        public void The_explanation_says_so(string auction, string text) => Assert.StartsWith("The explanation", Why(auction, "A2.AKQ2.KQJ2.J42", text));

        [Theory]
        [InlineData("1NT-Pass-2C-Pass-2H", "Stayman: 4-5 hearts, may have 4 spades")]
        [InlineData("1NT-Pass-2C-Pass-3NT", "Stayman: game, no fit found")]
        [InlineData("1NT-Pass-2H-Pass-2S", "transfer completed; 2-4 spades")]
        [InlineData("1S-Pass-4S", "S=3-4,HCP=4-8,NF :: Minimum, At most 2 keycards")]
        [InlineData("1S-Pass-4NT-Pass-5S-Pass-6NT", "HCP=18+,ASK,S/O :: To play, asks partner to pass")]
        public void A_convention_that_is_only_mentioned_does_not_count(string auction, string text) => Assert.Null(Why(auction, "J42.AKQ2.KQJ2.A2", text));

        [Theory]
        [InlineData("1C", "AKQ2.KJ82.J942.2", "natural", "1 card in the suit")]
        [InlineData("1S-2H-Pass-3S", "2.KJ82.J942.AK32", null, "1 card in the suit")]   // the opponents' suit
        [InlineData("Pass", "AKQ2.KJ82.J94.A2", null, "18 HCP")]
        [InlineData("1C", "AKQ2.KJ82.J94.A2", "2+ clubs, 12-21 HCP", null)]             // told about
        [InlineData("1C", "AKQ2.KJ2.J94.A32", null, null)]
        [InlineData("1H-Pass-2C-Pass-2H-Pass-3C-Pass-4C", "AKQ2.KJ82.J942.2", null, null)]   // support
        [InlineData("1NT-Pass-2D-Pass-2H", "AKQ2.J2.KJ42.A82", null, null)]              // completes the transfer
        public void The_hand_says_so(string auction, string hand, string? text, string? expected) => Assert.Equal(expected, Why(auction, hand, text));

        private static string Pbn(string board, string hands, string auction, string note = "") => string.Concat(new[] { "Open", "Closed" }.Select(room => $"""
            [Event "Test"]
            [Board "{board}"]
            [Room "{room}"]
            [HomeTeam "Alpha"]
            [VisitTeam "Beta"]
            [Dealer "N"]
            [Vulnerable "None"]
            [Deal "N:{hands}"]
            [Declarer "N"]
            [Contract "1C"]
            [Result "7"]
            [Auction "N"]
            {(room == "Open" ? auction : "1S Pass Pass Pass")}
            {(room == "Open" ? note : "")}


            """));

        [Fact]
        public void One_short_club_among_many_is_natural_and_an_alerted_one_is_not_missing()
        {
            // North's hand, and the other 39 cards as they come.
            static string Deal(string north)
            {
                string[] suits = north.Split('.');
                var rest = Enumerable.Range(0, 4).SelectMany(s => "AKQJT98765432".Where(c => !suits[s].Contains(c)).Select(c => (Suit: s, Card: c))).ToList();
                return north + string.Concat(Enumerable.Range(0, 3).Select(h => " " + string.Join('.', Enumerable.Range(0, 4)
                    .Select(s => string.Concat(rest.Skip(h * 13).Take(13).Where(x => x.Suit == s).Select(x => x.Card))))));
            }
            string Clubs(int n, bool isShort) => Deal(isShort ? $"AKQ{n}.KJ82.J942.3" : $"AK{n}.KJ8.J92.AT98");
            var usual = string.Concat(Enumerable.Range(3, 5).Select(n => Pbn(n.ToString(), Clubs(n, n == 3), "1C Pass Pass Pass")));
            var (teams, bids) = Alerts.Check(new[] { (Match.Read(usual), (string?)null) });
            Assert.Empty(bids);
            Assert.Equal(new TeamAlerts("Alpha", 5, 0), teams[0]);

            var often = Pbn("1", Clubs(3, true), "1C Pass Pass Pass") + Pbn("2", Clubs(4, true), "1C Pass Pass Pass") + Pbn("3", Clubs(5, true), "1C =1= Pass Pass Pass", "[Note \"1:* strong\"]");
            (teams, bids) = Alerts.Check(new[] { (Match.Read(often), (string?)null) });
            var club = Assert.Single(bids);
            Assert.Equal(("Alpha", "1C", "", "hand", 2, 2, 1), (club.Team, club.Call, club.After, club.Evidence, club.Times, club.Uses, club.AlsoAlerted));
            Assert.Equal(new TeamAlerts("Alpha", 3, 1), teams[0]);
        }
    }
}
