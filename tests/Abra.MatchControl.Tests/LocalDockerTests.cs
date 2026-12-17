using System.Net;
using System.Text.Json;

namespace Abra.MatchControl.Tests
{
    /// <summary>The robots that run in Docker on ABRA's own computer (DockerView.cs, LocalDocker.cs).</summary>
    public class LocalDockerTests
    {
        private static LocalContainer C(string name, string? service = null, int port = 0, string image = "ghcr.io/x/robot:1", params string[] digests)
            => new(name, service, service != null, image, digests.ToList(), null, port == 0 ? new() : new() { port }, 100, null, null, null);

        private static readonly DockerSnapshot Seen = new(new() { C("abra-robot-a-1", "robot-a"), C("my-robot", port: 9101) }, null);

        [Theory]
        [InlineData("http://robot-a:9001", "abra-robot-a-1")]
        [InlineData("http://my-robot:8080", "my-robot")]
        [InlineData("http://host.docker.internal:9101/seat", "my-robot")]
        [InlineData("http://localhost:9101", "my-robot")]
        [InlineData("http://localhost:9102", null)]
        [InlineData("http://192.168.1.20:9101", null)]              // another computer, also on the same network
        [InlineData("https://robot.example.org:9101", null)]
        [InlineData(null, null)]
        public void An_address_leads_to_a_container_here_or_is_external(string? url, string? name) => Assert.Equal(name, LocalDocker.Find(url, Seen)?.Name);

        [Fact]
        public void Only_what_is_meant_to_be_told_is_told()
        {
            using var c = JsonDocument.Parse("""
                {"Name":"/abra-robot-a-1","Image":"sha256:aa","Config":{"Image":"ghcr.io/x/robot:1","Env":["TOKEN=secret"],
                 "Labels":{"com.docker.compose.project":"abra","com.docker.compose.service":"robot-a"}},
                 "HostConfig":{"Memory":268435456,"NanoCpus":1500000000,"Binds":["/home/secret:/x"]},
                 "NetworkSettings":{"Ports":{"9001/tcp":[{"HostIp":"0.0.0.0","HostPort":"9101"},{"HostIp":"::","HostPort":"9101"}],"80/tcp":null}}}
                """);
            using var image = JsonDocument.Parse("{\"Created\":\"2026-12-16T16:45:51.558611794Z\",\"RepoDigests\":[\"ghcr.io/x/robot@sha256:bb\"]}");
            using var stats = JsonDocument.Parse("""
                {"memory_stats":{"usage":62914560,"stats":{"inactive_file":10485760}},
                 "cpu_stats":{"cpu_usage":{"total_usage":3000},"system_cpu_usage":20000,"online_cpus":4},"precpu_stats":{"cpu_usage":{"total_usage":1000},"system_cpu_usage":10000}}
                """);
            var told = DockerView.Container(c.RootElement, image.RootElement, stats.RootElement, "abra");
            Assert.Equal(("abra-robot-a-1", "robot-a", 50L, 256L, 1.5, 80.0), (told.Name, told.Service, told.MemUsedMiB, told.MemLimitMiB, told.Cpus, told.CpuPercent));
            Assert.Equal(new[] { 9101 }, told.Ports);
            Assert.DoesNotContain("secret", JsonSerializer.Serialize(told));
            // In another project the service's name is not one that ABRA reaches.
            Assert.Null(DockerView.Container(c.RootElement, null, null, "other").Service);
        }

        [Theory]
        [InlineData("python:3.13-alpine", "registry-1.docker.io", "library/python", "3.13-alpine")]
        [InlineData("someone/robot", "registry-1.docker.io", "someone/robot", "latest")]
        [InlineData("ghcr.io/x/robot:1", "ghcr.io", "x/robot", "1")]
        [InlineData("localhost:5000/robot", "localhost:5000", "robot", "latest")]
        public void An_images_name_is_read_as_Docker_reads_it(string image, string registry, string repository, string tag)
            => Assert.Equal((registry, repository, tag), LocalDocker.Parse(image));

        private sealed class Registry(string digest) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var r = new HttpResponseMessage(HttpStatusCode.OK);
                if (request.RequestUri!.Host == "auth.example") r.Content = new StringContent("{\"token\":\"t\"}");
                else if (request.Headers.Authorization == null)
                {
                    r.StatusCode = HttpStatusCode.Unauthorized;
                    r.Headers.WwwAuthenticate.ParseAdd("Bearer realm=\"https://auth.example/token\",service=\"ghcr.io\",scope=\"repository:x/robot:pull\"");
                }
                else r.Headers.Add("Docker-Content-Digest", digest);
                return Task.FromResult(r);
            }
        }

        [Theory]
        [InlineData("sha256:bb", false)]
        [InlineData("sha256:cc", true)]
        public async Task A_newer_image_is_told_with_the_command_that_fetches_it(string latest, bool newer)
        {
            var docker = new LocalDocker("http://view", new Registry(latest));
            var seen = new DockerSnapshot(new() { C("abra-robot-a-1", "robot-a", 0, "ghcr.io/x/robot:1", "ghcr.io/x/robot@sha256:bb") }, null);
            var robot = new EngineDef { Name = "A", Kind = "seatapi", Url = "http://robot-a:9001" };
            Assert.Null(Assert.Single(docker.Of(robot, seen)).Newer);   // the first time the registry is only being asked
            for (int i = 0; i < 100 && docker.Of(robot, seen)[0].Newer == null; i++) await Task.Delay(20);
            var told = docker.Of(robot, seen)[0];
            Assert.Equal(newer, told.Newer);
            Assert.Equal(newer ? "docker compose pull robot-a\ndocker compose up -d robot-a" : null, told.Update);
        }
    }
}
