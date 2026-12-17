using Abra.Pbn;
using SeatApi;

namespace Abra.TmSeatApi.Tests
{
    /// <summary>The protocol as a Table Manager robot sees it, line by line.</summary>
    public class TableManagerSeatRobotTests
    {
        private const string SouthHand = "AKQ2.K54.K32.432", SouthCards = "S A K Q 2. H K 5 4. D K 3 2. C 4 3 2.";

        private static (TableManagerSeatRobot Robot, int Port) SouthRobot(bool alerts = true)
        {
            int port = FakeEngine.FreePort();
            return (new TableManagerSeatRobot("Robot", null, port - (int)PbnPlayer.S, TimeSpan.FromSeconds(10)) { SendAlerts = alerts }, port);
        }

        private static SeatBidRequest Bid(PbnPlayer dealer, string[] auction, params string?[] explanations) => new()
        {
            Seat = PbnPlayer.S,
            Dealer = dealer,
            Vulnerability = PbnVulnerability.None,
            Hand = SouthHand,
            Auction = auction,
            AuctionExplanations = explanations,
            SystemName = "",
            OpponentSystemName = "",
        };

        [Fact]
        public async Task A_robot_is_seated_dealt_its_cards_told_the_calls_and_asked_for_its_own()
        {
            var (robot, port) = SouthRobot();
            using var _ = robot;
            var answer = robot.GetBidAsync(Bid(PbnPlayer.N, ["1N", "X"], null, PbnBid.ArtificialNoteMarker + " both majors"), default);
            using var south = await FakeEngine.ConnectAsync(port);
            await south.SitAsync("South", asks: "ANYPL");
            await south.TakeBoardAsync("South", "Board number 1. Dealer North. Neither vulnerable.", SouthCards);
            await south.SayAsync("SOUTH ready for  NORTH's bid");   // WBridge5's capitals and spaces
            await south.HearAsync("North bids 1NT");
            await south.SayAsync("South ready for East's bid");
            await south.HearAsync("East doubles Alert. both majors");
            await south.SayAsync("South bids 2C Alert. Asks for majors");

            var result = await answer;
            Assert.Equal(("2C", "Asks for majors", true), (result.Bid, result.Explanation, result.Alert));
        }

        [Theory]
        [InlineData(19, true, "Alert. strong")]
        [InlineData(19, false, "Infos. strong")]   // TM_ALERTS=0
        [InlineData(18, true, "")]                 // an older protocol has no explanations
        public async Task An_opponents_alert_is_told_as_the_robot_can_take_it(int version, bool alerts, string told)
        {
            var (robot, port) = SouthRobot(alerts);
            using var _ = robot;
            var answer = robot.GetBidAsync(Bid(PbnPlayer.E, ["2C"], PbnBid.ArtificialNoteMarker + " strong"), default);
            using var south = await FakeEngine.ConnectAsync(port);
            await south.SitAsync("South", version);
            await south.TakeBoardAsync("South", "Board number 1. Dealer East. Neither vulnerable.", SouthCards);
            await south.SayAsync("South ready for East's bid");
            await south.HearAsync($"East bids 2C {told}".TrimEnd());
            await south.SayAsync("South passes");
            Assert.Equal("Pass", (await answer).Bid);
        }

        [Theory]
        [InlineData("South passes", "Pass", null, false)]
        [InlineData("South doubles.", "X", null, false)]
        [InlineData("SOUTH redoubles", "XX", null, false)]
        [InlineData("South bids 3NT", "3N", null, false)]
        [InlineData("South bids 2H Alert.", "2H", null, true)]
        [InlineData("South bids 2H Infos. 5 hearts", "2H", "5 hearts", false)]
        // WBridge5 and Shark Bridge have their own ways to say it.
        [InlineData("SOUTH bids 1S Infos.C=0-8,D=0-8,H=0-7,S=5-8,Total=2-25. Alert.", "1S", "2-25 total points, 5+♠", true)]
        [InlineData("South bids 2DAlert: Type: 'One round force' ShortConv: 'Transfer' Conv: '' Explanation: '5+ hearts'", "2D",
            "Transfer: 5+ hearts (one round force)", true)]
        public async Task The_robots_own_call_is_read_as_each_robot_writes_it(string said, string bid, string? explanation, bool alert)
        {
            var (robot, port) = SouthRobot();
            using var _ = robot;
            var answer = robot.GetBidAsync(Bid(PbnPlayer.S, []), default);
            using var south = await FakeEngine.ConnectAsync(port);
            await south.SitAsync("South");
            await south.TakeBoardAsync("South", "Board number 1. Dealer South. Neither vulnerable.", SouthCards);
            await south.SayAsync(said);
            var result = await answer;
            Assert.Equal((bid, explanation, alert), (result.Bid, result.Explanation, result.Alert));
        }

        [Fact]
        public async Task Declarer_sees_dummy_after_the_lead_and_plays_both_hands()
        {
            string[] auction = ["1N", "Pass", "Pass", "Pass"];
            var contract = Play.ContractOf(auction, PbnVulnerability.None, PbnPlayer.S)!;
            SeatCardRequest Card(PbnPlayer seat, string played)
            {
                var cards = Play.ParsePlayed(played);
                return new()
                {
                    Seat = seat,
                    Decider = PbnPlayer.S,
                    Dealer = PbnPlayer.S,
                    Vulnerability = PbnVulnerability.None,
                    Contract = contract,
                    Auction = auction,
                    CardsPlayed = cards,
                    CardSeats = Play.SeatsOf(cards, contract),
                    ScoreByTricksTaken = new int[14],
                    Hand = SouthHand,
                    Dummy = "765.JT9.QJT.AKQ7",
                    SystemName = "",
                    OpponentSystemName = "",
                    Game = new PbnGame(),
                };
            }

            var (robot, port) = SouthRobot();
            using var _ = robot;
            var bid = robot.GetBidAsync(Bid(PbnPlayer.S, []), default);
            using var south = await FakeEngine.ConnectAsync(port);
            await south.SitAsync("South");
            await south.TakeBoardAsync("South", "Board number 1. Dealer South. Neither vulnerable.", SouthCards);
            await south.SayAsync("South bids 1NT");
            await bid;

            var dummysCard = robot.GetCardAsync(Card(PbnPlayer.N, "H2"), default);
            foreach (string seat in new[] { "West", "North", "East" })
            {
                await south.SayAsync($"South ready for {seat}'s bid");
                await south.HearAsync($"{seat} passes");
            }
            await south.SayAsync("South ready for West's card to trick 1");
            await south.HearAsync("West plays 2H");
            await south.SayAsync("South ready for dummy");
            await south.HearAsync("Dummy's cards : S 7 6 5. H J T 9. D Q J T. C A K Q 7.");
            await south.SayAsync("Dummy plays JH");
            Assert.Equal("HJ", (await dummysCard).Card.ToString());

            var own = robot.GetCardAsync(Card(PbnPlayer.S, "H2HJH3"), default);
            await south.SayAsync("South ready for East's card to trick 1");
            await south.HearAsync("East plays 3H");
            await south.SayAsync("South plays 4h");
            Assert.Equal("H4", (await own).Card.ToString());

            var lead = robot.GetCardAsync(Card(PbnPlayer.N, "H2HJH3H4"), default);   // dummy won the trick
            await south.HearAsync("Dummy to lead");
            await south.SayAsync("North plays 10D");
            Assert.Equal("DT", (await lead).Card.ToString());
        }

        [Theory]
        [InlineData("Connecting \"Test\" as North using protocol version 19", "asked to sit North")]
        [InlineData("Connecting \"Test\" as South using protocol version 20", "version 20")]
        [InlineData("Hello", "expected Connecting")]
        public async Task A_robot_that_cannot_sit_there_gets_a_clear_error(string said, string error)
        {
            var (robot, port) = SouthRobot();
            using var _ = robot;
            var answer = robot.GetBidAsync(Bid(PbnPlayer.S, []), default);
            using var south = await FakeEngine.ConnectAsync(port);
            await south.SayAsync(said);
            Assert.Contains(error, (await Assert.ThrowsAnyAsync<Exception>(() => answer)).Message);
        }

        [Fact]
        public async Task A_robot_that_stops_before_it_connects_fails_at_once_with_its_exit_code()
        {
            using var robot = new TableManagerSeatRobot("Robot", "dotnet --version", null, TimeSpan.FromMinutes(5));
            var answer = robot.GetBidAsync(Bid(PbnPlayer.S, []), default).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Contains("the engine exited (code 0) before connecting", (await Assert.ThrowsAsync<InvalidOperationException>(() => answer)).Message);
        }

        [Theory]
        [InlineData(@"""C:\My robots\robot.exe"" -p {port}", @"C:\My robots\robot.exe", "-p {port}")]
        [InlineData(@"C:\My robots\robot.exe -p {port}", @"C:\My robots\robot.exe", "-p {port}")]
        [InlineData("python robot.py {port}", "python", "robot.py {port}")]
        [InlineData("robot", "robot", "")]
        public void A_command_is_split_into_the_program_and_the_rest(string command, string exe, string args)
            => Assert.Equal((exe, args), TableManagerSeatRobot.SplitCommand(command));

        [Fact]
        public void An_empty_suit_is_a_dash()
            => Assert.Equal("'s cards : S A K Q J T 9 8. H -. D 4 3 2. C T 9 8.", TableManagerSeatRobot.CardsText("AKQJT98..432.T98"));
    }
}
