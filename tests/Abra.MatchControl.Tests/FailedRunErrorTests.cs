using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// The reason a run failed, shown on the match's row: SeatMatch's last error line, taken from its
    /// output as it runs or, for a job that failed before that was recorded, from run.log.
    /// </summary>
    public class FailedRunErrorTests
    {
        [Theory]
        [InlineData("Error: --resume: board 1 has a Open room that appears twice in /data/x.pbn.",
                    "Error: --resume: board 1 has a Open room that appears twice in /data/x.pbn.")]
        [InlineData("  Error: no such engine  ", "Error: no such engine")]
        [InlineData("Unhandled exception. System.IO.IOException: disk full", "Unhandled exception. System.IO.IOException: disk full")]
        public void Reads_an_error_line(string line, string expected)
        {
            Assert.Equal(expected, MatchRunner.ParseError(line));
        }

        [Theory]
        [InlineData("      3  5HX   by E  10 tricks    200    3S    by S   8 tricks    -50      +6     16-0")]
        [InlineData("  Errors in the bidding are reported below")]
        [InlineData("")]
        public void Other_lines_are_not_an_error(string line)
        {
            Assert.Null(MatchRunner.ParseError(line));
        }

        [Fact]
        public void The_log_gives_the_latest_runs_last_error()
        {
            var log = new[]
            {
                "Error: first run",
                "===== Continued (1) at 2026-11-22 17:24:15: carrying on from a.pbn =====",
                "Error: second run, early",
                "Error: second run, last",
            };
            Assert.Equal("Error: second run, last", MatchRunner.LastErrorInLog(log));
        }

        [Fact]
        public void An_error_of_an_earlier_run_is_not_the_latest_runs()
        {
            var log = new[] { "Error: first run", "===== Continued (1) at 2026-11-22 17:24:15: carrying on from a.pbn =====", "board 4 ..." };
            Assert.Null(MatchRunner.LastErrorInLog(log));
        }

        // 2026-12-07: BEN v WBridge5 finished with its one board void and no reason on the row.
        [Fact]
        public void A_void_board_gives_a_readable_reason()
        {
            string reason = "Board 1, Open room: HTTP 400 from http://ben:8085/bid?hand=Q9874.T96.7.AJ98&seat=N&theirSystem=WBridge5-Sayc"
                + " -- {\"error\":\"An error occurred: Unknown theirSystem 'WBRIDGE5-SAYC'. This server reads: BEN-21GF, WBridge5-21GF\"}";
            Assert.Equal("Void: Board 1, Open room: HTTP 400 from http://ben:8085/bid -- Unknown theirSystem 'WBRIDGE5-SAYC'. This server reads: BEN-21GF, WBridge5-21GF",
                MatchRunner.VoidSummary([reason]));
            Assert.EndsWith("(and 1 more void board -- see run.log)", MatchRunner.VoidSummary([reason, reason]));
        }
    }
}
