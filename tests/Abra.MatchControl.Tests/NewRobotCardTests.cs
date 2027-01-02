namespace Abra.MatchControl.Tests
{
    /// <summary>The card of a robot whose server does not say what it plays (TeamArguments.SharedNameOf).</summary>
    public class NewRobotCardTests
    {
        [Theory]
        [InlineData("My robot", "SAYC", "SAYC")]
        [InlineData("My robot", "Shark-Sayc", "Shark-Sayc")]
        [InlineData("My robot", "My system", "My system")]
        [InlineData("My robot", "BBOGib", "GIB-BBO")]          // the Brill system that reads its calls
        [InlineData("WBridge5", "SAYC", "SAYC")]   // a robot is not known by its name
        public void A_new_robot_plays_the_card_engines_json_gives_it(string name, string system, string card)
            => Assert.Equal(card, TeamArguments.SharedNameOf(new EngineDef { Name = name, Kind = "seatapi", System = system, Url = "http://x" }));
    }
}
