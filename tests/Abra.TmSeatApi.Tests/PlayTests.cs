using Abra.Pbn;

namespace Abra.TmSeatApi.Tests
{
    public class PlayTests
    {
        [Theory]
        [InlineData("1H--2H--4H------", "N", "N", false)]    // North named hearts first
        [InlineData("--1S--4SDb------", "N", "E", true)]
        [InlineData("1CDbRd1N------", "S", "E", false)]      // the double was of an earlier bid
        public void Declarer_is_the_first_of_the_side_to_name_the_strain(string ctx, string dealer, string declarer, bool doubled)
        {
            var contract = Play.ContractOf(Play.ParseContext(ctx), PbnVulnerability.None, Enum.Parse<PbnPlayer>(dealer))!;
            Assert.Equal((Enum.Parse<PbnPlayer>(declarer), doubled), (contract.Declarer, contract.IsDoubled));
        }

        [Fact]
        public void An_auction_that_is_not_over_has_no_contract()
        {
            Assert.Null(Play.ContractOf(Play.ParseContext("1H----"), PbnVulnerability.None, PbnPlayer.N));
            Assert.True(Play.IsPassedOut(Play.ParseContext("--------")));
        }

        [Fact]
        public void A_ruff_wins_the_trick_and_leads_to_the_next()
        {
            var contract = Play.ContractOf(Play.ParseContext("4S------"), PbnVulnerability.None, PbnPlayer.N)!;
            var played = Play.ParsePlayed("HAH2S2H3");
            var seats = Play.SeatsOf(played, contract);
            Assert.Equal([PbnPlayer.E, PbnPlayer.S, PbnPlayer.W, PbnPlayer.N], seats);
            Assert.Equal(PbnPlayer.W, Play.NextToPlay(played, seats, contract));
        }

        [Theory]
        [InlineData("1")]
        [InlineData("8N")]
        public void An_unreadable_auction_is_refused(string ctx) => Assert.Throws<ArgumentException>(() => Play.ParseContext(ctx));
    }
}
