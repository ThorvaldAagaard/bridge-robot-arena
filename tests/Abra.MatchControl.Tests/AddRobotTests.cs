using System.Net;
using System.Text;

namespace Abra.MatchControl.Tests
{
    /// <summary>"Add a robot" on the Engines page: asking an address, and keeping what was added.</summary>
    public class AddRobotTests
    {
        [Theory]
        [InlineData("localhost:9101", false, "http://localhost:9101")]
        [InlineData("http://localhost:9101/", true, "http://host.docker.internal:9101")]
        [InlineData("127.0.0.1:9101/api", true, "http://host.docker.internal:9101/api")]
        [InlineData("https://robot.example.org/seat/", true, "https://robot.example.org/seat")]
        public void The_address_is_made_one_ABRA_can_use(string typed, bool inContainer, string used)
            => Assert.Equal(used, RobotInquiry.Address(typed, inContainer));

        [Theory]
        [InlineData("")]
        [InlineData("ftp://localhost")]
        [InlineData("http://robot.example.org")]   // the internet, unencrypted
        public void An_address_that_cannot_be_used_is_refused(string typed)
            => Assert.Throws<ArgumentException>(() => RobotInquiry.Address(typed, false));

        [Theory]
        [InlineData("http://localhost:8097/api/engines/BBOBen/info?room=open")]
        [InlineData("http://localhost:8097/api/engines/My%20robot/info")]
        public void A_link_to_ABRAs_own_page_about_a_robot_is_explained(string typed)
            => Assert.Contains("not to the robot", Assert.Throws<ArgumentException>(() => RobotInquiry.Address(typed, false)).Message);

        [Theory]
        [InlineData("http://a", "", "http://a/")]
        [InlineData("http://a/x/", "bid?seat=N", "http://a/x/bid?seat=N")]
        [InlineData("http://a/x/bid?model_id=B", "lead?seat=N", "http://a/x/lead?seat=N&model_id=B")]
        [InlineData("http://a/x?model_id=B", "", "http://a/x/?model_id=B")]
        public void The_robots_own_parameters_go_on_every_request(string url, string ask, string used)
            => Assert.Equal(used, RobotInquiry.Endpoint(url, ask));

        [Fact]
        public async Task A_robot_that_names_its_system_without_listing_any_is_suggested_that_one()
        {
            const string about = "{\"engine\":\"Test\",\"defaults\":{\"ourSystem\":\"21GF-GIB\"}}";
            var r = await Ask(path => (200, path switch { "/bid" => "{\"bid\":\"1S\"}", "/lead" => "{\"card\":\"HK\"}", _ => about }));
            Assert.True(r.Ok);
            Assert.Equal("GIB-BBO", r.System);
            Assert.Null(EngineCards.Read(about));   // a match still sends it no system
            Assert.Equal("GIB-BBO", EngineCards.ReadAnswer(about)!.Stated);   // Update takes it over
        }

        private sealed class Server(Func<string, (int Status, string Body)> answer) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var (status, body) = answer(request.RequestUri!.AbsolutePath);
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
            }
        }

        private static Task<InquiryResult> Ask(Func<string, (int, string)> answer) => RobotInquiry.AskAsync(new HttpClient(new Server(answer)), "http://localhost:1", null, default);

        [Fact]
        public async Task A_robot_that_bids_and_leads_can_be_added()
        {
            var r = await Ask(path => (200, path switch
            {
                "/bid" => "{\"bid\":\"1S\"}", "/lead" => "{\"card\":\"HK\"}",
                _ => "{\"engine\":\"Test\",\"version\":\"2.1\",\"playsSystems\":[\"SAYC\",\"21GF\"],\"defaults\":{\"ourSystem\":\"21GF\"}}",
            }));
            Assert.True(r.Ok);
            Assert.Equal(("Test", "2.1", "21GF", false), (r.Name, r.Version, r.System, r.NeedsClosedUrl));
            Assert.Equal(3, r.Steps.Count);
        }

        [Fact]
        public async Task A_robot_without_a_name_goes_by_its_model()
        {
            var r = await Ask(path => (200, path switch { "/bid" => "{\"bid\":\"1S\"}", "/lead" => "{\"card\":\"HK\"}", _ => "{\"default_model\":\"Creole\"}" }));
            Assert.Equal("Creole", r.Name);
        }

        [Fact]
        public async Task A_wrapped_Table_Manager_robot_needs_a_server_for_each_room_and_is_not_asked_to_lead()
        {
            var r = await Ask(path => path == "/lead" ? (500, "") : (200, path == "/bid" ? "{\"bid\":\"--\"}" : "{\"engine\":\"TM\",\"stateless\":false}"));
            Assert.True(r.Ok && r.NeedsClosedUrl);
        }

        [Theory]
        [InlineData("{\"bid\":\"8S\"}", "{\"card\":\"HK\"}", "Bids")]
        [InlineData("{\"call\":\"1S\"}", "{\"card\":\"HK\"}", "Bids")]
        [InlineData("{\"bid\":\"1S\"}", "{\"card\":\"SA\"}", "Leads")]   // a card it does not hold
        public async Task A_robot_that_answers_wrongly_is_told_where(string bid, string lead, string failed)
        {
            var r = await Ask(path => (200, path == "/bid" ? bid : path == "/lead" ? lead : "ok"));
            Assert.False(r.Ok);
            Assert.Equal((failed, false), (r.Steps[^1].What, r.Steps[^1].Ok));
        }

        private sealed class Strict(params string[] refuses) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                bool bad = refuses.Any(p => request.RequestUri!.Query.Contains($"&{p}=") || request.RequestUri.Query.StartsWith($"?{p}="));
                return Task.FromResult(new HttpResponseMessage(bad ? HttpStatusCode.BadRequest : HttpStatusCode.OK)
                { Content = new StringContent(bad ? "{\"error\":\"unknown parameter\"}" : "{\"bid\":\"1S\"}") });
            }
        }

        [Fact]
        public async Task A_robot_that_refuses_a_parameter_is_told_which()
        {
            var r = await RobotInquiry.AskAsync(new HttpClient(new Strict("board", "meanings")), "http://localhost:1", null, default);
            Assert.False(r.Ok);
            Assert.Contains("refuses a request with board, meanings. ", r.Steps[^1].Detail);
            Assert.Contains("unknown parameter", r.Steps[^1].Detail);
        }

        [Fact]
        public async Task A_robot_that_refuses_the_plain_question_too_is_quoted_as_it_is()
        {
            var r = await RobotInquiry.AskAsync(new HttpClient(new Strict("hand")), "http://localhost:1", null, default);
            Assert.Equal("HTTP 400: unknown parameter", r.Steps[^1].Detail);
        }

        [Fact]
        public async Task A_computer_that_takes_no_connection_is_told_from_a_robot_that_is_slow()
        {
            var dead = await Ask(_ => throw new TaskCanceledException("The operation was canceled."));
            Assert.Contains("Nothing answers at localhost:1", Assert.Single(dead.Steps).Detail);
            var slow = await RobotInquiry.AskAsync(new HttpClient(new Slow()) { Timeout = TimeSpan.FromMilliseconds(50) }, "http://localhost:1", null, default);
            Assert.StartsWith("No answer within", Assert.Single(slow.Steps).Detail);
        }

        [Fact]
        public async Task The_name_of_a_Docker_container_on_another_computer_is_explained()
        {
            var r = await RobotInquiry.AskAsync(new HttpClient(new Server(_ => throw new HttpRequestException(HttpRequestError.NameResolutionError))), "http://ben:8085", null, default);
            Assert.Contains("Docker container", Assert.Single(r.Steps).Detail);
        }

        private sealed class Slow : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                await Task.Delay(Timeout.Infinite, ct);
                return new HttpResponseMessage();
            }
        }

        [Fact]
        public async Task A_robot_that_must_start_again_is_asked_once_more()
        {
            int bids = 0;
            var r = await Ask(path => path == "/bid" ? ++bids == 1 ? (500, "{\"error\":\"the connection is closed\"}") : (200, "{\"bid\":\"1S\"}") : (200, "{\"card\":\"HK\"}"));
            Assert.True(r.Ok);
            Assert.Equal(2, bids);
        }

        [Fact]
        public async Task An_added_robot_is_asked_for_its_systems_at_once_and_at_another_address_it_is_another_robot()
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            string url = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}";
            probe.Stop();
            using var server = new HttpListener { Prefixes = { url + "/" } };
            server.Start();
            string plays = "\"SAYC\"";
            var serving = Task.Run(async () =>
            {
                for (int i = 0; i < 2; i++)
                {
                    var ctx = await server.GetContextAsync();
                    ctx.Response.Close(Encoding.UTF8.GetBytes($"{{\"playsSystems\":[{plays}]}}"), false);
                }
            });
            var robot = new EngineDef { Name = "Mine", Kind = "seatapi", System = "SAYC", Url = url };
            var cards = new EngineCards();
            await cards.RefreshAsync(new[] { robot }, default);
            plays = "\"SAYC\",\"21GF\"";
            await cards.RefreshAsync(new[] { robot }, default);                 // asked a moment ago: not again
            Assert.Equal(new[] { "SAYC" }, cards.For(robot).Cards);
            await cards.AskNowAsync(robot, default);   // just added, or Update: asked all the same
            Assert.Equal(new[] { "SAYC", "21GF" }, cards.For(robot).Cards);
            await serving;

            var moved = new EngineDef { Name = "Mine", Kind = "seatapi", System = "ACOL", Url = "http://elsewhere" };
            Assert.Equal(new[] { "ACOL" }, cards.For(moved).Cards);
        }

        [Fact]
        public void An_added_robot_is_on_the_list_until_it_is_taken_off()
        {
            string dir = Directory.CreateTempSubdirectory("abra-add-").FullName;
            try
            {
                File.WriteAllText(Path.Combine(dir, "engines.json"), "[{\"name\":\"First\",\"kind\":\"seatapi\",\"system\":\"SAYC\",\"url\":\"http://a\"}]");
                EngineEdits.Update(dir, e => e.Added.Add(new AddedRobot("Second", "21GF", "http://b", "http://c")));
                var added = EngineCatalog.Load(dir).Single(e => e.Name == "Second");
                Assert.Equal(("seatapi", "21GF", "http://b", "http://c"), (added.Kind, added.System, added.Url, added.ClosedUrl));
                // A robot with an address for each room plays one match at a time, until the page says otherwise.
                Assert.Equal(1, added.MatchLimit);
                EngineEdits.Update(dir, e => e.MatchesAtOnce["second"] = 0);
                Assert.Equal(0, EngineCatalog.Load(dir).Single(e => e.Name == "Second").MatchLimit);
                EngineEdits.Update(dir, e => e.RemoveAdded("Second"));
                Assert.Empty(EngineEdits.Load(dir).MatchesAtOnce);
                Assert.Equal("First", Assert.Single(EngineCatalog.Load(dir)).Name);
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
