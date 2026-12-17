using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// SeatMatch's --report-live line, which MatchRunner keeps as the running score of a teams tournament match.
    /// </summary>
    public class LiveScoreTests
    {
        [Fact]
        public void Reads_the_live_line()
        {
            Assert.Equal(new LiveScore(12, 5, 9, 16, 1), MatchRunner.ParseLive("  LIVE 12 - 5 over 9 of 16 boards, 1 void"));
        }

        [Fact]
        public void A_long_match_reads_the_same()
        {
            Assert.Equal(new LiveScore(1043, 987, 412, 700, 0), MatchRunner.ParseLive("  LIVE 1043 - 987 over 412 of 700 boards, 0 void"));
        }

        [Theory]
        [InlineData("  RESULT  Brill 25 - 19 BBA   (Brill by 6)   over 4 of 4 boards")]
        [InlineData("      3  4S    by N  10 tricks    420  4S    by N  10 tricks    420     -     12-5     61.2s  3/16  eta 13m")]
        [InlineData("")]
        public void Other_lines_are_not_a_live_score(string line)
        {
            Assert.Null(MatchRunner.ParseLive(line));
        }
    }
}
