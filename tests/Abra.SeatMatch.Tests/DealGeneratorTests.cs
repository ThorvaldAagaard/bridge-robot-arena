using Abra.Pbn;
using Abra.SeatMatch;

namespace Abra.SeatMatch.Tests
{
    public class DealGeneratorTests
    {
        [Theory]
        [InlineData(1)]
        [InlineData(12345)]
        public void A_numbered_board_is_52_different_cards_and_always_the_same(int number)
        {
            string Deal() => new PbnDeal(DealGenerator.GenerateHands(number), PbnPlayer.N).ToPbnDealString();
            Assert.Equal(Deal(), Deal());
            foreach (var suit in Enumerable.Range(0, 4))
                Assert.Equal("23456789AJKQT", string.Concat(Deal()[2..].Split(' ').SelectMany(h => h.Split('.')[suit]).OrderBy(c => c)));
        }

        [Fact]
        public void Board_16_is_West_with_East_West_vulnerable()
        {
            Assert.Equal(PbnPlayer.W, BoardRotation.GetDealerForBoard(16));
            Assert.Equal(PbnVulnerability.EW, BoardRotation.GetVulnerabilityForBoard(16));
        }
    }
}
