using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Abra.MatchControl
{
    /// <summary>A robot's container on ABRA's own computer, for its card.</summary>
    /// <param name="Newer">Whether the registry has a newer image under the same name; null = not known.</param>
    public sealed record RobotContainer(string Room, string Name, string Image, DateTime? ImageMadeUtc, bool? Newer, string? Update,
                                        long? MemUsedMiB, long? MemLimitMiB, double? Cpus, double? CpuPercent);

    /// <summary>
    /// The robots that run in Docker on the same computer as ABRA, as <see cref="DockerView"/> sees them
    /// (DOCKER_VIEW_URL; none = this is off). A robot anywhere else is external: ABRA knows its address only. ABRA
    /// looks, and never updates: the card gives the command to type.
    /// </summary>
    public sealed class LocalDocker
    {
        private static readonly TimeSpan RegistryFresh = TimeSpan.FromHours(6), RegistryRetry = TimeSpan.FromMinutes(30);
        private const string Manifests = "application/vnd.oci.image.index.v1+json, application/vnd.docker.distribution.manifest.list.v2+json, "
            + "application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json";

        private readonly string? _url;
        private readonly HttpClient _view = new() { Timeout = TimeSpan.FromSeconds(25) };
        private readonly HttpClient _registry;
        private readonly ConcurrentDictionary<string, (string? Digest, DateTime Utc)> _latest = new();
        private readonly ConcurrentDictionary<string, bool> _asking = new();

        public LocalDocker() : this(Environment.GetEnvironmentVariable("DOCKER_VIEW_URL"), null) { }

        /// <summary>For the tests: <paramref name="registry"/> answers for every registry.</summary>
        public LocalDocker(string? url, HttpMessageHandler? registry)
        {
            _url = string.IsNullOrWhiteSpace(url) ? null : url.Trim().TrimEnd('/');
            _registry = new HttpClient(registry ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10) }) { Timeout = TimeSpan.FromSeconds(20) };
            _registry.DefaultRequestHeaders.UserAgent.ParseAdd("ABRA");
        }

        public bool Enabled => _url != null;

        /// <summary>What runs now, or why it cannot be seen. (null, null) when this is off.</summary>
        public async Task<(DockerSnapshot? Seen, string? Error)> SeeAsync(CancellationToken ct)
        {
            if (_url == null) return (null, null);
            try { return (await _view.GetFromJsonAsync<DockerSnapshot>(_url + "/containers", ct).ConfigureAwait(false), null); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { return (null, "The helper that looks at Docker (docker-view) does not answer."); }
        }

        /// <summary>The robot's containers, one for each address that leads to this computer.</summary>
        public List<RobotContainer> Of(EngineDef robot, DockerSnapshot seen)
        {
            var list = new List<RobotContainer>();
            foreach (var (room, url) in new[] { ("open", robot.Url), ("closed", robot.ClosedUrl), ("backup", robot.BackupUrl) })
                if (Find(url, seen) is { } c && list.All(x => x.Name != c.Name))
                {
                    bool? newer = Newer(c);
                    list.Add(new(room, c.Name, c.Image, c.ImageMadeUtc, newer, newer == true ? UpdateCommand(c) : null, c.MemUsedMiB, c.MemLimitMiB, c.Cpus, c.CpuPercent));
                }
            return list;
        }

        /// <summary>
        /// The container an address leads to: by its name on Docker's own network, or by its port on this computer
        /// ("localhost", which inside Docker is host.docker.internal). Any other address is another computer's.
        /// </summary>
        public static LocalContainer? Find(string? url, DockerSnapshot seen)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
            if (u.IsLoopback || u.Host.Equals("host.docker.internal", StringComparison.OrdinalIgnoreCase)) return seen.Containers.FirstOrDefault(c => c.Ports.Contains(u.Port));
            return u.Host.Contains('.') ? null
                : seen.Containers.FirstOrDefault(c => u.Host.Equals(c.Service, StringComparison.OrdinalIgnoreCase))
                  ?? seen.Containers.FirstOrDefault(c => u.Host.Equals(c.Name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The command that fetches the newer image, and what to do then.</summary>
        internal static string UpdateCommand(LocalContainer c) => c.Service is { } service
            ? $"docker compose pull {service}\ndocker compose up -d {service}"
            : $"docker pull {c.Image}";

        // ------------------------------------------------------------------ Is there a newer image?

        /// <summary>An image's name taken apart as Docker does: "python:3" is docker.io's library/python, tag 3. Null for one given by digest, which has no newer.</summary>
        internal static (string Registry, string Repository, string Tag)? Parse(string image)
        {
            if (image.Contains('@') || image.StartsWith("sha256:", StringComparison.Ordinal)) return null;
            int slash = image.IndexOf('/');
            string first = slash < 0 ? "" : image[..slash];
            bool named = first.Contains('.') || first.Contains(':') || first == "localhost";
            string registry = named ? first : "registry-1.docker.io", rest = named ? image[(slash + 1)..] : slash < 0 ? "library/" + image : image;
            if (registry is "docker.io" or "index.docker.io") registry = "registry-1.docker.io";
            int colon = rest.LastIndexOf(':');
            var parsed = colon < 0 ? (registry, rest, "latest") : (registry, rest[..colon], rest[(colon + 1)..]);
            return Regex.IsMatch(parsed.Item2, "^[a-z0-9._/-]+$") && Regex.IsMatch(parsed.Item3, "^[A-Za-z0-9_.-]+$") ? parsed : null;
        }

        /// <summary>Whether the registry has another image under the same name than the one that runs. Never waits: not known until the registry has answered.</summary>
        private bool? Newer(LocalContainer c)
        {
            if (c.Digests.Count == 0 || Parse(c.Image) == null) return null;
            bool known = _latest.TryGetValue(c.Image, out var latest);
            if ((!known || DateTime.UtcNow - latest.Utc > (latest.Digest == null ? RegistryRetry : RegistryFresh)) && _asking.TryAdd(c.Image, true))
                _ = Task.Run(async () =>
                {
                    try { _latest[c.Image] = (await LatestAsync(c.Image, default).ConfigureAwait(false), DateTime.UtcNow); }
                    finally { _asking.TryRemove(c.Image, out _); }
                });
            return latest.Digest == null ? null : !c.Digests.Any(d => d.EndsWith("@" + latest.Digest, StringComparison.Ordinal));
        }

        /// <summary>The digest the registry has for an image now; null when it does not say (a private image, no network).</summary>
        internal async Task<string?> LatestAsync(string image, CancellationToken ct)
        {
            if (Parse(image) is not var (registry, repository, tag)) return null;
            try
            {
                string url = $"https://{registry}/v2/{repository}/manifests/{tag}";
                using var first = await AskAsync(url, null, ct).ConfigureAwait(false);
                if (first.StatusCode != HttpStatusCode.Unauthorized) return Digest(first);
                // Public images too are read with a token, which the registry gives to anybody.
                if (first.Headers.WwwAuthenticate.FirstOrDefault(h => h.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase))?.Parameter is not { } challenge) return null;
                string? Part(string name) => Regex.Match(challenge, name + "=\"([^\"]*)\"") is { Success: true } m ? m.Groups[1].Value : null;
                if (Part("realm") is not { } realm || !realm.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
                using var granted = await _registry.GetAsync($"{realm}?service={Uri.EscapeDataString(Part("service") ?? registry)}&scope={Uri.EscapeDataString($"repository:{repository}:pull")}", ct).ConfigureAwait(false);
                if (!granted.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(await granted.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                string? token = doc.RootElement.TryGetProperty("token", out var t) ? t.GetString() : doc.RootElement.TryGetProperty("access_token", out t) ? t.GetString() : null;
                if (token == null) return null;
                using var second = await AskAsync(url, token, ct).ConfigureAwait(false);
                return Digest(second);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or UriFormatException or InvalidOperationException) { return null; }
        }

        private static string? Digest(HttpResponseMessage r)
            => r.IsSuccessStatusCode && r.Headers.TryGetValues("Docker-Content-Digest", out var d) ? d.FirstOrDefault() : null;

        private async Task<HttpResponseMessage> AskAsync(string url, string? token, CancellationToken ct)
        {
            // HEAD: the answer's name is enough, and it does not count as a download.
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            request.Headers.Accept.ParseAdd(Manifests);
            if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await _registry.SendAsync(request, ct).ConfigureAwait(false);
        }
    }
}
