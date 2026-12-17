using System.Net.Http.Headers;
using System.Text.Json;

namespace Abra.MatchControl
{
    /// <summary>
    /// Which build an engine is: what it reports about itself on <c>GET &lt;url&gt;/</c>, the Seat Robot API's
    /// self-description, which SeatMatch also asks at the start of every match. Several robots follow their
    /// author's <c>:latest</c> and are updated every morning, so a match records the build it played (<see
    /// cref="MatchJob.EngineVersions"/>), at its start and its end (MatchRunner.RunAsync).
    ///
    /// <para>Read: <c>version</c>, with <c>build</c> in brackets when it adds something (Brill.Service and
    /// BrilliaNN <c>0.1.0+...</c>, BBA ZBridge <c>1.0.0 (0.00.8744)</c>, Creole <c>2.0.0</c>, the Table
    /// Manager robots <c>5.12</c>), else <c>git_describe</c> (Rusty). Nothing for an engine that reports
    /// neither (Pidgin), does not answer, or answers something that is not JSON. Never throws.</para>
    /// </summary>
    public static class EngineVersions
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

        /// <summary>The build <paramref name="engine"/> reports at its first URL; null when it says nothing usable.</summary>
        public static async Task<string?> ProbeAsync(EngineDef engine, CancellationToken token)
        {
            string? url = EngineHealth.UrlsOf(engine).FirstOrDefault();
            if (url == null) return null;
            try
            {
                using var request = InfoRequest(engine, url);
                using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                return Read(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>
        /// <c>GET &lt;url&gt;/</c> on one of <paramref name="engine"/>'s servers, with its bearer token when engines.json
        /// names one (<c>tokenEnv</c>: DownTwo, Tenace), which otherwise answer 401. Every probe of an engine's
        /// GET / goes through here: the version read, the Engines page's Check and its info links.
        /// </summary>
        public static HttpRequestMessage InfoRequest(EngineDef engine, string url)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, RobotInquiry.Endpoint(url, ""));
            if (!string.IsNullOrEmpty(engine.TokenEnv) && Environment.GetEnvironmentVariable(engine.TokenEnv) is { Length: > 0 } secret)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            return request;
        }

        /// <summary>The version in a <c>GET /</c> answer; null when there is none. Public for the tests.</summary>
        public static string? Read(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                string? Field(string name) =>
                    doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number
                        ? v.ToString().Trim() is { Length: > 0 } s ? s : null
                        : null;
                string? version = Field("version");
                if (version == null) return Field("git_describe") ?? Field("default_model");   // Pidgin names its model only
                string? build = Field("build");
                return build == null || version.Contains(build, StringComparison.Ordinal) ? version : $"{version} ({build})";
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>Adds <paramref name="version"/> to <paramref name="engine"/>'s list unless it is already there. True when it was new.</summary>
        public static bool Add(MatchJob job, string engine, string? version)
        {
            if (string.IsNullOrEmpty(version)) return false;
            job.EngineVersions ??= new(StringComparer.OrdinalIgnoreCase);
            if (!job.EngineVersions.TryGetValue(engine, out var list)) job.EngineVersions[engine] = list = new();
            if (list.Contains(version)) return false;
            list.Add(version);
            return true;
        }
    }
}
