using System.Text.Json;
using Abra.MatchControl;
using Microsoft.Extensions.Logging.Abstractions;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// Archiving takes a match off the page's main list. Only a match nothing more is to happen to may be
    /// archived, so the list never hides one that still offers Continue, Close or a void-board replay.
    /// </summary>
    public class ArchiveTests
    {
        private static readonly DateTime Started = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

        [Theory]
        [InlineData(MatchState.Finished, false, true, true)]
        [InlineData(MatchState.Failed, true, true, true)]          // closed
        [InlineData(MatchState.Cancelled, false, false, true)]     // removed from the queue, never started
        [InlineData(MatchState.Failed, false, true, false)]        // still offers Continue / Close
        [InlineData(MatchState.Interrupted, false, true, false)]
        [InlineData(MatchState.Cancelled, false, true, false)]     // stopped mid-match
        [InlineData(MatchState.Running, false, true, false)]
        [InlineData(MatchState.Queued, false, false, false)]
        public void Only_a_match_done_with_can_be_archived(MatchState state, bool closed, bool started, bool expected)
        {
            var job = new MatchJob { State = state, Closed = closed, StartedUtc = started ? Started : null };
            Assert.Equal(expected, MatchRunner.CanArchive(job));
        }

        [Fact]
        public void Archive_older_than_leaves_recent_open_and_void_matches()
        {
            var now = DateTime.UtcNow;
            var jobs = new List<MatchJob>
            {
                Job("old", MatchState.Finished, now.AddDays(-10)),
                Job("recent", MatchState.Finished, now.AddDays(-2)),
                Job("void", MatchState.Finished, now.AddDays(-10), v: 2),
                Job("failed", MatchState.Failed, now.AddDays(-10)),
                Job("closed", MatchState.Failed, now.AddDays(-10), closed: true),
            };
            using var dir = new TempDir();
            File.WriteAllText(Path.Combine(dir.Path, "jobs.json"), JsonSerializer.Serialize(jobs));
            var runner = new MatchRunner(new MatchRunnerOptions { DataDir = dir.Path }, NullLogger<MatchRunner>.Instance);

            Assert.Equal(2, runner.ArchiveOlderThan(7));
            var archived = runner.Snapshot().Where(j => j.Archived).Select(j => j.Id).OrderBy(x => x);
            Assert.Equal(new[] { "closed", "old" }, archived);

            Assert.NotNull(runner.SetArchived("failed", true));   // refused: it can still be continued
            Assert.Null(runner.SetArchived("old", false));
            Assert.False(runner.Snapshot().Single(j => j.Id == "old").Archived);
        }

        private static MatchJob Job(string id, MatchState state, DateTime ended, int v = 0, bool closed = false) => new()
        {
            Id = id, Folder = id, State = state, StartedUtc = ended.AddHours(-1), EndedUtc = ended,
            CreatedUtc = ended.AddHours(-2), Void = v, Closed = closed,
        };

        private sealed class TempDir : IDisposable
        {
            public string Path { get; } = Directory.CreateTempSubdirectory("mc-archive-").FullName;
            public void Dispose() { try { Directory.Delete(Path, recursive: true); } catch (IOException) { } }
        }
    }
}
