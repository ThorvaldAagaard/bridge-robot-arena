using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// A team entered with a card other than its default: the card replaces its default as the shared name
    /// SeatMatch sends, and Brill reads it with the card's system.
    /// </summary>
    [Collection("CardAlignment")]   // it sets the static hooks of TeamArguments
    public class ChosenCardTests
    {
        private static EngineDef Shark => new() { Name = "PowerShark", Kind = "seatapi", System = "Shark", Url = "http://x", ClosedUrl = "http://y" };
        private static EngineDef Brill => new() { Name = "Brill", Kind = "brill", Url = "http://b" };
        private static EngineDef BbaSeat => new() { Name = "BBA-SeatApi", Kind = "seatapi", System = "BBA", Url = "http://d" };

        private static string Arg(List<string> args, string flag) => args[args.IndexOf(flag) + 1];

        private static string? ParamValue(List<string> args, string key)
        {
            for (int i = 0; i + 1 < args.Count; i++)
                if (args[i].EndsWith("-param") && args[i + 1].StartsWith(key + "=")) return args[i + 1][(key.Length + 1)..];
            return null;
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
        public void The_default_its_server_states_is_not_a_chosen_card()
        {
            var robot = new EngineDef { Name = "New", Kind = "seatapi", System = "GIB-BBO", Url = "http://m" };
            var cards = new EngineCards();
            cards.Learn(robot, new EngineAnswer(new[] { "New", "New-Sayc" }, "New", null, false));
            try
            {
                TeamArguments.AdvertisedDefault = cards.LearnedDefault;
                Assert.Null(TeamArguments.Chosen(robot, "New"));
                Assert.Equal("New-Sayc", TeamArguments.Chosen(robot, "New-Sayc"));
                Assert.Equal("New", Arg(TeamArguments.For("home", robot, Brill), "--home-shared-system"));
                Assert.Equal("New-Sayc", Arg(TeamArguments.For("home", robot, Brill, "New-Sayc"), "--home-shared-system"));
            }
            finally { TeamArguments.AdvertisedDefault = _ => null; }
            Assert.Null(new EngineCards().LearnedDefault(robot));   // never asked: no stated default
        }

        /// <summary>A robot may ask for the players' names without being a Table Manager robot: it is still told the card it lists.</summary>
        [Theory]
        [InlineData(null, false)]
        [InlineData("Abra.TmSeatApi (Table Manager)", true)]
        [InlineData("Brill.TmSeatApi (Table Manager)", true)]
        public void Only_a_Table_Manager_robot_is_sent_opponentCard(string? via, bool sent)
        {
            var (reader, other) = (new AddedRobot("Reader", "GIB-BBO", "http://b").ToEngine(), new AddedRobot("Other", "CardBot-RL", "http://c").ToEngine());
            var cards = new EngineCards();
            cards.Learn(reader, EngineCards.ReadAnswer("{\"playsSystems\":[\"GIB-BBO\"],\"readsSystems\":[\"GIB-BBO\",\"CardBot-RL\"],\"players\":true" + (via == null ? "" : $",\"via\":\"{via}\"") + "}")!);
            var reads = cards.ReadsOf(reader);
            Assert.Equal("exact", CardAlignment.For(reader, other, null, reads).Quality);
            Assert.Equal(sent ? "CardBot-RL" : null, ParamValue(TeamArguments.For("home", reader, other, reads: reads), "opponentCard"));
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
            Assert.Equal("BBA-Natural", Arg(args, "--away-shared-system"));
            Assert.Equal("BBA", Arg(args, "--away-system"));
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
        public void Describe_names_the_chosen_cards()
        {
            string line = TeamArguments.Describe(Shark, "Brill-21GF");
            Assert.StartsWith("PowerShark plays Brill-21GF (chosen; its default is Shark-Sayc)", line);
        }
    }
}
