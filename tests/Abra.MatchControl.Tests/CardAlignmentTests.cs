using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// How one team reads the other's card: the card, else the first card of its nearest chain the reader lists,
    /// else its generic system, else nothing -- and what TeamArguments.For tells it.
    /// </summary>
    [Collection("CardAlignment")]   // sets the static nearest chains
    public class CardAlignmentTests : IDisposable
    {
        private static readonly Dictionary<string, IReadOnlyList<string>> Chains = new(StringComparer.OrdinalIgnoreCase)
        {
            ["DownTwo-21GF"] = new[] { "GIB-BBO", "21GF" },
            ["Brill-21GF"] = new[] { "GIB-BBO", "21GF" },
            ["BBA-Sayc"] = new[] { "SAYC" },
            ["Shark-Sayc"] = new[] { "21GF" },
        };

        public CardAlignmentTests() => CardAlignment.Nearest = c => Chains.TryGetValue(c, out var chain) ? chain : Array.Empty<string>();
        public void Dispose() => CardAlignment.Nearest = _ => Array.Empty<string>();

        private static EngineDef Author(string name) => new() { Name = name, Kind = "seatapi", System = "X", Url = "http://a" };
        private static readonly EngineDef DownTwo = new() { Name = "DownTwo", Kind = "seatapi", System = "DownTwo", Url = "http://d" };
        private static readonly EngineDef Shark = new() { Name = "PowerShark", Kind = "seatapi", System = "Shark", Url = "http://s", ClosedUrl = "http://s2" };
        private static readonly EngineDef Bba = new() { Name = "BBA", Kind = "seatapi", System = "BBA", Url = "http://b", ClosedUrl = "http://b2" };
        private static readonly EngineDef Brill = new() { Name = "Brill", Kind = "brill", Url = "http://br" };
        private static readonly EngineDef Lia = new() { Name = "Lia", Kind = "lia", Reads = "lia", Url = "http://l" };
        private static readonly EngineDef Ben = new() { Name = "BEN", Kind = "ben", System = "BEN-21GF", Reads = "ben", Url = "http://be" };

        private static readonly EngineReads Tm = new(new[] { "Brill-21GF", "GIB-BBO", "BBA-21GF", "21GF", "Robo-Sayc", "Shark-Sayc" }, true);

        private static string? ParamValue(List<string> args, string key)
        {
            for (int i = 0; i + 1 < args.Count; i++)
                if (args[i].EndsWith("-param") && args[i + 1].StartsWith(key + "=")) return args[i + 1][(key.Length + 1)..];
            return null;
        }

        [Fact]
        public void A_server_that_lists_the_card_reads_it_exactly()
        {
            var r = CardAlignment.For(Author("Reader"), Shark, "Brill-21GF", new EngineReads(new[] { "Brill-21GF", "GIB-BBO" }, false));
            Assert.Equal(("exact", "Brill-21GF"), (r.Quality, r.Told));
            Assert.False(r.Weak);
        }

        [Fact]
        public void A_server_without_the_card_is_told_the_nearest_it_lists()
        {
            // DownTwo's own card: the reader lists GIB-BBO, its nearest -- which is also its family, so SeatMatch picks
            // it alone and nothing is set by hand.
            var reads = new EngineReads(new[] { "GIB-BBO", "SAYC" }, false);
            var r = CardAlignment.For(Author("Reader"), DownTwo, null, reads);
            Assert.Equal(("nearest", "GIB-BBO"), (r.Quality, r.Told));
            Assert.True(r.Weak);
            Assert.Null(ParamValue(TeamArguments.For("home", Author("Reader"), DownTwo, null, null, reads), "theirSystem"));
        }

        [Fact]
        public void The_nearest_card_is_set_by_hand_where_SeatMatch_would_send_nothing()
        {
            // Brill-21GF has no family: SeatMatch alone sends nothing to a reader that lists only GIB-BBO.
            var reads = new EngineReads(new[] { "GIB-BBO" }, false);
            Assert.Equal("GIB-BBO", ParamValue(TeamArguments.For("home", Author("Reader"), Brill, null, null, reads), "theirSystem"));
        }

        [Fact]
        public void A_Brill_team_is_not_sent_its_Systems_folder_as_theirSystem()
        {
            // SeatMatch has Brill read the opponent by the other side's --away-system; "Systems/WBridge5" is no shared
            // name, and was a 400 at match start.
            var wb5 = new EngineDef { Name = "WBridge5", Kind = "seatapi", System = "WBridge5", Url = "http://w" };
            var reads = new EngineReads(new[] { "Brill-21GF", "WBridge5-Sayc" }, false);
            Assert.Null(ParamValue(TeamArguments.For("home", Brill, wb5, null, null, reads), "theirSystem"));
        }

        [Fact]
        public void A_generic_name_is_matched_only_as_itself()
        {
            // BBA-Sayc's chain is SAYC: a list with Robo-Sayc but no SAYC reads nothing, not RoboBridge's card.
            var r = CardAlignment.For(Author("Reader"), Bba, "BBA-Sayc", new EngineReads(new[] { "Robo-Sayc" }, false));
            Assert.Equal("none", r.Quality);
            var g = CardAlignment.For(Author("Reader"), Bba, "BBA-Sayc", new EngineReads(new[] { "sayc" }, false));
            Assert.Equal(("generic", "sayc"), (g.Quality, g.Told));
        }

        [Fact]
        public void A_table_manager_robot_is_told_SAYC_as_Robo_Sayc()
        {
            // Abra.TmSeatApi lists robots' cards, not SAYC: without this BBA-Sayc was read by the players' names.
            var r = CardAlignment.For(Shark, Bba, "BBA-Sayc", Tm);
            Assert.Equal(("generic", "Robo-Sayc", "RoboBridge"), (r.Quality, r.Told, r.Robot));
            Assert.Equal("Robo-Sayc", ParamValue(TeamArguments.For("home", Shark, Bba, null, "BBA-Sayc", Tm), "opponentCard"));
            // One that does list SAYC is told SAYC.
            Assert.Equal("SAYC", CardAlignment.For(Shark, Bba, "BBA-Sayc", new EngineReads(new[] { "Robo-Sayc", "SAYC" }, true)).Told);
        }

        [Fact]
        public void A_table_manager_robot_reads_a_default_card_by_player_name_and_a_chosen_one_by_opponentCard()
        {
            var byName = CardAlignment.For(Bba, Shark, null, Tm);
            Assert.Equal("table", byName.Quality);
            Assert.Null(ParamValue(TeamArguments.For("home", Bba, Shark, null, null, Tm), "opponentCard"));

            var chosen = CardAlignment.For(Bba, Shark, "Brill-21GF", Tm);
            Assert.Equal(("exact", "Brill-21GF", "Brill"), (chosen.Quality, chosen.Told, chosen.Robot));
            Assert.Equal("Brill-21GF", ParamValue(TeamArguments.For("home", Bba, Shark, null, "Brill-21GF", Tm), "opponentCard"));
        }

        [Fact]
        public void Brill_reads_a_chosen_card_with_the_nearest_system_it_has()
        {
            var r = CardAlignment.For(Brill, Bba, "BBA-Sayc", new EngineReads(null, false));
            // BBA-Sayc -> SAYC, which is Robo-Sayc's old name: Brill's model of it is RoboBridge's.
            Assert.Equal(("Systems/RoboBridge", "generic"), (r.Told, r.Quality));
            var args = TeamArguments.For("away", Bba, Brill, "BBA-Sayc", null, Tm);
            Assert.Equal("RoboBridge", args[args.IndexOf("--away-system") + 1]);
        }

        [Fact]
        public void A_robot_keyed_reader_is_told_by_its_table_for_the_chosen_cards_robot()
        {
            var r = CardAlignment.For(Lia, Shark, "Brill-21GF", new EngineReads(null, false));
            Assert.Equal(("exact", "Brill"), (r.Quality, r.Robot));
            var args = TeamArguments.For("home", Lia, Shark, null, "Brill-21GF", new EngineReads(null, false));
            Assert.Equal(TeamArguments.LiaCard("Brill").System, ParamValue(args, "system_{their}"));
        }

        [Fact]
        public void BEN_is_told_the_nearest_card_it_lists_for_a_chosen_card()
        {
            var reads = new EngineReads(new[] { "BEN-21GF", "GIB-BBO", "Brill-21GF" }, false);
            var args = TeamArguments.For("home", Ben, Shark, null, "Brill-21GF", reads);
            Assert.Equal("Brill-21GF", ParamValue(args, "theirSystem"));
            // Its default card: BEN's own table, as before.
            Assert.Equal(TeamArguments.BenReadName(Shark), ParamValue(TeamArguments.For("home", Ben, Shark, null, null, reads), "theirSystem"));
        }

        [Fact]
        public void The_request_form_gets_every_direction_on_every_card()
        {
            // BBA plays two cards; Brill reads each with its own model where it has one; BBA reads Brill's default by its table.
            var bbaCards = new EngineDef { Name = "BBA", Kind = "seatapi", System = "BBA", Url = "http://b", ClosedUrl = "http://b2", Cards = new[] { "BBA-21GF", "BBA-Sayc" } };
            var cards = new EngineCards();
            var field = new[] { Brill, bbaCards };

            var brillReads = LiveHostRequests.ReadsFor(Brill, field, cards);
            Assert.Equal(new[] { "BBA" }, brillReads.Keys);
            Assert.Equal(new[] { "BBA-21GF", "BBA-Sayc" }, brillReads["BBA"].Keys.OrderBy(k => k));
            Assert.All(brillReads["BBA"].Values, r => Assert.False(string.IsNullOrEmpty(r.Quality)));

            var bbaReads = LiveHostRequests.ReadsFor(bbaCards, field, cards);
            Assert.Equal(CardAlignment.For(bbaCards, Brill, null, cards.ReadsOf(bbaCards)).Quality, Assert.Single(bbaReads["Brill"]).Value.Quality);
        }
}
}
