using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>A robot added on the page Robots is recognised, so it and its opponents are told each other's systems.</summary>
    public class KnownRobotsTests
    {
        private static EngineDef Added(string name, string? says = null, string url = "http://h:1")
            => new AddedRobot(name, "21GF", url, Says: says).ToEngine();

        private static readonly EngineReads ListsNothing = new(null, false);

        /// <summary>The value of a parameter <paramref name="reader"/> is sent against <paramref name="opponent"/>.</summary>
        private static string? Sent(string key, EngineDef reader, EngineDef opponent, EngineReads reads)
            => TeamArguments.For("home", reader, opponent, reads: reads).FirstOrDefault(a => a.StartsWith(key + "="))?[(key.Length + 1)..];

        [Theory]
        [InlineData("BBO Ben", null, "BBOBen")]
        [InlineData("My favourite", "Bridge Baron", "BridgeBaron")]
        [InlineData("BBA", "BBA ZBridge", "BBAZBridge")]      // what it says it is goes before what it is called
        [InlineData("BRL", "BRL-RL", "BRL")]
        [InlineData("BRL", "BRL", "BRL-StrongPass")]          // the model named BRL is the strong pass
        [InlineData("Test", "PidginV4", "Pidgin")]
        [InlineData("Shark Bridge", null, "PowerShark")]
        [InlineData("Robot A", "Robot A", null)]
        [InlineData("", "", null)]
        public void A_robot_is_known_by_what_it_says_or_is_called(string name, string? says, string? known)
            => Assert.Equal(known, KnownRobots.Find(name, says, "http://h:1")?.Name);

        [Fact]
        public void BENCB_is_BENs_server_asked_for_another_card_player()
            => Assert.Equal("BENCB", KnownRobots.Find("x", "BEN", "http://h:8085?playEngine=BENCB")?.Name);

        /// <summary>Creole lists no systems it reads. Added on the page it was told nothing at all.</summary>
        [Fact]
        public void A_robot_that_lists_nothing_is_told_by_its_own_names()
        {
            Assert.Equal("ep_shark-sayc", Sent("theirSystem", Added("Creole"), Added("PowerShark"), ListsNothing));
            Assert.Equal("21GF-GIB", Sent("theirSystem", Added("BBO Ben"), Added("BrilliaNN"), ListsNothing));
        }

        /// <summary>A name a robot does not list may be refused on every call, so its own list decides.</summary>
        [Fact]
        public void What_a_robot_lists_goes_before_ABRAs_table()
        {
            var lists = new EngineReads(new[] { "Shark-Sayc" }, false);
            Assert.DoesNotContain(TeamArguments.For("home", Added("Creole"), Added("PowerShark"), reads: lists), a => a.Contains("ep_shark-sayc"));   // SeatMatch sends it the listed name
            Assert.Equal("Shark-Sayc", CardAlignment.For(Added("Creole"), Added("PowerShark"), null, lists).Told);
        }

        [Fact]
        public void A_robot_is_read_as_the_one_whose_system_it_plays()
        {
            var lists = new EngineReads(new[] { "GIB-BBO", "BEN-21GF" }, false);
            Assert.Equal("GIB-BBO", CardAlignment.For(Added("Other"), Added("BrilliaNN"), null, lists).Told);
            Assert.Equal("BEN-21GF", CardAlignment.For(Added("Other"), Added("BENCB"), null, lists).Told);
            Assert.Equal("BEN-21GF", CardAlignment.For(Added("Other"), Added("CardBot"), null, lists).Told);
        }

        [Fact]
        public void The_card_that_describes_the_opponent_best_is_told_where_it_is_listed()
        {
            Assert.Equal("GIB-21GF", CardAlignment.For(Added("Other"), Added("GIB"), null, new(new[] { "GIB-BBO", "GIB-21GF" }, false)).Told);
            Assert.Equal("GIB-BBO", CardAlignment.For(Added("Other"), Added("GIB"), null, new(new[] { "GIB-BBO" }, false)).Told);
        }

        /// <summary>A robot plays what its opponents are told: BrilliaNN GIB-BBO, though its server names Brill's system; BENCB BEN's.</summary>
        [Theory]
        [InlineData("BrilliaNN", "Brill-21GF", "GIB-BBO")]
        [InlineData("BENCB", "BEN-21GF", "BEN-21GF")]
        [InlineData("BEN", "BEN-21GF", "BEN-21GF")]
        public void A_robot_plays_the_system_its_opponents_are_told(string name, string stated, string plays)
        {
            var cards = new EngineCards();
            var robot = Added(name);
            cards.Learn(robot, EngineCards.ReadAnswer("{\"playsSystems\":[\"" + stated + "\",\"GIB-BBO\"],\"defaults\":{\"ourSystem\":\"" + stated + "\"}}")!);
            Assert.Equal(plays, cards.For(robot).Default);
            Assert.Equal(2, cards.For(robot).Cards.Count);
            Assert.Equal(plays, TeamArguments.SharedNameOf(robot));
        }

        /// <summary>WBridge5's settings files all give it the system WBridge5-Sayc describes, so BEN, which knows two, is told that one.</summary>
        [Fact]
        public void WBridge5_is_read_by_the_card_its_settings_play()
            => Assert.Equal("WBridge5-Sayc", CardAlignment.For(Added("BEN"), Added("WBridge5"), null, new(new[] { "WBridge5-21GF", "WBridge5-Sayc" }, false)).Told);

        [Fact]
        public void An_unknown_robot_is_told_as_before()
        {
            var robot = Added("My robot");
            Assert.Null(robot.KnownAs);
            Assert.Equal("none", robot.Reads);
            Assert.Null(Sent("theirSystem", robot, Added("Creole"), ListsNothing));
        }
    }
}
