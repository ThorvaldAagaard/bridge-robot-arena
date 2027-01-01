using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// A team entered with a card other than its default: the card replaces its default as the shared name
    /// SeatMatch sends, and Brill reads it with the card's system.
    /// </summary>
    [Collection("CardAlignment")]   // CardAlignmentTests sets the static nearest chains
    public class ChosenCardTests
    {
        private static EngineDef Shark => new() { Name = "PowerShark", Kind = "seatapi", System = "Shark", Url = "http://x", ClosedUrl = "http://y" };
        private static EngineDef Brill => new() { Name = "Brill", Kind = "brill", Url = "http://b" };
        private static EngineDef BboBen => new() { Name = "BBOBen", Kind = "bboben", Reads = "forced", Url = "http://c" };
        private static EngineDef BbaSeat => new() { Name = "BBA-SeatApi", Kind = "seatapi", System = "BBA", Reads = "bbaseat", ReadAs = "BBA", Url = "http://d" };

        private static string Arg(List<string> args, string flag) => args[args.IndexOf(flag) + 1];

        private static string? ParamValue(List<string> args, string key)
        {
            for (int i = 0; i + 1 < args.Count; i++)
                if (args[i].EndsWith("-param") && args[i + 1].StartsWith(key + "=")) return args[i + 1][(key.Length + 1)..];
            return null;
        }

        /// <summary>Blue Chip in the Brill Cup, 2026-12-27: entered on BlueChip-Sayc, its server's default is ACOL.</summary>
        [Fact]
        public void The_card_it_is_known_by_is_a_choice_when_its_server_has_another_default()
        {
            var blueChip = new EngineDef { Name = "BlueChip", Kind = "seatapi", System = "BlueChip-Sayc", Url = "http://bc" };
            var (before, beforeCard) = (TeamArguments.AdvertisedDefault, TeamArguments.AdvertisedCard);
            try
            {
                TeamArguments.AdvertisedDefault = _ => "ACOL";
                TeamArguments.AdvertisedCard = (_, card) => card is "ACOL" or "BlueChip-Sayc";
                string shared = TeamArguments.SharedNameOf(blueChip);
                Assert.Equal(shared, TeamArguments.Chosen(blueChip, shared));
                Assert.Null(TeamArguments.Chosen(blueChip, "ACOL"));
                Assert.Null(TeamArguments.Chosen(blueChip, null));
                TeamArguments.AdvertisedCard = (_, card) => card == "ACOL";   // not a card it plays: only what others call it
                Assert.Null(TeamArguments.Chosen(blueChip, shared));
            }
            finally { (TeamArguments.AdvertisedDefault, TeamArguments.AdvertisedCard) = (before, beforeCard); }
        }

        [Fact]
        public void A_chosen_card_is_the_shared_name_and_Brill_reads_it_with_its_system()
        {
            var args = TeamArguments.For("home", Shark, Brill, "Brill-21GF");
            Assert.Equal("Brill-21GF", Arg(args, "--home-shared-system"));
            Assert.Equal("Brill-21GF", Arg(args, "--home-shared-carding"));
            Assert.Equal("Brill", Arg(args, "--home-system"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Shark-Sayc")]
        [InlineData("SHARK:SHARK")]   // the default by its old name
        public void No_card_or_the_default_changes_nothing(string? card)
            => Assert.Equal(TeamArguments.For("home", Shark, Brill), TeamArguments.For("home", Shark, Brill, card));

        [Fact]
        public void The_default_a_readAs_engines_GET_states_is_not_a_chosen_card()
        {
            // MortyAI is read as GIB (SharedNameOf = GIB-BBO), but its server's default card is MortyAI.
            var morty = new EngineDef { Name = "MortyAI", Kind = "seatapi", System = "BBOGib", ReadAs = "GIB", Url = "http://m" };
            var cards = new EngineCards();
            cards.Learn(morty, new EngineAnswer(new[] { "MortyAI", "MortyAI-Sayc" }, "MortyAI", null, false));
            try
            {
                TeamArguments.AdvertisedDefault = cards.LearnedDefault;
                Assert.Null(TeamArguments.Chosen(morty, "MortyAI"));
                Assert.Null(TeamArguments.Chosen(morty, "GIB-BBO"));
                Assert.Equal("MortyAI-Sayc", TeamArguments.Chosen(morty, "MortyAI-Sayc"));
                Assert.Equal(TeamArguments.For("home", morty, Brill), TeamArguments.For("home", morty, Brill, "MortyAI"));
                // On its default it is told ourSystem=MortyAI (its GET / does not list GIB-BBO, so nothing went before);
                // the opponents are still told the shared name.
                var args = TeamArguments.For("home", morty, Brill);
                Assert.Equal("MortyAI", ParamValue(args, "ourSystem"));
                Assert.Equal("GIB-BBO", Arg(args, "--home-shared-system"));
                // On a chosen card it is told that card, once.
                var sayc = TeamArguments.For("home", morty, Brill, "MortyAI-Sayc");
                Assert.Equal("MortyAI-Sayc", Arg(sayc, "--home-shared-system"));
                Assert.Null(ParamValue(sayc, "ourSystem"));
            }
            finally
            {
                TeamArguments.AdvertisedDefault = _ => null;
            }
            Assert.Null(new EngineCards().LearnedDefault(morty));   // never asked: no stated default
        }

        /// <summary>
        /// BridgeCup asks for the players' names and lists CardBot-RL. It was taken for a Table Manager robot, and told that CardBot
        /// plays BEN-21GF. A real one, of any age, is still left to go by the names.
        /// </summary>
        [Theory]
        [InlineData(null, true)]
        [InlineData("Abra.TmSeatApi (Table Manager)", false)]
        [InlineData("Brill.TmSeatApi (Table Manager)", false)]
        public void A_robot_that_asks_for_the_players_is_told_the_card_it_lists_unless_it_is_a_Table_Manager_robot(string? via, bool told)
        {
            var bridgeCup = new AddedRobot("BridgeCup", "GIB-BBO", "http://b", Says: "BridgeCup").ToEngine();
            var cardbot = new AddedRobot("CardBot", "CardBot-RL", "http://c", Says: "CardBot").ToEngine();
            var cards = new EngineCards();
            cards.Learn(bridgeCup, EngineCards.ReadAnswer(
                "{\"playsSystems\":[\"GIB-BBO\"],\"readsSystems\":[\"GIB-BBO\",\"BEN-21GF\",\"CardBot-RL\"],\"cardings\":[\"GIB-BBO\",\"BEN-21GF\",\"CardBot-RL\"],"
                + "\"defaults\":{\"ourSystem\":\"GIB-BBO\"},\"players\":true" + (via == null ? "" : $",\"via\":\"{via}\"") + "}")!);
            cards.Learn(cardbot, EngineCards.ReadAnswer(
                "{\"playsSystems\":[\"CardBot-RL\",\"GIB-BBO\"],\"defaults\":{\"ourSystem\":\"CardBot-RL\"},\"players\":true}")!);
            try
            {
                TeamArguments.AdvertisedDefault = cards.LearnedDefault;
                var reads = cards.ReadsOf(bridgeCup);
                // The dialog names the default card; that is the same as naming none.
                foreach (string? card in new[] { null, "CardBot-RL" })
                {
                    var reading = CardAlignment.For(bridgeCup, cardbot, card, reads);
                    var args = TeamArguments.For("home", bridgeCup, cardbot, "GIB-BBO", card, reads);
                    Assert.Equal(told ? ("exact", "CardBot-RL", "CardBot-RL") : ("table", "BEN-21GF", null), (reading.Quality, reading.Card, reading.Told));
                    Assert.Equal(told ? "CardBot-RL" : null, ParamValue(args, "theirSystem"));
                    Assert.Equal(told ? "CardBot-RL" : null, ParamValue(args, "theirCarding"));
                    Assert.Null(ParamValue(args, "opponentCard"));
                }
                // Another card than its default: opponentCard is Abra.TmSeatApi's own parameter, so only that is sent it.
                var chosen = TeamArguments.For("home", bridgeCup, cardbot, null, "GIB-BBO", reads);
                Assert.Equal(told ? null : "GIB-BBO", ParamValue(chosen, "opponentCard"));
                Assert.Equal("GIB-BBO", CardAlignment.For(bridgeCup, cardbot, "GIB-BBO", reads).Told);
            }
            finally
            {
                TeamArguments.AdvertisedDefault = _ => null;
            }
        }

        [Fact]
        public void A_robot_read_as_another_leads_by_its_own_card_and_the_opponents_are_told_so_where_they_list_it()
        {
            // CardBot on CardBot-RL is read as BEN, and was told ourCarding=BEN-21GF, which it also lists.
            var cardbot = new EngineDef { Name = "CardBot", Kind = "seatapi", System = "CardBot-RL", ReadAs = "BEN", Url = "http://c" };
            var other = new EngineDef { Name = "SomeRobot", Kind = "seatapi", System = "SAYC", Url = "http://s" };
            var ben = new EngineDef { Name = "BEN", Kind = "ben", Reads = "ben", Url = "http://e" };
            var cards = new EngineCards();
            cards.Learn(cardbot, EngineCards.ReadAnswer(
                "{\"playsSystems\":[\"CardBot-RL\",\"GIB-BBO\"],\"cardings\":[\"CardBot-RL\",\"BEN-21GF\"],\"defaults\":{\"ourSystem\":\"CardBot-RL\"}}")!);
            var lists = new EngineReads(new[] { "BEN-21GF" }, false, new[] { "BEN-21GF", "CardBot-RL" });
            var listsNot = new EngineReads(new[] { "BEN-21GF" }, false, new[] { "BEN-21GF" });
            try
            {
                TeamArguments.AdvertisedDefault = cards.LearnedDefault;
                var args = TeamArguments.For("away", cardbot, Brill, reads: cards.ReadsOf(cardbot));
                Assert.Equal("CardBot-RL", ParamValue(args, "ourSystem"));
                Assert.Equal("CardBot-RL", Arg(args, "--away-own-carding"));
                Assert.Equal("BEN-21GF", Arg(args, "--away-shared-carding"));
                // A chosen card goes as the shared name; a carding it does not list is never sent.
                Assert.DoesNotContain("--away-own-carding", TeamArguments.For("away", cardbot, Brill, "GIB-BBO", reads: cards.ReadsOf(cardbot)));
                Assert.DoesNotContain("--away-own-carding", TeamArguments.For("away", cardbot, Brill, reads: listsNot));

                // The opponents: its own carding where they list it, and only on its default card.
                Assert.Equal("CardBot-RL", Arg(TeamArguments.For("home", other, cardbot, reads: lists), "--home-reads-carding"));
                Assert.DoesNotContain("--home-reads-carding", TeamArguments.For("home", other, cardbot, reads: listsNot));
                Assert.DoesNotContain("--home-reads-carding", TeamArguments.For("home", other, cardbot, null, "GIB-BBO", lists));
                Assert.DoesNotContain("--home-reads-carding", TeamArguments.For("home", Brill, cardbot, reads: lists));
                Assert.Equal("CardBot-RL", ParamValue(TeamArguments.For("home", ben, cardbot, reads: lists), "theirCarding"));
                Assert.Equal("BEN-21GF", ParamValue(TeamArguments.For("home", ben, cardbot, reads: listsNot), "theirCarding"));
            }
            finally
            {
                TeamArguments.AdvertisedDefault = _ => null;
            }
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Brill-21GF")]   // what the brilliann container's GET / states: the first system its Brill.Service loads
        [InlineData("GIB-BBO")]      // what engines.json "cards": ["GIB-BBO"] makes the default
        public void A_Brill_kind_engine_on_another_system_is_named_by_that_systems_card_and_never_told_ourSystem(string? stated)
        {
            // BrilliaNN bids BBOGib (2026-12-12). It was named Brill-21GF like every Brill-kind team, and with a GIB-BBO
            // card pinned it was sent ourSystem=GIB-BBO beside nsSystem/ewSystem, which Brill.Service refuses (a 400).
            var brilliann = new EngineDef { Name = "BrilliaNN", Kind = "brill", System = "BBOGib", Url = "http://n" };
            try
            {
                TeamArguments.AdvertisedDefault = _ => stated;
                Assert.Equal("GIB-BBO", TeamArguments.SharedNameOf(brilliann));
                Assert.Null(TeamArguments.Chosen(brilliann, "GIB-BBO"));   // its own card is its default, not a choice
                var args = TeamArguments.For("home", brilliann, Brill);
                Assert.Equal("GIB-BBO", Arg(args, "--home-shared-system"));
                Assert.Equal("BBOGib", Arg(args, "--home-system"));
                Assert.Null(ParamValue(args, "ourSystem"));
                Assert.Null(ParamValue(TeamArguments.For("home", brilliann, Brill, "GIB-BBO"), "ourSystem"));
            }
            finally
            {
                TeamArguments.AdvertisedDefault = _ => null;
            }
            // Brill itself keeps its own card.
            Assert.Equal("Brill-21GF", TeamArguments.SharedNameOf(Brill));
            Assert.Equal("Brill-21GF", TeamArguments.SharedNameOf(new EngineDef { Name = "Brill", Kind = "brill", System = "Brill", Url = "http://b" }));
        }

        [Fact]
        public void A_card_Brill_has_no_model_of_is_read_with_the_engines_own_system()
        {
            var args = TeamArguments.For("away", BbaSeat, Brill, "BBA-Natural");
            Assert.Equal("BBA-Natural", ParamValue(args, "ourSystem"));
            Assert.Equal("BBA", Arg(args, "--away-system"));
            Assert.Contains("Brill has no model of it", TeamArguments.Describe(BbaSeat, Brill, "BBA-Natural", null));
        }

        [Fact]
        public void A_forced_server_is_sent_the_opponents_chosen_card()
        {
            var args = TeamArguments.For("home", BboBen, Shark, null, "Brill-21GF");
            Assert.Equal("Brill", ParamValue(args, "theirSystem"));   // Brill-21GF's old name, as forced servers are sent
        }

        [Fact]
        public void A_chosen_card_is_marked_so_the_servers_preferred_card_does_not_replace_it()
        {
            Assert.Contains("--home-card-chosen", TeamArguments.For("home", Shark, Brill, "Brill-21GF"));
            Assert.Contains("--away-card-chosen", TeamArguments.For("away", Shark, Brill, "Brill-21GF"));
            Assert.DoesNotContain("--home-card-chosen", TeamArguments.For("home", Shark, Brill));
            Assert.DoesNotContain("--home-card-chosen", TeamArguments.For("home", Shark, Brill, "Shark-Sayc"));
            // The opponents' chosen card marks their side only.
            Assert.DoesNotContain("--home-card-chosen", TeamArguments.For("home", Brill, Shark, null, "Brill-21GF"));
        }

        [Fact]
        public void Describe_reads_the_opponents_with_their_chosen_card()
            => Assert.StartsWith("Brill reads PowerShark with Systems/BBOGib", TeamArguments.Describe(Brill, Shark, null, "GIB-BBO"));

        [Fact]
        public void Describe_names_the_chosen_cards()
        {
            string line = TeamArguments.Describe(Shark, Brill, "Brill-21GF", null);
            Assert.StartsWith("PowerShark plays Brill-21GF (chosen; its default is Shark-Sayc, Brill reads it with Systems/Brill)", line);
        }
    }
}
