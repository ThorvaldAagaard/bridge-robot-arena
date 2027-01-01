using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>A robot added on the page Robots is recognised, so it and its opponents are told each other's systems.</summary>
    [Collection("CardAlignment")]   // one test sets the static nearest chains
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

        /// <summary>
        /// Redoublet plays its own card, GIB-BBO without 22 settings. A robot that does not list that card is told GIB-BBO, and
        /// robots with tables of their own read it as GIB 2/1 as BBO plays it.
        /// </summary>
        [Fact]
        public void Redoublet_is_read_as_GIB_on_BBO_where_its_own_card_is_not_listed()
        {
            var redoublet = Added("Redoublet", "Redoublet");
            Assert.Equal("Redoublet", redoublet.KnownAs);
            Assert.Equal("GIB-BBO", CardAlignment.For(Added("Other"), redoublet, "Redoublet", new(new[] { "GIB-BBO", "BEN-21GF" }, false)).Told);
            Assert.Equal("Redoublet", CardAlignment.For(Added("Other"), redoublet, "Redoublet", new(new[] { "GIB-BBO", "Redoublet" }, false)).Told);
            Assert.Equal("GIB-BBO", SeatApi.OpponentCards.BenReadName("Redoublet", "GIB"));
            Assert.Equal("GIB-BBO", SeatApi.OpponentCards.RoboBridgeCard("Redoublet", "GIB"));
            Assert.Equal("CardBot-RL", SeatApi.OpponentCards.RoboBridgeCard("CardBot", "BEN"));   // its own card, not its readAs robot's
        }

        /// <summary>Unknown to ABRA, Sid, BridgeCup and Lundi were read as BEN by RoboBridge, and the first two were not described to a robot with a list.</summary>
        [Theory]
        [InlineData("Sid", "GIB-BBO", "GIB-BBO")]
        [InlineData("BridgeCup", "GIB-BBO", "GIB-BBO")]
        [InlineData("Lundi", "SAYC", "Pidgin")]
        public void Sid_BridgeCup_and_Lundi_are_read_by_the_system_they_play(string name, string roboBridge, string listed)
        {
            var lists = new[] { "BEN-21GF", "GIB-BBO", "SAYC", "Pidgin" };
            var robot = Added(name, name);
            Assert.Equal(roboBridge, Sent("theirSystem", Added("RoboBridge"), robot, new(lists, true)));
            Assert.Equal(listed, CardAlignment.For(Added("CardBot"), robot, null, new(lists, false)).Told);
            Assert.Equal("GIB-BBO", SeatApi.OpponentCards.BenReadName("Sid", "GIB"));
            Assert.Equal("GIB-BBO", SeatApi.OpponentCards.BenReadName("BridgeCup", "GIB"));
        }

        /// <summary>STARK AlphaBridge bids BRL's strong pass: told as that where it is listed, and never as a natural card.</summary>
        [Fact]
        public void Stark_AlphaBridge_is_read_as_the_strong_pass_it_plays()
        {
            var robot = Added("Stark", "STARK AlphaBridge G");
            Assert.Equal("Stark-AlphaBridge", robot.KnownAs);
            Assert.Equal("BRL-StrongPass", CardAlignment.For(Added("Brill"), robot, null, new(new[] { "Brill-21GF", "BRL-StrongPass" }, false)).Told);
            Assert.Null(Sent("theirSystem", Added("RoboBridge"), robot, new(new[] { "BEN-21GF", "GIB-BBO", "SAYC" }, true)));
            Assert.Null(SeatApi.OpponentCards.BenReadName("Stark-AlphaBridge", "BRL-StrongPass"));
            Assert.Equal("brl_fsp", Sent("theirSystem", Added("Creole"), robot, new(null, false)));
            Assert.Equal("brl_fsp", Sent("theirSystem", Added("Creole"), Added("BRL-StrongPass"), new(null, false)));
            foreach (string reader in new[] { "CardBot", "Sid", "BrilliaNN" })
                Assert.Equal("BRL-StrongPass", Sent("theirSystem", Added(reader), robot, new(new[] { "GIB-BBO", "BRL-StrongPass" }, false)));
        }

        /// <summary>Muppet is BEN's server with BRL's strong pass: known by its own name, told as a strong pass, and never asked to play BEN's system.</summary>
        [Fact]
        public void Muppet_is_read_as_the_strong_pass_it_plays()
        {
            var robot = Added("My muppet", "Muppet", "http://h:8085");
            Assert.Equal("Muppet", robot.KnownAs);
            Assert.Equal("BRL-StrongPass", CardAlignment.For(Added("Brill"), robot, null, new(new[] { "Brill-21GF", "BRL-StrongPass" }, false)).Told);
            Assert.Null(Sent("theirSystem", Added("RoboBridge"), robot, new(new[] { "BEN-21GF", "GIB-BBO", "SAYC" }, true)));
            Assert.Null(SeatApi.OpponentCards.BenReadName("Muppet", "BRL-StrongPass"));
            Assert.Equal("brl_fsp", Sent("theirSystem", Added("Creole"), robot, new(null, false)));
            // Its server is BEN's and lists BEN's systems first, but the strong pass is its default.
            var cards = new EngineCards();
            cards.Learn(robot, EngineCards.ReadAnswer("{\"playsSystems\":[\"BEN-21GF\",\"GIB-BBO\",\"BRL-StrongPass\"],\"defaults\":{\"ourSystem\":\"BRL-StrongPass\"}}")!);
            Assert.Equal("BRL-StrongPass", cards.For(robot).Default);
            Assert.NotEqual("BEN-21GF", Sent("ourSystem", robot, Added("BEN"), new(new[] { "BEN-21GF", "GIB-BBO", "BRL-StrongPass" }, false)) ?? "");
        }

        /// <summary>
        /// BridgeDuo's own system is like no other card: only a robot that lists it is told it. RoboBridge read it as BEN. Entered on
        /// GIB-BBO, which it also plays, it is read as that.
        /// </summary>
        [Fact]
        public void BridgeDuo_is_read_as_no_other_robots_card()
        {
            var robot = new AddedRobot("BridgeDuo", "BridgeDuo", "http://h:1", Says: "Bridge Duo").ToEngine();
            Assert.Equal("BridgeDuo", robot.KnownAs);
            var lists = new[] { "BEN-21GF", "GIB-BBO", "SAYC", "21GF" };
            Assert.Null(Sent("theirSystem", Added("RoboBridge"), robot, new(lists, true)));
            Assert.Null(SeatApi.OpponentCards.RoboBridgeCard("BridgeDuo", "BridgeDuo"));
            Assert.Null(SeatApi.OpponentCards.BenReadName("BridgeDuo", "BridgeDuo"));
            Assert.Null(CardAlignment.For(Added("BEN"), robot, null, new(lists, false)).Told);
            Assert.Null(CardAlignment.For(Added("Brill"), robot, null, new(lists, false)).Told);
            Assert.Equal("BridgeDuo", CardAlignment.For(Added("Other"), robot, null, new(new[] { "GIB-BBO", "BridgeDuo" }, false)).Told);
            Assert.Equal("GIB-BBO", CardAlignment.For(Added("Brill"), robot, "GIB-BBO", new(lists, false)).Told);
        }

        /// <summary>Bridge Pro plays 21GF. BEN, which does not list that name, was told nothing, and RoboBridge read it as BEN.</summary>
        [Theory]
        [InlineData("RoboBridge", true, "LIA-21GF", "LIA-21GF", "BEN-21GF", "BBA-ZBridge")]
        [InlineData("BEN", false, "BBA-21GF", "BEN-21GF", "GIB-BBO", "BBA-21GF")]
        [InlineData("BBA ZBridge", false, "BBA-21GF", "21GF", "BBA-21GF")]
        public void Bridge_Pro_is_read_as_the_nearest_card_listed(string reader, bool players, string told, params string[] lists)
        {
            var bridgePro = Added("Bridge Pro", "Bridge Pro");
            var reads = new EngineReads(lists, players);
            Assert.Equal("BridgePro", bridgePro.KnownAs);
            Assert.Equal(told, Sent("theirSystem", Added(reader), bridgePro, reads) ?? CardAlignment.For(Added(reader), bridgePro, null, reads).Told);
        }

        /// <summary>Kinjal's card is close to Bridge Pro's, and the same cards are nearest to it, so it is read as Bridge Pro is.</summary>
        [Theory]
        [InlineData("RoboBridge", true, "LIA-21GF", "LIA-21GF", "BEN-21GF", "BBA-ZBridge")]
        [InlineData("BEN", false, "BBA-21GF", "BEN-21GF", "GIB-BBO", "BBA-21GF")]
        public void Kinjal_is_read_as_Bridge_Pro_is(string reader, bool players, string told, params string[] lists)
        {
            var kinjal = Added("Kinjal", "Kinjal");
            var reads = new EngineReads(lists, players);
            Assert.Equal("Kinjal", kinjal.KnownAs);
            Assert.Equal(told, Sent("theirSystem", Added(reader), kinjal, reads) ?? CardAlignment.For(Added(reader), kinjal, null, reads).Told);
        }

        /// <summary>Both are read as BBA, which signals UDCA, but signal standard themselves. Creole was told UDCA.</summary>
        [Theory]
        [InlineData("Bridge Pro", "STANDARD")]
        [InlineData("Kinjal", "STANDARD")]
        [InlineData("BBA", "UDCA")]
        public void Creole_is_told_the_signals_they_give(string opponent, string carding) =>
            Assert.Equal(carding, Sent("theirCarding", Added("Creole"), Added(opponent, opponent), ListsNothing));

        /// <summary>A robot that lists 21GF, the name Bridge Pro gives its own system, is told that.</summary>
        [Fact]
        public void Bridge_Pros_own_name_for_its_system_goes_first()
        {
            var before = TeamArguments.AdvertisedDefault;
            TeamArguments.AdvertisedDefault = e => e.Name == "Bridge Pro" ? "21GF" : null;
            try
            {
                var bridgePro = Added("Bridge Pro", "Bridge Pro");
                Assert.Equal("21GF", CardAlignment.For(Added("Lundi"), bridgePro, null, new(new[] { "BBA-21GF", "21GF" }, false)).Told);
                Assert.Equal("21GF", Sent("ourSystem", bridgePro, Added("BEN"), new(new[] { "21GF", "GIB-BBO" }, true)));   // and it is told it plays 21GF
            }
            finally { TeamArguments.AdvertisedDefault = before; }
        }

        /// <summary>The card file published beside Match Control gives Redoublet's nearest cards.</summary>
        [Fact]
        public void Redoublets_card_file_names_its_nearest_cards()
        {
            var chains = SeatApi.SeatApiCardFiles.NearestChains(Path.Combine(AppContext.BaseDirectory, "Systems"));
            Assert.Equal(new[] { "GIB-BBO", "21GF" }, chains["Redoublet"]);
            Assert.Equal(new[] { "SAYC" }, chains["Redoublet-Clubspeler"]);
        }

        /// <summary>CardBot's server lists its cards, so they are offered without a setting; the others read them as the nearest card.</summary>
        [Theory]
        [InlineData("CardBot-GIB-Team", "GIB-BBO", "Systems/BBOGib")]
        [InlineData("CardBot-21GF-Team", "Brill-21GF", "Systems/Brill")]
        public void CardBots_team_cards_are_offered_and_read_as_their_nearest_card(string card, string nearest, string system)
        {
            var cardbot = Added("CardBot", "CardBot");
            var cards = new EngineCards();
            cards.Learn(cardbot, EngineCards.ReadAnswer(
                "{\"playsSystems\":[\"CardBot-RL\",\"GIB-BBO\",\"Brill-21GF\",\"CardBot-GIB-Team\",\"CardBot-21GF-Team\"],\"defaults\":{\"ourSystem\":\"CardBot-RL\"}}")!);
            Assert.Null(cards.CardError(cardbot, card));
            Assert.Equal(5, cards.For(cardbot).Cards.Count);

            var chains = SeatApi.SeatApiCardFiles.NearestChains(Path.Combine(AppContext.BaseDirectory, "Systems"));
            var before = CardAlignment.Nearest;
            try
            {
                CardAlignment.Nearest = c => chains.TryGetValue(c, out var chain) ? chain : Array.Empty<string>();
                string[] lists = { "BEN-21GF", "GIB-BBO", "Brill-21GF" };
                Assert.Equal(nearest, CardAlignment.For(Added("Other"), cardbot, card, new(lists, false)).Told);
                Assert.Equal(nearest, CardAlignment.For(Added("Other"), cardbot, card, new(lists, true)).Told);   // a Table Manager robot
                Assert.Equal(system, CardAlignment.For(new EngineDef { Name = "Brill", Kind = "brill", Url = "http://b" }, cardbot, card, new(null, false)).Told);
            }
            finally
            {
                CardAlignment.Nearest = before;
            }
        }

        /// <summary>A card no table knows is read by the system in its name; a chain or family that names a system wins over it.</summary>
        [Theory]
        [InlineData("NewRobot-21GF", "21GF")]
        [InlineData("NewRobot-Sayc", "SAYC")]
        [InlineData("NewRobot-PolishClub", "POLISH")]
        [InlineData("New-Robot-Precision", "PRECISION")]
        [InlineData("WBridge5-Sayc", "SEF")]
        [InlineData("NewRobot-Natural", null)]
        [InlineData("NewRobot", null)]
        public void A_card_no_table_knows_goes_as_the_system_in_its_name(string card, string? generic)
        {
            var before = CardAlignment.Nearest;
            try
            {
                CardAlignment.Nearest = _ => Array.Empty<string>();
                string[] lists = { "GIB-BBO", "21GF", "SAYC", "ACOL", "SEF", "PRECISION", "POLISH" };
                var (told, _, quality) = CardAlignment.Walk(card, n => CardAlignment.Listed(n, lists));
                Assert.Equal(generic, told);
                Assert.Equal(generic == null ? "none" : "generic", quality);
            }
            finally
            {
                CardAlignment.Nearest = before;
            }
        }

        /// <summary>BridgeCup's server lists five systems of its own beside GIB-BBO: each is offered, and told as the nearest name a robot lists.</summary>
        [Theory]
        [InlineData("BridgeCup-21GF", "GIB-BBO")]
        [InlineData("BridgeCup-PolishClub", "POLISH")]
        [InlineData("BridgeCup-Precision", "PRECISION")]
        [InlineData("BridgeCup-BenjiAcol", "ACOL")]
        [InlineData("BridgeCup-Natural", "ACOL")]
        public void BridgeCups_own_systems_are_offered_and_told_as_their_nearest_name(string card, string nearest)
        {
            var bridgeCup = Added("BridgeCup", "BridgeCup");
            var cards = new EngineCards();
            cards.Learn(bridgeCup, EngineCards.ReadAnswer(
                "{\"playsSystems\":[\"GIB-BBO\",\"BridgeCup-21GF\",\"BridgeCup-PolishClub\",\"BridgeCup-Precision\",\"BridgeCup-BenjiAcol\",\"BridgeCup-Natural\"],\"defaults\":{\"ourSystem\":\"GIB-BBO\"}}")!);
            Assert.Null(cards.CardError(bridgeCup, card));
            Assert.Equal("GIB-BBO", cards.For(bridgeCup).Default);

            string systems = Path.Combine(AppContext.BaseDirectory, "Systems");
            Assert.EndsWith(Path.Combine("BridgeCup-Native", "carding.json"), SeatApi.SeatApiCardFiles.CardingPath(systems, card));
            var chains = SeatApi.SeatApiCardFiles.NearestChains(systems);
            var before = CardAlignment.Nearest;
            try
            {
                CardAlignment.Nearest = c => chains.TryGetValue(c, out var chain) ? chain : Array.Empty<string>();
                string[] lists = { "GIB-BBO", "POLISH", "PRECISION", "ACOL" };
                Assert.Equal(nearest, CardAlignment.For(Added("Other"), bridgeCup, card, new(lists, false)).Told);
                Assert.Equal(nearest, SeatApi.SeatApiCardNames.AdvertisedOrFamily(card, lists));
            }
            finally
            {
                CardAlignment.Nearest = before;
            }
        }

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
