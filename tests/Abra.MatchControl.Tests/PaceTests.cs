using System.Text.Json;
using Abra.MatchControl;
using Microsoft.Extensions.Logging.Abstractions;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// The pace is changed on a queued or running match (the Pace button, <c>POST /api/matches/{id}/pace</c>) and kept on
    /// the job, so Continue and Replay play it too. A running match's <c>pace</c> file is what SeatMatch re-reads.
    /// </summary>
    public class PaceTests
    {
        [Fact]
        public void A_queued_match_takes_the_new_pace_clamped_to_10000()
        {
            using var dir = new TempDir();
            var runner = Runner(dir, new MatchJob { Id = "q", Folder = "q", Home = "Brill", Away = "BEN", Boards = 4, Pace = 800, State = MatchState.Queued });

            Assert.True(runner.SetPace("q", 1500));
            Assert.Equal(1500, runner.Find("q")!.Pace);
            Assert.True(runner.SetPace("q", 99999));
            Assert.Equal(10000, runner.Find("q")!.Pace);
            // Not running: no pace file is written (the run writes it from the job when it starts).
            Assert.False(File.Exists(Path.Combine(dir.Path, "matches", "q", "pace")));
        }

        [Fact]
        public void An_ended_or_unknown_match_is_refused()
        {
            using var dir = new TempDir();
            var runner = Runner(dir, new MatchJob { Id = "f", Folder = "f", Home = "Brill", Away = "BEN", Boards = 4, Pace = 800, State = MatchState.Finished });

            Assert.False(runner.SetPace("f", 300));
            Assert.Equal(800, runner.Find("f")!.Pace);
            Assert.False(runner.SetPace("nope", 300));
        }

        private static MatchRunner Runner(TempDir dir, MatchJob job)
        {
            File.WriteAllText(Path.Combine(dir.Path, "jobs.json"), JsonSerializer.Serialize(new List<MatchJob> { job }));
            return new MatchRunner(new MatchRunnerOptions { DataDir = dir.Path }, NullLogger<MatchRunner>.Instance);
        }

        private sealed class TempDir : IDisposable
        {
            public string Path { get; } = Directory.CreateTempSubdirectory("mc-pace-").FullName;
            public void Dispose() { try { Directory.Delete(Path, recursive: true); } catch (IOException) { } }
        }
    }
}
