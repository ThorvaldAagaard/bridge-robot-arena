using Abra.MatchControl;
using Microsoft.Extensions.Logging.Abstractions;

namespace Abra.MatchControl.Tests
{
    /// <summary>MatchRunner.ApplyPlayMode: a queued tournament job follows the play mode the site gives its match.</summary>
    public class PlayModeFollowTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "matchcontrol-tests", Guid.NewGuid().ToString("N"));
        private readonly MatchRunner _runner;

        public PlayModeFollowTests()
        {
            _runner = new MatchRunner(new MatchRunnerOptions { DataDir = _dir }, NullLogger<MatchRunner>.Instance);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        }

        private MatchJob Queue(bool parallel) => _runner.EnqueueAsync(new MatchJob
        {
            Home = "Lia", Away = "BBA", Boards = 4, Stream = !parallel, Parallel = parallel, TournamentMatchId = "m1",
        }, null).GetAwaiter().GetResult();

        [Fact]
        public void A_queued_live_match_moves_to_the_pool_and_back()
        {
            var job = Queue(parallel: false);
            Assert.Equal(PlayModeChange.Moved, _runner.ApplyPlayMode(job.Id, "parallel"));
            var moved = _runner.Find(job.Id)!;
            Assert.True(moved.Parallel);
            Assert.False(moved.Stream);

            Assert.Equal(PlayModeChange.Moved, _runner.ApplyPlayMode(job.Id, "live"));
            moved = _runner.Find(job.Id)!;
            Assert.False(moved.Parallel);
            Assert.True(moved.Stream);
        }

        /// <summary>A match being started still says Queued: its lane is settled, so the site's mode comes too late.</summary>
        [Theory]
        [InlineData("live")]
        [InlineData("offline")]
        public void A_match_picked_up_to_play_keeps_its_lane(string mode)
        {
            var job = Queue(parallel: true);
            _runner.MarkPickedUp(job.Id);
            Assert.Equal(PlayModeChange.TooLate, _runner.ApplyPlayMode(job.Id, mode));
            var kept = _runner.Find(job.Id)!;
            Assert.True(kept.Parallel);
            Assert.False(kept.Stream);
            Assert.Equal(MatchState.Queued, kept.State);
        }

        [Fact]
        public void A_queued_match_is_postponed_and_put_back_at_its_place()
        {
            var first = Queue(parallel: false);
            var second = Queue(parallel: false);
            Assert.Null(_runner.SetPostponed(first.Id, true));
            var put = _runner.Snapshot().ToDictionary(j => j.Id);
            Assert.True(put[first.Id].Postponed);
            Assert.StartsWith("Postponed", put[first.Id].Waiting);
            Assert.Equal(MatchState.Queued, put[first.Id].State);
            Assert.Equal(0, put[second.Id].Ahead);

            Assert.Null(_runner.SetPostponed(first.Id, false));
            put = _runner.Snapshot().ToDictionary(j => j.Id);
            Assert.False(put[first.Id].Postponed);
            Assert.Null(put[first.Id].Waiting);
            Assert.Equal(1, put[second.Id].Ahead);
        }

        [Fact]
        public void Only_a_match_that_waits_can_be_postponed()
        {
            var starting = Queue(parallel: false);
            _runner.MarkPickedUp(starting.Id);
            Assert.NotNull(_runner.SetPostponed(starting.Id, true));
            var removed = Queue(parallel: false);
            Assert.Null(_runner.SetPostponed(removed.Id, true));
            Assert.True(_runner.Cancel(removed.Id));
            Assert.False(_runner.Find(removed.Id)!.Postponed);
            Assert.NotNull(_runner.SetPostponed(removed.Id, true));
            Assert.NotNull(_runner.SetPostponed("nosuch", true));
        }

        /// <summary>A match that holds the live page lets go of it without being stopped (2026-12-30).</summary>
        [Fact]
        public void A_playing_streamed_match_leaves_the_live_page_and_plays_on()
        {
            var job = new MatchJob { Id = "a", Home = "Lia", Away = "BBA", Boards = 4, Stream = true, StreamFallback = true, State = MatchState.Running };
            Assert.True(job.Watchable);
            Assert.True(MatchRunner.LeaveLane(job));
            Assert.Equal(MatchState.Running, job.State);
            Assert.False(job.Stream);
            Assert.True(job.Parallel);
            Assert.False(job.Watchable);
            Assert.False(MatchRunner.LeaveLane(job));
            Assert.False(MatchRunner.LeaveLane(new MatchJob { Stream = true, State = MatchState.Queued }));
            Assert.False(MatchRunner.OnAirCapable(job, "http://live/"));   // and it does not come back
        }

        [Fact]
        public void The_same_mode_changes_nothing()
        {
            var job = Queue(parallel: true);
            Assert.Equal(PlayModeChange.Unchanged, _runner.ApplyPlayMode(job.Id, "parallel"));
        }

        [Fact]
        public void Offline_takes_a_never_started_match_off_the_queue()
        {
            var job = Queue(parallel: false);
            Assert.Equal(PlayModeChange.Withdrawn, _runner.ApplyPlayMode(job.Id, "offline"));
            var gone = _runner.Find(job.Id)!;
            Assert.Equal(MatchState.Cancelled, gone.State);
            Assert.True(gone.Closed);
            Assert.True(gone.TournamentWithdrawn);
        }

        [Fact]
        public void A_continued_match_is_not_made_offline()
        {
            // It has boards played here already; the site's row is set back instead.
            var job = Queue(parallel: false);
            _runner.MarkTournament(job.Id, j => j.StartedUtc = DateTime.UtcNow);
            Assert.Equal(PlayModeChange.TooLate, _runner.ApplyPlayMode(job.Id, "offline"));
            Assert.Equal(MatchState.Queued, _runner.Find(job.Id)!.State);
        }

        [Fact]
        public void A_finished_match_continues_only_to_replay_void_boards()
        {
            // A knockout match finished with void boards is held until those are replayed.
            var job = Queue(parallel: false);
            File.WriteAllText(Path.Combine(_runner.FolderOf(job), "match.pbn"), "[Board \"1\"]");
            _runner.MarkTournament(job.Id, j => { j.State = MatchState.Finished; j.StartedUtc = DateTime.UtcNow; j.Pbn = "match.pbn"; j.Void = 0; });
            Assert.NotNull(_runner.Continue(job.Id));

            _runner.MarkTournament(job.Id, j => j.Void = 2);
            Assert.Null(_runner.Continue(job.Id));
            var again = _runner.Find(job.Id)!;
            Assert.Equal(MatchState.Queued, again.State);
            Assert.Equal("match.pbn", again.ResumeFrom);
        }

        [Fact]
        public void A_match_no_longer_queued_keeps_its_mode()
        {
            var job = Queue(parallel: false);
            _runner.Cancel(job.Id);
            Assert.Equal(PlayModeChange.TooLate, _runner.ApplyPlayMode(job.Id, "parallel"));
        }
    }
}
