using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>The overview of a match's cards: whether what a team is told fits what its opponents play.</summary>
    public class MatchCardsTests
    {
        private static SentCards Team(string name, string? plays = "GIB-BBO", string? told = null, bool lists = true, bool byName = false, bool prefers = false, string? error = null)
            => new(name, plays, plays, told, told, Array.Empty<string>(), Array.Empty<string>(), null, lists, byName, prefers, error);

        private static string Quality(SentCards team, SentCards opponents) => MatchCards.Judge(team, opponents).System.Quality;

        [Fact]
        public void The_card_told_is_compared_with_the_card_played()
        {
            var brill = Team("Brill", "Brill-21GF");
            Assert.Equal("exact", Quality(Team("R", told: "Brill-21GF"), brill));
            Assert.Equal("exact", Quality(Team("R", told: "Brill"), brill));   // the card's old name
            Assert.Equal("different", Quality(Team("R", told: "SAYC"), brill));
            Assert.Equal("none", Quality(Team("R"), brill));
            Assert.Equal("generic", Quality(Team("R", told: "SAYC"), Team("Rays", "Rays-Sayc")));
        }

        [Fact]
        public void A_server_that_says_nothing_or_goes_by_names_is_not_called_exact()
        {
            var brill = Team("Brill", "Brill-21GF");
            Assert.Equal("unconfirmed", Quality(Team("R", told: "Brill", lists: false), brill));
            Assert.Equal("name", Quality(Team("R", told: "SAYC", byName: true), brill));
            Assert.Equal("name", Quality(Team("R", byName: true), Team("Pidgin", "PIDGIN:VIENNA") with { KnownAs = "Pidgin" }));
            Assert.Equal("different", Quality(Team("R", told: "SAYC", byName: true, prefers: true), brill));
            Assert.Equal("exact", Quality(Team("R", told: "MortyAINovel"), Team("MortyAINovel", "MortyAI")));
            Assert.Equal("unconfirmed", Quality(Team("Creole", told: "own_name", lists: false) with { Assumes = "2/1" }, brill));
            Assert.Contains("reads them as Brill-21GF, its default", MatchCards.Judge(Team("R") with { Assumes = "Brill-21GF" }, Team("X", "SAYC")).System.Text);
            Assert.Equal("silent", Quality(Team("R", told: "Brill-21GF", error: "its server did not answer"), brill));
        }

        /// <summary>A name that is not the card played is as good as the way it was found.</summary>
        [Theory]
        [InlineData("saved", "ACOL", "saved")]
        [InlineData("nearest", "ACOL", "nearest")]
        [InlineData("generic", "ACOL", "generic")]
        [InlineData("exact", "ACOL", "exact")]     // what its opponents are told is set for the robot
        [InlineData("saved", "SAYC", "different")]  // it was told another name than the one found
        public void A_card_told_in_its_place_is_named_by_how_it_was_found(string found, string foundTold, string quality)
            => Assert.Equal(quality, MatchCards.Judge(Team("R", told: "ACOL"), Team("New", "New-Natural"),
                new CardReading("R", "New", "New-Natural", false, foundTold, found, "")).System.Quality);

        [Fact]
        public void SeatMatchs_line_is_found_among_its_other_output()
        {
            string line = "noise\nCARDS [{\"name\":\"A\",\"plays\":\"SAYC\",\"sent\":[],\"notes\":[],\"lists\":true},{\"name\":\"B\",\"plays\":\"SAYC\",\"theirSystem\":\"SAYC\",\"sent\":[],\"notes\":[],\"lists\":true}]\n";
            var both = MatchCards.Read(line)!;
            Assert.Equal(("none", "exact"), (both[0].System.Quality, both[1].System.Quality));
            Assert.Null(MatchCards.Read("nothing here"));
        }
    }
}
