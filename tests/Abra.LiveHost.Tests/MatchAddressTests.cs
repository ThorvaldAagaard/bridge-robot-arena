using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Abra.LiveHost.Tests
{
    /// <summary>
    /// A match's address, /past/&lt;id&gt;/, is the same from its start to its result: Discord's "Live now" links to it, and the
    /// live page itself shows another match when this one is paused.
    /// </summary>
    public sealed class MatchAddressTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("abra-live").FullName;
        private readonly int _port = FreePort();
        private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false });
        private LiveHost _host;

        public MatchAddressTests() => _host = Start();

        private LiveHost Start() => new(new LiveHostOptions { Port = _port, DataDir = _dir, LocalOnly = true });

        public void Dispose()
        {
            _host.Dispose();
            _http.Dispose();
            Directory.Delete(_dir, recursive: true);
        }

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        private static string Match(string id, string home, string away, int homeImps, bool finished = false, int played = 3) => $$"""
            { "matchId": "{{id}}", "home": "{{home}}", "away": "{{away}}", "title": "{{home}} v {{away}}", "duplicate": true, "boardsTotal": 8,
              "homeImps": {{homeImps}}, "awayImps": 2, "finished": {{(finished ? "true" : "false")}}, "status": "{{(finished ? "Final" : "")}}", "rooms": {},
              "rows": [ {{string.Join(",", Enumerable.Range(1, played).Select(b => $"{{ \"board\": \"{b}\" }}"))}} ] }
            """;

        private async Task<(HttpStatusCode Status, string? Location, string Body)> Get(string id)
        {
            using var r = await _http.GetAsync($"http://localhost:{_port}/past/{id}/");
            return (r.StatusCode, r.Headers.Location?.OriginalString, await r.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task The_address_follows_the_match_from_its_start_through_a_pause_to_the_result()
        {
            Assert.True(_host.Publish(Match("one", "DownTwo", "QPlus", 12)));
            var r = await Get("one");
            Assert.Equal((HttpStatusCode.Redirect, "../../"), (r.Status, r.Location));   // on the live page

            // Paused, and another match is on the page.
            Assert.True(_host.Publish(Match("two", "BBAZBridge", "Lia", 5)));
            r = await Get("one");
            Assert.Equal(HttpStatusCode.OK, r.Status);
            Assert.Contains("DownTwo", r.Body);
            Assert.Contains("12 &ndash; 2", r.Body);
            Assert.Contains("After 3 of 8 boards", r.Body);
            Assert.Contains("Live now: BBAZBridge v Lia", r.Body);
            Assert.Equal(HttpStatusCode.Redirect, (await Get("two")).Status);

            // Also after the live page was started again.
            _host.Dispose();
            _host = Start();
            Assert.Contains("After 3 of 8 boards", (await Get("one")).Body);

            // It goes on, and finishes.
            Assert.True(_host.Publish(Match("one", "DownTwo", "QPlus", 15, played: 4)));
            Assert.Equal(HttpStatusCode.Redirect, (await Get("one")).Status);
            Assert.Contains("After 3 of 8 boards", (await Get("two")).Body);
            Assert.True(_host.Publish(Match("one", "DownTwo", "QPlus", 20, finished: true, played: 8)));
            r = await Get("one");
            Assert.Equal(HttpStatusCode.OK, r.Status);
            Assert.DoesNotContain("is not finished", r.Body);   // the finished match itself

            // Still that match when the next one is on.
            Assert.True(_host.Publish(Match("three", "BEN", "Rusty", 0, played: 0)));
            Assert.DoesNotContain("is not finished", (await Get("one")).Body);
        }

        [Fact]
        public async Task A_match_shown_from_a_file_is_not_offered_again_and_its_teams_are_not_robots()
        {
            Assert.True(_host.Publish(Match("robots", "BEN", "Rusty", 3, finished: true)));
            Assert.True(_host.Publish(Match("people", "Ashdown", "Birchall", 5, finished: true).Replace("\"rooms\"", "\"recorded\": true, \"rooms\"")));
            await Check();

            // Also when the match was filed before the index told.
            _host.Dispose();
            string index = Path.Combine(_dir, "past", "index.json");
            File.WriteAllText(index, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(index), ",?\"recorded\":(true|false)", ""));
            _host = Start();
            await Check();

            async Task Check()
            {
                string page = await _http.GetStringAsync($"http://localhost:{_port}/past/");
                Assert.Contains("Ashdown", page);
                Assert.DoesNotContain("value=\"Ashdown\"", page);
                Assert.Contains("value=\"BEN\"", page);
                // What the page adds up when a robot is chosen.
                Assert.Contains("data-home=\"BEN\" data-away=\"Rusty\" data-boards=\"3\" data-home-imps=\"3\" data-away-imps=\"2\"", page);
                using var replay = await _http.GetAsync($"http://localhost:{_port}/api/request/replay/people");
                Assert.Equal(HttpStatusCode.NotFound, replay.StatusCode);
            }
        }

        [Fact]
        public async Task A_match_that_was_never_here_says_so_and_is_not_found()
        {
            var r = await Get("unknown");
            Assert.Equal(HttpStatusCode.NotFound, r.Status);
            Assert.Contains("not on the live page now", r.Body);
        }

        [Fact]
        public async Task A_name_cannot_carry_markup()
        {
            Assert.True(_host.Publish(Match("one", "<b>x</b>", "QPlus", 1)));
            Assert.True(_host.Publish(Match("two", "<i>y</i>", "Lia", 1)));
            string body = (await Get("one")).Body;
            Assert.DoesNotContain("<b>x", body);
            Assert.DoesNotContain("<i>y", body);
        }
    }
}
