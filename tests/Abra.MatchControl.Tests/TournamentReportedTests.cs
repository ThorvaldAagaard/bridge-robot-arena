using System.Text.Json;
using Xunit;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// MatchJob.TournamentReported: a tournament match's result is reported once per RUN. A Continue is a new run.
    /// BBAZBridge v Meadowlark (2026-11-30) went all-void, was marked done, and the Continue that played all 8
    /// boards never reached the site.
    /// </summary>
    public class TournamentReportedTests
    {
        [Fact]
        public void Done_on_this_run_is_reported()
            => Assert.True(new MatchJob { TournamentDone = true, TournamentDoneRun = 1, Continued = 1 }.TournamentReported);

        [Fact]
        public void A_continued_run_is_reported_afresh()
            => Assert.False(new MatchJob { TournamentDone = true, TournamentDoneRun = 0, Continued = 1 }.TournamentReported);

        [Fact]
        public void A_job_marked_before_the_run_was_recorded_means_run_zero()
        {
            Assert.True(new MatchJob { TournamentDone = true, Continued = 0 }.TournamentReported);
            // The stuck job of 2026-11-30: done (no run recorded), continued once -> reported again.
            Assert.False(new MatchJob { TournamentDone = true, Continued = 1 }.TournamentReported);
        }

        [Fact]
        public void Not_done_is_not_reported()
            => Assert.False(new MatchJob { TournamentDone = false, Continued = 0 }.TournamentReported);

        [Fact]
        public void The_computed_flag_is_not_stored_in_jobs_json()
        {
            string json = JsonSerializer.Serialize(new MatchJob { TournamentDone = true, TournamentDoneRun = 2, Continued = 2 });
            Assert.DoesNotContain("TournamentReported", json);
            Assert.Contains("TournamentDoneRun", json);
        }
    }
}
