using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>The answers, card-matches.json in the data folder, and what is set for one robot's cards.</summary>
    public sealed class CardMatchesTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("abra-matches-").FullName;
        public void Dispose() => Directory.Delete(_dir, true);

        [Fact]
        public void An_answer_is_kept_changed_and_forgotten()
        {
            Assert.Empty(CardMatches.Load(_dir).All);
            CardMatches.Save(_dir, "BEN", "New-21GF", "GIB-BBO");
            CardMatches.Save(_dir, "Lia", "New-21GF", "");
            Assert.Equal("GIB-BBO", CardMatches.Load(_dir).Answer("ben", "new-21gf"));
            Assert.Equal("", CardMatches.Load(_dir).Answer("Lia", "New-21GF"));
            Assert.Null(CardMatches.Load(_dir).Answer("Sid", "New-21GF"));
            CardMatches.Save(_dir, "BEN", "New-21GF", "21GF");
            Assert.Equal("21GF", CardMatches.Load(_dir).Answer("BEN", "New-21GF"));
            CardMatches.Save(_dir, "BEN", "New-21GF", null);
            CardMatches.Save(_dir, "Lia", "New-21GF", null);
            Assert.Empty(CardMatches.Load(_dir).All);
        }

        [Fact]
        public void A_card_is_the_same_under_its_old_name()
        {
            CardMatches.Save(_dir, "BEN", "21GF-GIB", "GIB-21GF");
            Assert.Equal("GIB-21GF", CardMatches.Load(_dir).Answer("BEN", "GIB-BBO"));
        }

        [Fact]
        public void It_can_be_written_by_hand_and_a_mistake_is_named()
        {
            File.WriteAllText(CardMatches.PathFor(_dir), "// mine\n{ \"New\": { \"BEN\": \"SAYC\", \"Lia\": null, }, }");
            Assert.Equal(new[] { ("New", "BEN", "SAYC"), ("New", "Lia", "") }, CardMatches.Load(_dir).All);
            File.WriteAllText(CardMatches.PathFor(_dir), "{ \"New\": { \"BEN\" ");
            Assert.Contains("card-matches.json", Assert.Throws<InvalidOperationException>(() => CardMatches.Load(_dir)).Message);
        }

        [Fact]
        public void What_is_set_for_a_robot_goes_before_what_its_server_says()
        {
            File.WriteAllText(Path.Combine(_dir, "engines.json"), "[]");
            EngineEdits.Update(_dir, e => e.Added.Add(new AddedRobot("New", "SAYC", "http://h")));
            EngineEdits.Update(_dir, e => e.Cards["New"] = new RobotCards("New-Two", "New", RobotCards.ReadParams("ourCarding=STANDARD scoring=IMP")));
            var robot = Assert.Single(EngineCatalog.Load(_dir));
            Assert.Equal(("New-Two", "New", "STANDARD"), (TeamArguments.SharedNameOf(robot), robot.ToldAs, robot.Params!["ourCarding"]));
            Assert.Contains("--home-card-chosen", TeamArguments.For("home", robot, robot));   // the server's own preference does not replace it
            EngineEdits.Update(_dir, e => e.Cards["New"] = new RobotCards());
            Assert.Equal("SAYC", TeamArguments.SharedNameOf(Assert.Single(EngineCatalog.Load(_dir))));
        }

        [Theory]
        [InlineData("ourCarding")]
        [InlineData("=x")]
        public void Parameters_are_written_as_name_equals_value(string typed) => Assert.Throws<ArgumentException>(() => RobotCards.ReadParams(typed));
    }
}
