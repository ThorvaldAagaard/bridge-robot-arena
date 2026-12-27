using System.Text.Json;
using SeatApi;

namespace Abra.SeatMatch
{
    /// <summary>
    /// <c>--show-cards</c>: what each team plays and what its server would be sent, worked out as a match does before its
    /// first board -- each server's <c>GET /</c>, the cards it prefers for this opponent (<see cref="SessionPreferences"/>)
    /// and the request built from them (<see cref="Program.DescribeRequest"/>) -- without playing. One JSON line per run,
    /// after <see cref="Prefix"/>. Addresses are never in it.
    /// </summary>
    internal static class ShowCards
    {
        public const string Prefix = "CARDS ";

        /// <summary>One team. <c>Lists</c>: its GET / lists the names it reads, so a name it was sent is one it knows.
        /// <c>KnownAs</c>: the card its opponents are told it plays. <c>Assumes</c>: what it states it reads opponents it is told
        /// nothing about with. <c>ByName</c>: it is told who its opponents are. <c>Prefers</c>: it asked for the name it reads them with.</summary>
        internal sealed record Side(string Name, string? Plays, string? Carding, string? TheirSystem, string? TheirCarding,
            IReadOnlyList<string> Sent, IReadOnlyList<string> Notes, string? Session, bool Lists, bool ByName, bool Prefers, string? Error, string? KnownAs = null, string? Assumes = null);

        public static async Task<int> RunAsync(TeamSpec home, TeamSpec away, string eventName, TextWriter output, CancellationToken ct)
        {
            (home, away) = await SessionPreferences.ApplyAsync(home, away, eventName, TextWriter.Null, ct).ConfigureAwait(false);
            var sides = new[] { await SideAsync(home, away, ct).ConfigureAwait(false), await SideAsync(away, home, ct).ConfigureAwait(false) };
            await output.WriteLineAsync(Prefix + JsonSerializer.Serialize(sides, JsonSerializerOptions.Web)).ConfigureAwait(false);
            return 0;
        }

        private static async Task<Side> SideAsync(TeamSpec team, TeamSpec opponents, CancellationToken ct)
        {
            using var robot = new SeatApiRobot(team.Name, team.BaseUrl) { BearerToken = team.BearerToken };
            var caps = await robot.GetCapabilitiesAsync(ct).ConfigureAwait(false);
            var side = Describe(team, opponents, caps, SessionPreferences.SessionFor(team.Name));
            // A server that is down looks like one that lists nothing: told apart, or the reading would be wrong.
            return caps.PlaysSystems.Count > 0 || caps.ReadsSystems.Count > 0 ? side : side with { Error = await SilentAsync(team, ct).ConfigureAwait(false) };
        }

        /// <summary>Null when the team's server answers at all (any status), else why it does not. Never names the address.</summary>
        private static async Task<string?> SilentAsync(TeamSpec team, CancellationToken ct)
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                using var request = SeatRobotTransport.NewGet(team.BaseUrl, team.BearerToken);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                return (int)response.StatusCode is 401 or 403 or >= 500 ? $"its server answered HTTP {(int)response.StatusCode}" : null;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                return "its server did not answer";
            }
        }

        internal static Side Describe(TeamSpec team, TeamSpec opponents, SeatApiCapabilities caps, string? session)
        {
            var request = Program.DescribeRequest(team, opponents, team.BaseUrl, caps);
            string? Sent(string key) => request.Sent.Select(s => s.Split('=', 2))
                .Where(p => p.Length == 2 && p[0].Equals(key, StringComparison.OrdinalIgnoreCase)).Select(p => p[1]).FirstOrDefault();
            // Not sent: the default its server states, else the name it is entered under.
            string? Own(string key, string? given) => Sent(key) ?? caps.Defaults.GetValueOrDefault(key) ?? given;
            string? plays = Own("ourSystem", team.SharedSystem);
            return new Side(team.Name, plays, Own("ourCarding", team.OurCarding ?? plays), Sent("theirSystem") ?? Sent("opponentCard") ?? Sent("system_{their}"),
                Sent("theirCarding") ?? Sent("carding_{their}"), request.Sent, request.Notes, session,
                caps.ReadsSystems.Count > 0, caps.SupportsPlayers,
                // Asked for, also when it is the name it would have been told anyway.
                team.ReadsOpponentsAsSystem != null || (session?.Contains(" theirSystem=", StringComparison.Ordinal) ?? false), null,
                team.SharedSystem, caps.Defaults.GetValueOrDefault("theirSystem"));
        }
    }
}
