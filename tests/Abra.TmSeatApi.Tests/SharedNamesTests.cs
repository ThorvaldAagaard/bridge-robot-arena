namespace Abra.TmSeatApi.Tests
{
    public class SharedNamesTests
    {
        /// <summary>GIB 6.2 signals count only; the robots that bid by the card GIB-BBO do not, so the card is not that robot.</summary>
        [Theory]
        [InlineData("GIB-BBO", "GIB-BBO")]
        [InlineData("gib-bbo", "GIB-BBO")]
        [InlineData("21GF-GIB", "GIB-BBO")]      // its old name
        [InlineData("Brill-21GF", "Brill")]
        [InlineData("BBA-21GF", "BBA")]
        [InlineData("NoSuchCard", null)]
        public void A_card_is_read_as_the_robot_that_plays_it(string card, string? robot) => Assert.Equal(robot, SharedNames.RobotForName(card));

        [Fact]
        public void The_robot_GIB_keeps_its_name() => Assert.Equal("GIB", SharedNames.RobotOf("GIB"));
    }
}
