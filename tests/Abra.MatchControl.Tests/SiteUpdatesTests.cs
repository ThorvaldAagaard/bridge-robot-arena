using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace Abra.MatchControl.Tests
{
    /// <summary>What a tournament site is told (SiteUpdates.cs).</summary>
    public sealed class SiteUpdatesTests : IDisposable
    {
        private sealed class Site : HttpMessageHandler
        {
            public HttpStatusCode Answer = HttpStatusCode.OK;
            public readonly List<JsonElement> Got = new();
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Assert.Equal("Bearer secret", request.Headers.Authorization!.ToString());
                if (Answer == 0) throw new HttpRequestException("down");
                using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                Got.Add(doc.RootElement.Clone());
                return new HttpResponseMessage(Answer);
            }
        }

        private readonly string _dir = Directory.CreateTempSubdirectory("abra-site-").FullName;
        private readonly Site _site = new();
        private readonly List<MatchJob> _jobs = new();
        private List<SiteRobot> _robots = new();
        public void Dispose() => Directory.Delete(_dir, true);

        private SiteUpdates New() => new("http://localhost/updates", "secret", _dir, () => _jobs, _ => Task.FromResult(_robots), NullLogger.Instance, _site);

        [Fact]
        public async Task Each_change_of_the_sites_own_matches_is_told_once()
        {
            var updates = New();
            var job = new MatchJob { Id = "m1", Reference = "cup-7", Home = "A", Away = "B", Boards = 16 };
            _jobs.AddRange([job, new MatchJob { Id = "m2", Home = "A", Away = "B" }]);   // the second is the operator's own
            await updates.SendDueAsync(default);
            await updates.SendDueAsync(default);
            var first = Assert.Single(_site.Got);
            Assert.Equal(("match", "cup-7", "Queued", 16), (first.GetProperty("type").GetString(), Match(first, "reference").GetString(), Match(first, "state").GetString(), Match(first, "total").GetInt32()));

            (job.State, job.Live) = (MatchState.Running, new LiveScore(12, 5, 3, 16, 1));
            await updates.SendDueAsync(default);
            Assert.Equal((12, 5, 3, 1), (Match(_site.Got[1], "homeImps").GetInt32(), Match(_site.Got[1], "awayImps").GetInt32(), Match(_site.Got[1], "played").GetInt32(), Match(_site.Got[1], "void").GetInt32()));

            (job.State, job.HomeImps, job.AwayImps, job.Played, job.Total, job.Void, job.Pbn) = (MatchState.Finished, 40, 22, 16, 16, 0, "a.pbn");
            await updates.SendDueAsync(default);
            Assert.Equal(("Finished", 40, 0, "a.pbn"), (Match(_site.Got[2], "state").GetString(), Match(_site.Got[2], "homeImps").GetInt32(), Match(_site.Got[2], "void").GetInt32(), Match(_site.Got[2], "pbn").GetString()));
            // A restart does not tell it all again.
            var restarted = New();
            await (Task)typeof(SiteUpdates).GetMethod("StartAsync")!.Invoke(restarted, [new CancellationToken(false)])!;
            await Task.Delay(300);
            await restarted.StopAsync(default);
            Assert.Equal(3, _site.Got.Count);
        }

        private static JsonElement Match(JsonElement message, string name) => message.GetProperty("match").GetProperty(name);

        [Fact]
        public async Task A_site_that_was_down_gets_the_state_as_it_is_now()
        {
            var updates = New();
            var job = new MatchJob { Id = "m1", Reference = "cup-7", Home = "A", Away = "B" };
            _jobs.Add(job);
            _site.Answer = 0;
            await updates.SendDueAsync(default);
            Assert.NotNull(updates.Error);
            _site.Answer = HttpStatusCode.OK;
            await updates.SendDueAsync(default);       // it waits a little before it tries again
            Assert.Empty(_site.Got);
            job.State = MatchState.Finished;
            updates.RetryNow();
            await updates.SendDueAsync(default);
            Assert.Equal("Finished", Match(Assert.Single(_site.Got), "state").GetString());
            Assert.Null(updates.Error);
        }

        [Fact]
        public async Task A_match_the_site_does_not_want_does_not_hold_up_the_others()
        {
            _jobs.AddRange([new MatchJob { Id = "m1", Reference = "gone" }, new MatchJob { Id = "m2", Reference = "cup-8" }]);
            _site.Answer = HttpStatusCode.NotFound;
            var updates = New();
            await updates.SendDueAsync(default);
            await updates.SendDueAsync(default);
            Assert.Equal(2, _site.Got.Count);
            Assert.Null(updates.Error);
        }

        [Fact]
        public async Task The_robots_are_told_when_they_change_and_a_silent_one_keeps_its_systems()
        {
            var updates = New();
            _robots = [new("BEN", true, ["BEN-21GF", "SAYC"], "BEN-21GF", null), new("Jack", false, ["Jack"], "Jack", "closed", Guessed: true)];
            await updates.SendDueAsync(default);
            _robots = [new("BEN", true, ["BEN-21GF"], "BEN-21GF", null, Guessed: true), new("Jack", false, ["Jack"], "Jack", "closed", Guessed: true)];
            await updates.SendDueAsync(default);
            var robots = Assert.Single(_site.Got).GetProperty("robots");
            Assert.Equal(2, robots[0].GetProperty("systems").GetArrayLength());
            Assert.False(robots[1].TryGetProperty("guessed", out _));
            _robots = [_robots[0]];
            await updates.SendDueAsync(default);
            Assert.Equal(1, _site.Got[1].GetProperty("robots").GetArrayLength());
        }
    }
}
