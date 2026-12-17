using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>A robot's owner, written on its card on the page Robots.</summary>
    public class RobotOwnerTests
    {
        [Theory]
        [InlineData("Anna <anna@example.org>", "Anna", "anna@example.org")]
        [InlineData("\"Anna B.\" < anna@example.org >", "Anna B.", "anna@example.org")]
        [InlineData("anna@example.org", "", "anna@example.org")]
        [InlineData("anna@example.org; bo@example.org", "", "anna@example.org, bo@example.org")]
        [InlineData("The team <anna@example.org, bo@example.org>", "The team", "anna@example.org, bo@example.org")]
        [InlineData("Anna", "Anna", "")]
        [InlineData("  ", "", "")]
        public void An_owner_is_read_as_typed(string typed, string name, string email)
        {
            var owner = RobotOwner.Parse(typed);
            Assert.Equal((name, email), (owner.Name, owner.Email));
            Assert.Equal(owner, RobotOwner.Parse(owner.ToString()));   // what the page shows can be saved again
        }

        [Theory]
        [InlineData("anna@example")]
        [InlineData("Anna <anna>")]
        [InlineData("Anna anna@example.org")]
        [InlineData("Anna <anna@example.org> <x@example.org>")]
        [InlineData("a@b.org,c@b.org,d@b.org,e@b.org,f@b.org,g@b.org")]
        public void What_is_not_an_address_is_refused(string typed)
            => Assert.Throws<ArgumentException>(() => RobotOwner.Parse(typed));

        [Fact]
        public void An_owner_is_kept_for_an_added_robot_and_for_one_in_engines_json_and_goes_with_the_robot()
        {
            string dir = Directory.CreateTempSubdirectory("abra-owner").FullName;
            try
            {
                File.WriteAllText(Path.Combine(dir, "engines.json"), """[ { "name": "Mine", "kind": "seatapi", "system": "SAYC", "url": "http://h:1", "owner": "Old", "ownerEmail": "old@example.org" } ]""");
                EngineEdits.Update(dir, e => e.Added.Add(new AddedRobot("Creole", "GIB-BBO", "http://h:2")));
                EngineDef Robot(string name) => EngineCatalog.Load(dir).Single(e => e.Name == name);
                Assert.Null(Robot("Creole").OwnerEmail);
                Assert.Equal("old@example.org", Robot("Mine").OwnerEmail);

                EngineEdits.Update(dir, e => { e.Owners["Creole"] = RobotOwner.Parse("Anna <anna@example.org>"); e.Owners["Mine"] = RobotOwner.Parse(""); });
                Assert.Equal(("Anna", "anna@example.org"), (Robot("Creole").Owner, Robot("Creole").OwnerEmail));
                Assert.Null(Robot("Mine").OwnerEmail);   // emptied on the page

                EngineEdits.Update(dir, e => { e.RemoveAdded("Creole"); e.Added.Add(new AddedRobot("Creole", "GIB-BBO", "http://h:3")); });
                Assert.Null(Robot("Creole").OwnerEmail);
            }
            finally { Directory.Delete(dir, recursive: true); }
        }
    }
}
