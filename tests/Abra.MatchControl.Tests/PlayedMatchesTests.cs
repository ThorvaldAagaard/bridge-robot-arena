namespace Abra.MatchControl.Tests
{
    /// <summary>A match shown from a file (PlayedMatches.cs): which links are fetched, and that its teams are not taken for robots.</summary>
    public class PlayedMatchesTests
    {
        private const string File = "https://www.bridgebase.com/tools/vugraph_linfetch.php?id=12345";

        [Theory]
        [InlineData("12345")]
        [InlineData(" https://www.bridgebase.com/tools/vugraph_linfetch.php?id=12345 ")]
        [InlineData("https://www.bridgebase.com/tools/handviewer.html?linurl=https://www.bridgebase.com/tools/vugraph_linfetch.php?id=12345")]
        [InlineData("http://bridgebase.com/tools/handviewer.html?linurl=https%3A%2F%2Fwww.bridgebase.com%2Ftools%2Fvugraph_linfetch.php%3Fid%3D12345")]
        public void Finds_the_file_behind_a_BBO_link(string link) => Assert.Equal(File, PlayedMatches.BboFile(link));

        [Theory]
        [InlineData("")]
        [InlineData("https://example.org/tools/vugraph_linfetch.php?id=12345")]
        [InlineData("https://www.bridgebase.com.example.org/tools/vugraph_linfetch.php?id=12345")]
        [InlineData("http://192.168.1.20/vugraph_linfetch.php?id=1")]
        [InlineData("https://www.bridgebase.com/myhands/index.php")]
        [InlineData("file:///etc/passwd")]
        public void Nothing_else_is_fetched(string link) => Assert.Null(PlayedMatches.BboFile(link));

        [Fact]
        public void A_team_called_like_a_robot_does_not_use_the_robot()
        {
            var engines = new[] { new EngineDef { Name = "BEN", Kind = "seatapi", Url = "http://ben:8085", MaxMatches = 1, Hours = "closed" } };
            var playing = new MatchJob { Home = "BEN", Away = "Lia", State = MatchState.Running };
            var shown = new MatchJob { Home = "BEN", Away = "Lia", Recorded = true };
            Assert.True(MatchRunner.EnginesFree(shown, new[] { playing }, engines));
            Assert.True(MatchRunner.EnginesFree(playing, new[] { shown }, engines));
            Assert.Null(MatchRunner.ClosedEngines(shown, engines, DateTime.UtcNow));
            Assert.Null(MatchRunner.DownEngines(shown, _ => "down"));
            Assert.Equal(0, MatchRunner.MatchLoad(shown, engines));
        }

        [Fact]
        public void It_is_never_shared()
            => Assert.False(MatchSharing.Due(new MatchJob { State = MatchState.Finished, Played = 8, Recorded = true }, new()));
    }
}
