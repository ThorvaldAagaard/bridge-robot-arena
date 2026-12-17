using System.IO.Compression;
using System.Text.Json;
using Abra.MatchControl;
using Microsoft.Extensions.Logging.Abstractions;

namespace Abra.MatchControl.Tests
{
    /// <summary>
    /// A finished match is filed as a BrillTM_ report: the name and the match.pbn entry ProcessRobotReports files,
    /// the run folder's own files, and both teams' logs with a README saying what each one got.
    /// </summary>
    public class MatchReportsTests
    {
        [Fact]
        public async Task Report_holds_the_pbn_the_run_files_and_both_teams_logs()
        {
            using var dir = new TempDir();
            var ended = DateTime.UtcNow.AddMinutes(-5);
            var job = new MatchJob
            {
                Id = "abc123", Folder = "run", Home = "Brill", Away = "WBridge5", State = MatchState.Finished,
                CreatedUtc = ended.AddHours(-2), StartedUtc = ended.AddHours(-1), EndedUtc = ended, Played = 2,
                Pbn = "Brill-vs-WBridge5.pbn", Analysis = AnalysisState.Done,
            };
            File.WriteAllText(Path.Combine(dir.Path, "jobs.json"), JsonSerializer.Serialize(new[] { job }));
            string run = Path.Combine(dir.Path, "matches", "run");
            Directory.CreateDirectory(Path.Combine(run, "Brill-vs-WBridge5_logs", "N"));
            File.WriteAllText(Path.Combine(run, "Brill-vs-WBridge5.pbn"), "% PBN 2.1\n[Board \"1\"]\n");
            File.WriteAllText(Path.Combine(run, "run.log"), "console");
            File.WriteAllText(Path.Combine(run, "pace"), "0");
            File.WriteAllText(Path.Combine(run, "Brill-vs-WBridge5.zip"), "package");
            File.WriteAllText(Path.Combine(run, "Brill-vs-WBridge5_logs", "N", "board1.log"), "decision");
            // WBridge5's trace: one line inside the match's span, one before it.
            string trace = Path.Combine(dir.Path, "robotlogs", "rr-wb5-open");
            Directory.CreateDirectory(trace);
            var inside = ended.AddMinutes(-30);
            File.WriteAllText(Path.Combine(trace, $"Trace-{inside:yyyy-MM-dd}.txt"),
                $"{ended.AddHours(-3):o} board 0 before\n{inside:o} board 1 N bid -> 1S (5 ms)\n");
            File.WriteAllText(Path.Combine(dir.Path, "engines.json"), JsonSerializer.Serialize(new object[]
            {
                new { name = "Brill", kind = "brill", url = "http://brill-service:5200" },
                new { name = "WBridge5", kind = "seatapi", system = "WBridge5", url = "http://192.168.1.20:18613",
                      logDirs = new[] { trace, Path.Combine(dir.Path, "robotlogs", "rr-wb5-closed") } },
            }));

            var options = new MatchRunnerOptions { DataDir = dir.Path };
            var runner = new MatchRunner(options, NullLogger<MatchRunner>.Instance);
            var logs = new EngineLogs(new DockerLogs(), NullLogger<EngineLogs>.Instance);
            var reports = new MatchReports(runner, options, logs, NullLogger<MatchReports>.Instance);

            var (name, why) = await reports.FileAsync(runner.Find("abc123")!, CancellationToken.None);

            Assert.Null(why);
            Assert.Matches(@"^BrillTM_Brill_versus_WBridge5_mcabc123_\d{4}-\d\d-\d\d_\d\d-\d\d-\d\d_\d{8}_\d{6}\.zip$", name);
            using var zip = ZipFile.OpenRead(Path.Combine(reports.Dir, name!));
            var entries = zip.Entries.Select(e => e.FullName).ToHashSet();
            Assert.Contains("match.pbn", entries);
            Assert.Contains("match/run.log", entries);
            Assert.DoesNotContain("match/pace", entries);
            Assert.DoesNotContain("match/Brill-vs-WBridge5.zip", entries);
            Assert.Contains("logs/Brill/Brill-vs-WBridge5_logs/N/board1.log", entries);
            Assert.Contains("logs/WBridge5/rr-wb5-open-trace.txt", entries);
            using (var r = new StreamReader(zip.GetEntry("logs/WBridge5/rr-wb5-open-trace.txt")!.Open()))
            {
                string text = r.ReadToEnd();
                Assert.Contains("board 1 N bid", text);
                Assert.DoesNotContain("before", text);
            }
            using (var r = new StreamReader(zip.GetEntry("logs/README.txt")!.Open()))
            {
                string readme = r.ReadToEnd();
                Assert.Contains("Brill: every decision log", readme);
                Assert.Contains("WBridge5: the trace", readme);
            }
        }

        [Fact]
        public async Task A_match_not_finished_is_not_filed()
        {
            using var dir = new TempDir();
            var job = new MatchJob { Id = "run1", Folder = "run1", Home = "Brill", Away = "BEN", State = MatchState.Running, StartedUtc = DateTime.UtcNow };
            File.WriteAllText(Path.Combine(dir.Path, "jobs.json"), JsonSerializer.Serialize(new[] { job }));
            var options = new MatchRunnerOptions { DataDir = dir.Path };
            var runner = new MatchRunner(options, NullLogger<MatchRunner>.Instance);
            var reports = new MatchReports(runner, options, new EngineLogs(new DockerLogs(), NullLogger<EngineLogs>.Instance), NullLogger<MatchReports>.Instance);

            var (name, why) = await reports.FileAsync(runner.Find("run1")!, CancellationToken.None);

            Assert.Null(name);
            Assert.NotNull(why);
            Assert.Empty(reports.List());
        }

        private sealed class TempDir : IDisposable
        {
            public string Path { get; } = Directory.CreateTempSubdirectory("mc-report-").FullName;
            public void Dispose() { try { Directory.Delete(Path, recursive: true); } catch (IOException) { } }
        }
    }
}
