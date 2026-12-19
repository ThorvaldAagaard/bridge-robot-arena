using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace Abra.LiveHost.Tests
{
    /// <summary>Matches sent by other arenas: anybody can send, so what is kept, how much and from whom.</summary>
    public sealed class SharedMatchesTests : IDisposable
    {
        private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        private readonly string _dir = Directory.CreateTempSubdirectory("abra-shared").FullName;

        public void Dispose() => Directory.Delete(_dir, recursive: true);

        private static string Room(string room, string home, string contract) =>
            $"[Event \"x\"]\n[Board \"1\"]\n[Room \"{room}\"]\n[HomeTeam \"{home}\"]\n[VisitTeam \"Other\"]\n[Contract \"{contract}\"]\n\n";

        private static string Pbn(string home = "Robot X", string contract = "Pass") =>
            "% PBN 2.1\n% Written by ABRA 1.0.0 - Aagaard's Bridge Robot Arena. x\n" + Room("Open", home, contract) + Room("Closed", home, contract);

        private string[] Files() => Directory.Exists(Path.Combine(_dir, "shared"))
            ? Directory.GetFiles(Path.Combine(_dir, "shared"), "*", SearchOption.AllDirectories) : Array.Empty<string>();

        [Fact]
        public void A_match_is_kept_once_by_month_also_after_a_restart()
        {
            Assert.Equal(201, new SharedMatches(_dir, true, null).Take(Pbn(), Now).Status);
            Assert.Equal(200, new SharedMatches(_dir, true, null).Take(Pbn(), Now.AddMonths(1)).Status);
            string file = Assert.Single(Files());
            Assert.Equal("2026-12", Path.GetFileName(Path.GetDirectoryName(file)));
            Assert.DoesNotContain("[Event", File.ReadAllText(file));
        }

        [Fact]
        public void A_robots_name_cannot_choose_another_folder()
        {
            Assert.Equal(201, new SharedMatches(_dir, true, null).Take(Pbn("../../../evil"), Now).Status);
            Assert.StartsWith("_________evil-vs-Other-", Path.GetFileName(Assert.Single(Files())));
        }

        [Fact]
        public void Robots_that_do_not_want_it_and_the_sample_robots_are_not_taken()
        {
            var shared = new SharedMatches(_dir, true, "Robot X, Third");
            Assert.Equal(403, shared.Take(Pbn("robot-x"), Now).Status);
            Assert.Equal(403, shared.Take(Pbn("Robot A"), Now).Status);
            Assert.Equal(400, shared.Take("hello", Now).Status);
            Assert.Empty(Files());
        }

        [Fact]
        public void There_is_a_limit_for_each_sender_and_for_all()
        {
            var shared = new SharedMatches(_dir, true, null, maxTotal: 500);
            for (int i = 0; i < SharedMatches.MaxPerHour; i++) Assert.True(shared.Admit("a", Now));
            Assert.False(shared.Admit("a", Now));
            Assert.True(shared.Admit("b", Now));
            Assert.True(shared.Admit("a", Now.AddHours(1)));
            Assert.Equal(201, shared.Take(Pbn(), Now).Status);
            Assert.Equal(507, shared.Take(Pbn(contract: "1S"), Now).Status);
        }

        [Fact]
        public async Task The_page_takes_matches_only_when_it_collects_them()
        {
            foreach (bool on in new[] { false, true })
            {
                var l = new TcpListener(IPAddress.Loopback, 0);
                l.Start();
                int port = ((IPEndPoint)l.LocalEndpoint).Port;
                l.Stop();
                using var host = new LiveHost(new LiveHostOptions { Port = port, DataDir = _dir, LocalOnly = true, CollectMatches = on });
                using var http = new HttpClient();
                async Task<HttpStatusCode> Post(string body) => (await http.PostAsync($"http://localhost:{port}/api/shared-matches", new StringContent(body, Encoding.UTF8, "text/plain"))).StatusCode;
                Assert.Equal(on ? HttpStatusCode.Created : HttpStatusCode.MethodNotAllowed, await Post(Pbn()));
                if (on) Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Post(new string('x', Abra.Shared.SharedMatch.MaxBytes * 2)));
                Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"http://localhost:{port}/api/shared-matches")).StatusCode);
            }
        }
    }
}
