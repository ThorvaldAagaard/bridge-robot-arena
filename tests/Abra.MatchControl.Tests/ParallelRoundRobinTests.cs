using System.Text.Json;
using Abra.MatchControl;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// A round robin played in parallel (RoundRobinEvent.Parallel): its matches go to the pool, unstreamed, and a
    /// streamed event lets each of them go on the live page one at a time (MatchRunner.ToPool).
    /// </summary>
    public class ParallelRoundRobinTests
    {
        [Fact]
        public void A_streamed_parallel_event_puts_its_matches_in_the_pool_and_on_air_when_idle()
        {
            var job = new MatchJob { Stream = true };
            MatchRunner.ToPool(job, new RoundRobinEvent { Stream = true, Parallel = true });
            Assert.True(job.Parallel);
            Assert.False(job.Stream);
            Assert.True(MatchRunner.OnAirCapable(job, "http://live/"));
        }

        [Fact]
        public void A_match_taken_off_air_plays_the_rest_offline()
        {
            var job = new MatchJob { Stream = true };
            MatchRunner.ToPool(job, new RoundRobinEvent { Stream = true, Parallel = true });
            job.OffAir = true;   // a technical pause, or POST /api/matches/{id}/off-air
            Assert.False(MatchRunner.OnAirCapable(job, "http://live/"));
            var stored = JsonSerializer.Deserialize<MatchJob>(JsonSerializer.Serialize(job))!;
            Assert.True(stored.OffAir);   // kept across a restart of Match Control
            Assert.False(stored.VoidFailures);   // pausing on a failed board stays the default
        }

        [Fact]
        public void The_team_whose_robot_voids_a_board_loses_three_imps_per_board()
        {
            var job = new MatchJob { Home = "GIB", Away = "RaysBridgeGame" };
            Assert.Equal((0, 0), MatchRunner.VoidPenalty(job, 1));   // no team named: no penalty
            job.VoidPenaltyTeam = "GIB";
            Assert.Equal((0, 0), MatchRunner.VoidPenalty(job, 0));
            Assert.Equal((3, 0), MatchRunner.VoidPenalty(job, 1));
            job.VoidPenaltyTeam = "RaysBridgeGame";
            Assert.Equal((0, 6), MatchRunner.VoidPenalty(job, 2));
        }

        [Fact]
        public void An_unstreamed_parallel_event_never_goes_on_air()
        {
            var job = new MatchJob();
            MatchRunner.ToPool(job, new RoundRobinEvent { Stream = false, Parallel = true });
            Assert.True(job.Parallel);
            Assert.False(MatchRunner.OnAirCapable(job, "http://live/"));
        }

        [Fact]
        public void An_event_stored_before_the_flag_plays_one_match_after_another()
        {
            var evt = JsonSerializer.Deserialize<RoundRobinEvent>("""{"Id":"x","Title":"t","Stream":true}""")!;
            Assert.False(evt.Parallel);
        }
    }
}
