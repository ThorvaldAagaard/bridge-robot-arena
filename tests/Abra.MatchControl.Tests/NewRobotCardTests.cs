namespace Abra.MatchControl.Tests
{
    /// <summary>A robot the card tables do not know (TeamArguments.SharedNameOf).</summary>
    public class NewRobotCardTests
    {
        [Theory]
        [InlineData("My robot", "SAYC", "SAYC")]
        [InlineData("My robot", "Shark-Sayc", "Shark-Sayc")]
        [InlineData("My robot", "something else", "My robot")]
        [InlineData("WBridge5", "SAYC", "WBridge5-Sayc")]   // a known robot keeps its own card
        public void A_new_robot_plays_the_card_engines_json_gives_it(string name, string system, string card)
            => Assert.Equal(card, TeamArguments.SharedNameOf(new EngineDef { Name = name, Kind = "seatapi", System = system, Url = "http://x" }));
    }
}
