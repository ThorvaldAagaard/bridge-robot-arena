using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// Which build an engine played (MatchJob.EngineVersions, 2026-12-03): read from the answers the engines
    /// really give on GET /, one entry per distinct build.
    /// </summary>
    public class EngineVersionsTests
    {
        [Theory]
        [InlineData("{\"engine\":\"BBA ZBridge\",\"version\":\"1.0.0\",\"build\":\"0.00.8744\"}", "1.0.0 (0.00.8744)")]
        [InlineData("{\"version\":\"2.0.0\",\"checkpoints\":{\"bid\":\"creole_bid_rl2_s4500\"}}", "2.0.0")]
        [InlineData("{\"name\":\"WBridge5\",\"version\":\"5.12\"}", "5.12")]
        [InlineData("{\"git_describe\":\"v0.4.1-5-gaf78331\",\"rbb_version\":\"0.19.0\"}", "v0.4.1-5-gaf78331")]   // Rusty
        [InlineData("{\"default_model\":\"PidginV4\"}", "PidginV4")]   // no version: the model
        [InlineData("{\"default_model\":\"Creole\",\"version\":\"2.0.0\"}", "2.0.0")]
        [InlineData("{\"version\":\"0.00.8744 (2026-11-16)\",\"build\":\"0.00.8744\"}", "0.00.8744 (2026-11-16)")]  // build already in it
        public void Reads_the_version_an_engine_reports(string body, string expected)
            => Assert.Equal(expected, EngineVersions.Read(body));

        [Theory]
        [InlineData("{\"status\":\"ok\",\"engine\":\"BBO Ben\"}")]   // no version at all
        [InlineData("{\"version\":\"\"}")]
        [InlineData("<html>not json</html>")]
        [InlineData("[1,2]")]
        public void Nothing_usable_reads_as_null(string body) => Assert.Null(EngineVersions.Read(body));

        [Fact]
        public void One_entry_per_distinct_build_in_the_order_they_played()
        {
            var job = new MatchJob { Home = "BBAZBridge", Away = "Creole" };
            Assert.True(EngineVersions.Add(job, "BBAZBridge", "1.0.0 (0.00.8744)"));
            Assert.False(EngineVersions.Add(job, "BBAZBridge", "1.0.0 (0.00.8744)"));   // same build at the end: nothing new
            Assert.False(EngineVersions.Add(job, "Creole", null));                      // reported nothing
            Assert.True(EngineVersions.Add(job, "BBAZBridge", "1.0.0 (0.00.8790)"));   // updated while paused
            Assert.Equal(new[] { "1.0.0 (0.00.8744)", "1.0.0 (0.00.8790)" }, job.EngineVersions!["BBAZBridge"]);
            Assert.False(job.EngineVersions.ContainsKey("Creole"));
        }
    }
}
