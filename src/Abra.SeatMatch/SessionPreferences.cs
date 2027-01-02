using SeatApi;

namespace Abra.SeatMatch
{
    /// <summary>
    /// The cards a Seat Robot API server asks for when it is told the session (the Seat Robot API section 4,
    /// "The session you are asked about"). Before the first board each such team's server is asked <c>GET
    /// /?eventType=match&amp;event=..&amp;partner=..&amp;opponents=..</c>. A <c>preferred</c> in its answer
    /// replaces the names our command line gave, slot by slot, where we can honour it:
    /// <list type="bullet">
    /// <item><c>ourSystem</c> / <c>ourCarding</c>, what its side plays: only when the OTHER side can read that card
    /// (a Brill.Service through <see cref="SeatApiSystems"/> and its own <c>GET /</c>, another server through its
    /// <c>readsSystems</c> / <c>cardings</c>). Otherwise our name is kept, and the robot is still told it. Never when
    /// the card was chosen for the match (<see cref="TeamSpec.CardChosen"/>).</item>
    /// <item><c>theirSystem</c> / <c>theirCarding</c>, what it reads the opponents with: its own model choice, so
    /// honoured whenever it lists the name.</item>
    /// </list>
    /// A name the robot does not list itself is never used. Every decision is noted, per team, for the console
    /// and the PBN header (<see cref="NotesFor"/>): a result must say in which cards it was played.
    /// </summary>
    internal static class SessionPreferences
    {
        private static readonly Dictionary<string, List<string>> Notes = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> Sessions = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The session <c>GET /</c> a team's server was asked and what it answered, for the PBN header's
        /// <c>Session:</c> line: <c>GET /?eventType=match&amp;... -&gt; preferred ourSystem=..</c> or <c>-&gt; no preferred</c>.
        /// Null for a team that was not asked (Brill.Service, a Table Manager engine).
        /// </summary>
        public static string? SessionFor(string teamName) => Sessions.TryGetValue(teamName, out var s) ? s : null;

        /// <summary>What was asked for and what was done with it, for one team; empty when it asked for nothing.</summary>
        public static IReadOnlyList<string> NotesFor(string teamName)
            => Notes.TryGetValue(teamName, out var n) ? n : (IReadOnlyList<string>)Array.Empty<string>();

        public static async Task<(TeamSpec Home, TeamSpec Away)> ApplyAsync(
            TeamSpec home, TeamSpec away, string eventName, TextWriter log, CancellationToken cancellationToken)
        {
            Notes.Clear();
            Sessions.Clear();
            var homeCaps = await PreferenceOfAsync(home, away, eventName, cancellationToken).ConfigureAwait(false);
            var awayCaps = await PreferenceOfAsync(away, home, eventName, cancellationToken).ConfigureAwait(false);
            // Each side is decided against what the other reads, which never changes with the other's own preference.
            var newHome = homeCaps == null ? home : await ApplyOneAsync(home, away, homeCaps, cancellationToken).ConfigureAwait(false);
            var newAway = awayCaps == null ? away : await ApplyOneAsync(away, home, awayCaps, cancellationToken).ConfigureAwait(false);
            (newHome, newAway) = (ForgetOldCards(newHome, homeCaps, away, newAway), ForgetOldCards(newAway, awayCaps, home, newHome));
            foreach (var team in new[] { newHome, newAway })
            {
                if (SessionFor(team.Name) is { } session) log.WriteLine($"  {team.Name} session: {session}");
                foreach (var note in NotesFor(team.Name))
                    log.WriteLine($"  {team.Name} prefers: {note}");
            }
            return (newHome, newAway);
        }

        /// <summary>
        /// The opponents' server preferred another system or carding than the ones <paramref name="team"/>'s were found for, and it was
        /// used because this side lists it: it is then told that one, not the old -- unless it asked for a name itself.
        /// </summary>
        internal static TeamSpec ForgetOldCards(TeamSpec team, SeatApiCapabilities? caps, TeamSpec opponentsBefore, TeamSpec opponents)
        {
            if (opponentsBefore.OurCarding != opponents.OurCarding && caps?.Preferred.ContainsKey("theirCarding") != true)
                team = team with { ReadsOpponentsAsCarding = null };
            if (opponentsBefore.SharedSystem != opponents.SharedSystem && caps?.Preferred.ContainsKey("theirSystem") != true)
                team = team with { ReadsOpponentsAsSystem = null, ToldNothing = false };
            return team;
        }

        /// <summary>The team's server answered with a <c>preferred</c>: its capabilities; else null.</summary>
        private static async Task<SeatApiCapabilities?> PreferenceOfAsync(TeamSpec team, TeamSpec opponents, string eventName, CancellationToken ct)
        {
            if (!IsSeatApi(team.Kind) || string.IsNullOrWhiteSpace(team.BaseUrl)) return null;
            using var robot = new SeatApiRobot(team.Name, team.BaseUrl) { BearerToken = team.BearerToken };
            var session = new SeatApiSession(SeatApiSession.Match, eventName, team.Name, opponents.Name);
            var caps = await robot.GetCapabilitiesAsync(session, ct).ConfigureAwait(false);
            Sessions[team.Name] = Describe(session, caps);
            return caps.Preferred.Count > 0 ? caps : null;
        }

        /// <summary>The session line: the query asked (the server's own URL left out) and its <c>preferred</c>.</summary>
        internal static string Describe(SeatApiSession session, SeatApiCapabilities caps)
        {
            string query = Uri.UnescapeDataString(session.AppendTo(""));
            return $"GET /{query} -> " + (caps.Preferred.Count == 0
                ? "no preferred"
                : "preferred " + string.Join(" ", SeatApiSession.SystemParameters
                    .Where(caps.Preferred.ContainsKey).Select(p => $"{p}={caps.Preferred[p]}")));
        }

        internal static async Task<TeamSpec> ApplyOneAsync(TeamSpec team, TeamSpec opponents, SeatApiCapabilities caps, CancellationToken ct)
        {
            var notes = Notes[team.Name] = new List<string>();
            var reader = await ReaderOfAsync(opponents, ct).ConfigureAwait(false);
            var result = team;

            // Its own system: the other side must be able to read it.
            if (Wanted(caps, "ourSystem", notes) is { } system && !SeatApiCardNames.Same(system, team.SharedSystem ?? ""))
            {
                if (team.CardChosen)
                    notes.Add($"ourSystem={system} not used: {team.SharedSystem} was chosen for this match");
                else if (reader.ReadsSystem(system) is { } why)
                    notes.Add($"ourSystem={system} not used: {why}; it plays {team.SharedSystem ?? "its own default"}");
                else
                {
                    result = result with { SharedSystem = system, SystemName = SeatApiSystems.SystemFor(system) ?? team.SystemName };
                    notes.Add($"ourSystem={system} used (in place of {team.SharedSystem ?? "none"})");
                }
            }
            // Its own carding: likewise, judged against the system the other side now reads it with.
            if (Wanted(caps, "ourCarding", notes) is { } carding && !SeatApiCardNames.Same(carding, result.OurCarding ?? ""))
            {
                if (team.CardChosen)
                    notes.Add($"ourCarding={carding} not used: {team.SharedSystem} was chosen for this match; it plays {result.OurCarding}");
                else if (reader.ReadsCarding(carding, result.SystemName) is { } why)
                    notes.Add($"ourCarding={carding} not used: {why}; it plays {result.OurCarding ?? "its own default"}");
                else
                {
                    result = result with { SharedCarding = carding, OwnCarding = null };
                    notes.Add($"ourCarding={carding} used (in place of {team.OurCarding ?? "none"})");
                }
            }
            // How it reads the opponents: its own model, so whatever it lists.
            if (Wanted(caps, "theirSystem", notes) is { } theirs && !SeatApiCardNames.Same(theirs, opponents.SharedSystem ?? ""))
            {
                result = result with { ReadsOpponentsAsSystem = theirs };
                notes.Add($"theirSystem={theirs} used: it reads {opponents.Name} with it (they play {opponents.SharedSystem ?? "an unnamed system"})");
            }
            if (Wanted(caps, "theirCarding", notes) is { } theirCarding && !SeatApiCardNames.Same(theirCarding, team.TheirCardingFor(opponents) ?? ""))
            {
                result = result with { ReadsOpponentsAsCarding = theirCarding };
                notes.Add($"theirCarding={theirCarding} used: it reads {opponents.Name}'s leads and signals with it (they play {opponents.OurCarding ?? "an unnamed carding"})");
            }
            return result;
        }

        /// <summary>The preferred name for <paramref name="parameter"/>, in the spelling the server lists; null when none or unlisted (noted).</summary>
        private static string? Wanted(SeatApiCapabilities caps, string parameter, List<string> notes)
        {
            if (!caps.Preferred.TryGetValue(parameter, out var name)) return null;
            if (caps.Listed(parameter, name) is { } listed) return listed;
            notes.Add($"{parameter}={name} not used: its own GET / does not list it");
            return null;
        }

        private static bool IsSeatApi(SeatRobotKind kind)
            => kind is SeatRobotKind.Lia or SeatRobotKind.Ben or SeatRobotKind.RoboBridge or SeatRobotKind.BboBen or SeatRobotKind.BridgeBaron or SeatRobotKind.SeatApi;

        /// <summary>What the other side can read a robot with: null from a check means it can.</summary>
        private sealed record Reader(string Name, SeatRobotKind Kind, SeatApiCapabilities Caps)
        {
            public string? ReadsSystem(string card)
            {
                if (Kind == SeatRobotKind.BrillService)
                {
                    if (SeatApiSystems.SystemFor(card) == null) return $"Brill has no model of {card}";
                    if (Caps.SupportsSystems && SeatApiCardNames.Advertised(card, Caps.ReadsSystems) == null)
                        return $"{Name}'s server does not carry a model of {card}";
                    return null;
                }
                return SeatApiCardNames.Advertised(card, Caps.ReadsSystems) == null ? $"{Name} does not list it under readsSystems" : null;
            }

            /// <summary>A Brill side reads leads and signals by the carding of the system it reads the robot with.</summary>
            public string? ReadsCarding(string card, string readWithSystem)
            {
                if (Kind == SeatRobotKind.BrillService)
                    return string.Equals(SeatApiSystems.SystemFor(card), readWithSystem, StringComparison.OrdinalIgnoreCase)
                        ? null
                        : $"Brill reads its leads and signals with the carding of {SeatApiSystems.SharedNameFor(readWithSystem) ?? readWithSystem}";
                return SeatApiCardNames.Advertised(card, Caps.Cardings) == null ? $"{Name} does not list it under cardings" : null;
            }
        }

        private static async Task<Reader> ReaderOfAsync(TeamSpec team, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(team.BaseUrl))
                return new Reader(team.Name, team.Kind, SeatApiCapabilities.None);
            using var robot = new SeatApiRobot(team.Name, team.BaseUrl) { BearerToken = team.BearerToken };
            return new Reader(team.Name, team.Kind, await robot.GetCapabilitiesAsync(ct).ConfigureAwait(false));
        }
    }
}
