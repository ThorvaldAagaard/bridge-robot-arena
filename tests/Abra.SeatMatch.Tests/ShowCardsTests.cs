using SeatApi;

namespace Abra.SeatMatch.Tests
{
    /// <summary>--show-cards says what a match would send, from the same request a match builds.</summary>
    public class ShowCardsTests
    {
        [Fact]
        public void A_name_the_server_does_not_list_is_shown_as_not_sent()
        {
            var brill = new TeamSpec { Name = "Brill", Kind = SeatRobotKind.SeatApi, BaseUrl = "http://b", SharedSystem = "Brill-21GF" };
            var other = new TeamSpec { Name = "Other", Kind = SeatRobotKind.SeatApi, BaseUrl = "http://o", SharedSystem = "BRL-StrongPass" };
            SeatApiCapabilities Caps(params string[] reads) => new(new[] { "Brill-21GF" }, reads, new[] { "Brill-21GF" }, new Dictionary<string, string>());

            var before = ShowCards.Describe(brill, other, Caps("Brill-21GF"), null);
            Assert.Equal(("Brill-21GF", null), (before.Plays, before.TheirSystem));
            Assert.Contains(before.Notes, n => n.Contains("theirSystem=BRL-StrongPass"));

            var after = ShowCards.Describe(brill, other, Caps("Brill-21GF", "BRL-StrongPass"), null);
            Assert.Equal("BRL-StrongPass", after.TheirSystem);
        }
    }
}
