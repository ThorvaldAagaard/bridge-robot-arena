using System.Text.Json.Nodes;
using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// The robot round robin's format on the site: every round-robin round on the same boards
    /// (<c>robot_teams.same_deals</c>, <see cref="TournamentDeals.DealSet"/>) and no knockout (<c>qualifiers</c> 0,
    /// <see cref="Knockout.IsRoundRobinOnly"/>).
    /// </summary>
    public class RoundRobinOnlyTests
    {
        private static JsonObject Settings(string json) => JsonNode.Parse(json)!.AsObject();

        [Fact]
        public void Same_deals_plays_set_1_in_every_round_robin_round_but_not_in_the_knockout()
        {
            var same = Settings("""{"deals":"bigdeal","same_deals":true}""");
            Assert.Equal(1, TournamentDeals.DealSet(same, 1, "round_robin"));
            Assert.Equal(1, TournamentDeals.DealSet(same, 7, "round_robin"));
            Assert.Equal(1, TournamentDeals.DealSet(same, 7, null));
            Assert.Equal(18, TournamentDeals.DealSet(same, 18, "quarterfinal"));
        }

        [Fact]
        public void Without_same_deals_each_round_plays_its_own_set()
        {
            Assert.Equal(7, TournamentDeals.DealSet(Settings("""{"deals":"bigdeal"}"""), 7, "round_robin"));
            Assert.Equal(7, TournamentDeals.DealSet(Settings("""{"same_deals":false}"""), 7, "round_robin"));
            Assert.Equal(7, TournamentDeals.DealSet(null, 7, "round_robin"));
        }

        [Fact]
        public void Qualifiers_0_is_a_round_robin_only_and_a_missing_setting_is_not()
        {
            Assert.True(Knockout.IsRoundRobinOnly(Settings("""{"qualifiers":0}""")));
            Assert.False(Knockout.IsRoundRobinOnly(Settings("""{"qualifiers":8}""")));
            Assert.False(Knockout.IsRoundRobinOnly(Settings("""{}""")));
            Assert.False(Knockout.IsRoundRobinOnly(null));
        }
    }
}
