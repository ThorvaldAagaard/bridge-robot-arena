using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// The cards an engine can be entered with: read from GET / playsSystems with defaults.ourSystem,
    /// engines.json "cards" over that, the engine's one default card when neither says.
    /// </summary>
    public class EngineCardsTests
    {
        [Fact]
        public void Reads_playsSystems_with_the_default_first_and_old_names_as_card_names()
        {
            // MortyAI's answer (2026-12-10): the old name 21GF-GIB is GIB-BBO; SAYC and SEF are generic names, kept.
            var read = EngineCards.Read("{\"playsSystems\":[\"21GF\",\"21GF-GIB\",\"SAYC\",\"SEF\"],\"defaults\":{\"ourSystem\":\"21GF-GIB\"}}");
            Assert.NotNull(read);
            Assert.Equal(new[] { "GIB-BBO", "21GF", "SAYC", "SEF" }, read.Value.Cards);
            Assert.Equal("GIB-BBO", read.Value.Default);
        }

        [Fact]
        public void A_generic_SAYC_is_not_read_as_Robo_Sayc()
        {
            var read = EngineCards.Read("{\"playsSystems\":[\"Rays-Sayc\",\"SAYC\"],\"defaults\":{\"ourSystem\":\"SAYC\"}}");
            Assert.Equal(new[] { "SAYC", "Rays-Sayc" }, read!.Value.Cards);
        }

        [Fact]
        public void A_default_it_does_not_list_leaves_the_first()
        {
            var read = EngineCards.Read("{\"playsSystems\":[\"Shark-Sayc\",\"Brill-21GF\"],\"defaults\":{\"ourSystem\":\"BBA-21GF\"}}");
            Assert.Equal("Shark-Sayc", read!.Value.Default);
        }

        [Fact]
        public void Duplicates_by_old_name_are_listed_once()
        {
            var read = EngineCards.Read("{\"playsSystems\":[\"Brill-21GF\",\"BRILL:OWN\",\"Brill\"]}");
            Assert.Equal(new[] { "Brill-21GF" }, read!.Value.Cards);
        }

        [Theory]
        [InlineData("{\"name\":\"x\"}")]
        [InlineData("{\"playsSystems\":[]}")]
        [InlineData("{\"playsSystems\":\"GIB-BBO\"}")]
        [InlineData("<html>not json</html>")]
        public void No_list_reads_as_null(string body) => Assert.Null(EngineCards.Read(body));

        [Fact]
        public void Engines_json_cards_win_and_an_engine_never_asked_has_its_default_card()
        {
            var cards = new EngineCards();
            var listed = cards.For(new EngineDef { Name = "BBOBen", Kind = "bboben", Cards = new[] { "21GF-GIB", "BEN-21GF" } });
            Assert.Equal(new[] { "GIB-BBO", "BEN-21GF" }, listed.Cards);
            Assert.Equal("GIB-BBO", listed.Default);
            Assert.Equal("engines.json", listed.Source);

            var never = cards.For(new EngineDef { Name = "PowerShark", Kind = "seatapi", System = "Shark" });
            Assert.Equal(new[] { "Shark-Sayc" }, never.Cards);
            Assert.Equal("its default card", never.Source);
        }
    }
}
