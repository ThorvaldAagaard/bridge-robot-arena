using System.Text.Json;
using Abra.MatchControl;
using Microsoft.Extensions.Logging.Abstractions;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// Replay plays an ended match again as a NEW match: the same engines, boards and settings, titled
    /// "Home v Away (rerun)", outside any event, with the original left as it was.
    /// </summary>
    public class ReplayTests
    {
        [Fact]
        public async Task Replay_copies_engines_boards_and_settings_into_a_new_single_match()
        {
            using var dir = new TempDir();
            var original = new MatchJob
            {
                Id = "orig", Folder = "orig", Home = "Brill", Away = "BEN", Boards = 16, First = 4711,
                Title = "Brill v BEN (requested by Ann)", Pace = 300, ParallelRooms = false, TimePerBoard = 90,
                Stream = true, LiveDd = true, MailOwners = true, State = MatchState.Finished,
                HomeImps = 20, AwayImps = 7, Played = 16, Total = 16,
                EventId = "evt", TournamentId = "t1", TournamentMatchId = "tm1",
            };
            var runner = Runner(dir, original);

            var (job, why) = await runner.ReplayAsync("orig");

            Assert.Null(why);
            Assert.NotNull(job);
            Assert.NotEqual("orig", job!.Id);
            Assert.Equal(MatchState.Queued, job.State);
            Assert.Equal(("Brill", "BEN", 16, 4711, (string?)null), (job.Home, job.Away, job.Boards, job.First, job.PbnName));
            Assert.Equal("Brill v BEN (rerun)", job.Title);
            Assert.Equal((300, false, 90, true, true, true), (job.Pace, job.ParallelRooms, job.TimePerBoard, job.Stream, job.LiveDd, job.MailOwners));
            Assert.Null(job.EventId);
            Assert.Null(job.TournamentId);
            Assert.Null(job.HomeImps);
            var kept = runner.Find("orig")!;
            Assert.Equal((MatchState.Finished, 20), (kept.State, kept.HomeImps));
        }

        [Fact]
        public async Task Replay_on_air_when_idle_plays_off_the_stream_and_may_take_the_live_page()
        {
            // Lia Invitational round 5, replayed for RoboBridge's author while another match held the live page (2026-12-11).
            using var dir = new TempDir();
            var runner = Runner(dir, new MatchJob
            {
                Id = "orig", Folder = "orig", Home = "RoboBridge", Away = "BBAZBridge", Boards = 16, First = 1,
                State = MatchState.Finished, Stream = false, Parallel = true, StreamFallback = false,
            });

            var (job, why) = await runner.ReplayAsync("orig", stream: true, onAir: true);

            Assert.Null(why);
            Assert.Equal((false, false, true), (job!.Stream, job.Parallel, job.StreamFallback));   // the quiet lane, on air when idle
            Assert.True(MatchRunner.OnAirCapable(job, "http://livehost:8098/"));
            Assert.False(MatchRunner.OnAirCapable(job, ""));   // no live host: nothing to go on
            var (plain, _) = await runner.ReplayAsync("orig");
            Assert.False(plain!.StreamFallback);
            Assert.False(MatchRunner.OnAirCapable(plain, "http://livehost:8098/"));
        }

        [Fact]
        public void A_streamed_match_is_never_on_air_capable()
            => Assert.False(MatchRunner.OnAirCapable(new MatchJob { Stream = true, StreamFallback = true }, "http://livehost:8098/"));

        [Fact]
        public async Task Replay_of_an_uploaded_file_copies_the_file_and_its_first_board()
        {
            using var dir = new TempDir();
            Directory.CreateDirectory(Path.Combine(dir.Path, "matches", "orig"));
            File.WriteAllText(Path.Combine(dir.Path, "matches", "orig", "boards.pbn"), "[Board \"1\"]\n[Deal \"N:...\"]\n");
            var runner = Runner(dir, new MatchJob
            {
                Id = "orig", Folder = "orig", Home = "Lia", Away = "BEN", Boards = 8, Start = 9, PbnName = "club.pbn",
                State = MatchState.Cancelled, Closed = true, Stream = true, Parallel = true,
            });

            var (job, why) = await runner.ReplayAsync("orig");

            Assert.Null(why);
            Assert.Equal(("club.pbn", 9, 8), (job!.PbnName, job.Start, job.Boards));
            Assert.False(job.Stream);   // a parallel match was not streamed
            Assert.Equal("[Board \"1\"]\n[Deal \"N:...\"]\n", File.ReadAllText(Path.Combine(dir.Path, "matches", job.Folder, "boards.pbn")));
        }

        // (A Running job cannot be set up this way: loading jobs.json marks it Interrupted, as after a restart.)
        [Fact]
        public async Task A_queued_match_is_not_replayed()
        {
            using var dir = new TempDir();
            var runner = Runner(dir, new MatchJob { Id = "orig", Folder = "orig", Home = "Brill", Away = "BEN", Boards = 4, State = MatchState.Queued });
            var (job, why) = await runner.ReplayAsync("orig");
            Assert.Null(job);
            Assert.NotNull(why);
            Assert.Single(runner.Snapshot());
        }

        private static MatchRunner Runner(TempDir dir, MatchJob job)
        {
            File.WriteAllText(Path.Combine(dir.Path, "jobs.json"), JsonSerializer.Serialize(new List<MatchJob> { job }));
            return new MatchRunner(new MatchRunnerOptions { DataDir = dir.Path }, NullLogger<MatchRunner>.Instance);
        }

        private sealed class TempDir : IDisposable
        {
            public string Path { get; } = Directory.CreateTempSubdirectory("mc-replay-").FullName;
            public void Dispose() { try { Directory.Delete(Path, recursive: true); } catch (IOException) { } }
        }
    }
}
