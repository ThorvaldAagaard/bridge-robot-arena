namespace SeatApi;

/// <summary>
/// Brill.Service as a Seat Robot API server for systems and carding (the Seat Robot API section 3, "Systems and
/// carding", and section 4, <c>GET /</c>): which shared names it advertises, and how a request's relative
/// <c>ourSystem</c> / <c>theirSystem</c> / <c>ourCarding</c> / <c>theirCarding</c> become the service's own
/// per-pair <c>nsSystem</c> / <c>ewSystem</c>.
/// <para>
/// <c>playsSystems</c> are the shared names of the systems Brill BIDS with (system.json <c>"bids": true</c>);
/// <c>readsSystems</c> are the shared names of every system this host can read an opponent with. Only names
/// whose system this host actually carries are advertised, and a name that is not advertised is refused
/// with 400 -- the spec forbids a silent fallback.
/// </para>
/// </summary>
public static class SeatApiSystems
{
    /// <summary>
    /// Shared name -> the <c>Systems/&lt;name&gt;</c> Brill bids or reads it with. The shared names are the
    /// robots' BBA card names (the Seat Robot API section 3); the names used before them (<c>BRILL:OWN</c>,
    /// <c>21GF-GIB</c>, ...) are accepted as aliases (Shared/SeatApiCardNames.cs) and listed in <c>GET /</c>
    /// <c>aliases</c>. Where one name covers several robots (<c>Robo-Sayc</c> / <c>SAYC</c>: RoboBridge, Ray's)
    /// the model is the one Abra.TmSeatApi's SharedNames tells the engines the name stands for, so the two
    /// servers agree. The generic <c>21GF</c> is the card <c>21GF.bbsa</c>, a copy of <c>BBA-21GF.bbsa</c>, so
    /// it is read with BBA's model; it is listed after BBA-21GF so that BBA's own name is BBA-21GF.
    /// </summary>
    public static readonly IReadOnlyList<(string Shared, string System)> Names = new[]
    {
        ("Brill-21GF", "Brill"),
        ("GIB-BBO", "BBOGib"),
        ("BEN-21GF", "BEN-21GF"),
        ("BBA-21GF", "BBA"),
        ("21GF", "BBA"),
        ("BBA-ZBridge", "BBAZBridge"),
        ("LIA-21GF", "Lia"),
        ("Robo-Sayc", "RoboBridge"),
        // The generic SAYC card has no model of its own: read with RoboBridge's. Listed after it, so RoboBridge's name stays Robo-Sayc.
        ("SAYC", "RoboBridge"),
        ("Rays-Sayc", "RaysBridgeGame"),
        ("Shark-Sayc", "Shark"),
        ("MicroBridge", "MicroBridge"),
        ("WBridge5-Sayc", "WBridge5"),
        ("Pidgin", "Pidgin"),
        ("BRL-Sayc", "BRL"),
        // BRL's strong pass (dealer's Pass = an opening hand, 1C = weak). No card describes it, so the name is the robot's own.
        ("BRL-StrongPass", "StrongPass"),
        ("QPlus-21GF", "QPlus"),
        ("Meadowlark", "Meadowlark"),
        // CardBot's default card (2026-12-15): distilled from 11M of its author's auctions; read with BEN-21GF,
        // its nearest, before that.
        ("CardBot-RL", "CardBot-RL"),
    };

    /// <summary>The system a shared name (a card name or its old alias) is read or bid with; null for a name not in <see cref="Names"/>.</summary>
    public static string? SystemFor(string sharedName)
    {
        string name = SeatApi.SeatApiCardNames.CardOrSelf(sharedName);
        return Names.FirstOrDefault(n => string.Equals(n.Shared, name, StringComparison.OrdinalIgnoreCase)).System;
    }

    /// <summary>The shared (card) name of a system; null when it has none.</summary>
    public static string? SharedNameFor(string system)
        => Names.FirstOrDefault(n => string.Equals(n.System, system, StringComparison.OrdinalIgnoreCase)).Shared;

    /// <summary>What <c>GET /</c> advertises.</summary>
    public sealed record Capabilities(
        IReadOnlyList<string> PlaysSystems,
        IReadOnlyList<string> ReadsSystems,
        IReadOnlyList<string> Cardings,
        IReadOnlyDictionary<string, string> Defaults)
    {
        /// <summary>Old name -> card name for every advertised name that has one (<c>GET /</c> <c>aliases</c>).</summary>
        public IReadOnlyDictionary<string, string> Aliases => SeatApi.SeatApiCardNames.AliasMap(ReadsSystems);
    }

    /// <param name="hostSystems">Every system this host can load (loaded at startup or a *.system.bin beside it).</param>
    /// <param name="bids">Whether Brill bids with a system (system.json "bids").</param>
    /// <param name="hasCarding">Whether a system's carding is one this host can PLAY: Brill's own (the base
    /// config), or a system whose carding.json SystemCarding loaded.</param>
    /// <param name="defaultSystem">What both sides play when a request names no system: the startup system.</param>
    /// <param name="dedicatedSystem">BRILL_PRIMARY_SYSTEM: a host that serves only that system on both sides.</param>
    public static Capabilities For(IEnumerable<string> hostSystems, Func<string, bool> bids, Func<string, bool> hasCarding,
        string defaultSystem, string? dedicatedSystem)
    {
        var host = new HashSet<string>(hostSystems, StringComparer.OrdinalIgnoreCase);
        bool Serves(string system) => host.Contains(system)
            && (dedicatedSystem == null || string.Equals(system, dedicatedSystem, StringComparison.OrdinalIgnoreCase));

        var reads = Names.Where(n => Serves(n.System)).Select(n => n.Shared).ToList();
        var plays = Names.Where(n => Serves(n.System) && bids(n.System)).Select(n => n.Shared).ToList();
        var cardings = Names.Where(n => Serves(n.System) && bids(n.System) && hasCarding(n.System)).Select(n => n.Shared).ToList();

        var defaults = new Dictionary<string, string>();
        if (SharedNameFor(dedicatedSystem ?? defaultSystem) is { } own)
        {
            defaults["ourSystem"] = own;
            defaults["theirSystem"] = own;
            if (cardings.Contains(own)) { defaults["ourCarding"] = own; defaults["theirCarding"] = own; }
        }
        return new Capabilities(plays, reads, cardings, defaults);
    }

    /// <summary>
    /// A request's systems in the service's own terms. <see cref="Error"/> set: answer 400 with it.
    /// <see cref="NsSystem"/> null: the request named none of the four parameters and is left as it is.
    /// <see cref="CardingSystem"/>: the system whose carding our seats play, when <c>ourCarding</c> names
    /// one other than the carding that goes with our system; null to card by our system as usual.
    /// </summary>
    public sealed record Translation(string? NsSystem, string? EwSystem, string? CardingSystem, string? Error)
    {
        public static readonly Translation Unchanged = new(null, null, null, null);
        public static Translation Fail(string error) => new(null, null, null, error);
    }

    public static readonly string[] Parameters = { "ourSystem", "theirSystem", "ourCarding", "theirCarding" };

    /// <summary>
    /// What Brill answers as <c>preferred</c> to a <c>GET /</c> that names the session (the Seat Robot API
    /// section 4, "The session you are asked about"). Built up in order, a later step winning:
    /// <list type="number">
    /// <item>its own defaults: <c>ourSystem</c> and <c>ourCarding</c> (<see cref="Capabilities.Defaults"/>);</item>
    /// <item><c>theirSystem</c>: the card it reads that the opponents' name names -- the card itself
    ///   (<c>Pidgin</c>, <c>Meadowlark</c>), or the one card starting <c>&lt;name&gt;-</c> (<c>BEN</c> -&gt;
    ///   <c>BEN-21GF</c>); none when that is not exactly one;</item>
    /// <item><paramref name="forOpponents"/>: the configured names for those opponents
    ///   (<c>SeatApi:Preferred:opponents:&lt;name&gt;</c>);</item>
    /// <item><paramref name="forEvent"/>: the configured names for the event type (appsettings
    ///   <c>SeatApi:Preferred:&lt;eventType&gt;</c>) -- at the daily the Brill seats play GIB-BBO whoever
    ///   the opponents are.</item>
    /// </list>
    /// A name this server does not list for its parameter is dropped, so <c>preferred</c> never names one a
    /// request would be refused for. No <c>theirCarding</c> unless configured: Brill reads every side's signals
    /// by its own carding today.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Preferred(Capabilities caps, string? opponents,
        IReadOnlyDictionary<string, string>? forEvent = null, IReadOnlyDictionary<string, string>? forOpponents = null)
    {
        var result = new Dictionary<string, string>();
        foreach (var key in new[] { "ourSystem", "ourCarding" })
            if (caps.Defaults.TryGetValue(key, out var d)) result[key] = d;
        if (OpponentsCard(opponents, caps.ReadsSystems) is { } card) result["theirSystem"] = card;
        foreach (var source in new[] { forOpponents, forEvent })
            foreach (var (key, value) in source ?? new Dictionary<string, string>())
                if (Parameters.Contains(key) && !string.IsNullOrWhiteSpace(value)) result[key] = value.Trim();

        var listed = new Dictionary<string, string>();
        foreach (var key in Parameters)
        {
            if (!result.TryGetValue(key, out var name)) continue;
            var names = key switch { "ourSystem" => caps.PlaysSystems, "theirSystem" => caps.ReadsSystems, _ => caps.Cardings };
            if (SeatApi.SeatApiCardNames.Advertised(name, names) is { } spelled) listed[key] = spelled;
        }
        return listed;
    }

    /// <summary>The card in <paramref name="reads"/> the opponents' name names; null when none or several.</summary>
    public static string? OpponentsCard(string? opponents, IReadOnlyList<string> reads)
    {
        if (string.IsNullOrWhiteSpace(opponents)) return null;
        string name = opponents.Trim();
        if (SeatApi.SeatApiCardNames.Advertised(name, reads) is { } own) return own;
        var prefixed = reads.Where(r => r.StartsWith(name + "-", StringComparison.OrdinalIgnoreCase)).ToList();
        return prefixed.Count == 1 ? prefixed[0] : null;
    }

    /// <summary>HttpContext.Items key carrying <see cref="Translation.CardingSystem"/> to the play-config builder.</summary>
    public const string CardingSystemItemKey = "SeatApi.CardingSystem";

    /// <summary>
    /// Turns <c>ourSystem</c> / <c>theirSystem</c> (relative to <c>seat</c>, the side being asked; under the
    /// dummy convention that is declarer's side) into <c>nsSystem</c> / <c>ewSystem</c>. An absent one takes
    /// <see cref="Capabilities.Defaults"/>. <c>theirCarding</c> is checked against the advertised names but does
    /// not change the play: Brill reads every side's signals by its own carding today.
    /// </summary>
    public static Translation Translate(Func<string, string?> query, Capabilities caps)
    {
        string? Get(string key) => query(key) is { Length: > 0 } v ? v.Trim() : null;
        string? ours = Get("ourSystem"), theirs = Get("theirSystem");
        string? ourCarding = Get("ourCarding"), theirCarding = Get("theirCarding");
        if (ours == null && theirs == null && ourCarding == null && theirCarding == null) return Translation.Unchanged;

        if (Get("nsSystem") != null || Get("ewSystem") != null)
            return Translation.Fail("Give either ourSystem/theirSystem (relative to seat) or nsSystem/ewSystem, not both.");

        string? seat = Get("seat")?.ToUpperInvariant();
        if (seat is not ("N" or "E" or "S" or "W"))
            return Translation.Fail("ourSystem/theirSystem/ourCarding/theirCarding are relative to 'seat', which is missing or unreadable.");

        // A card name or its old alias (21GF-GIB for GIB-BBO): either is accepted.
        static bool Lists(IReadOnlyList<string> names, string name) => SeatApi.SeatApiCardNames.Advertised(name, names) != null;
        if (ours != null && !Lists(caps.PlaysSystems, ours))
            return Translation.Fail($"ourSystem '{ours}' is not one this server plays (GET / playsSystems: {string.Join(", ", caps.PlaysSystems)}).");
        if (theirs != null && !Lists(caps.ReadsSystems, theirs))
            return Translation.Fail($"theirSystem '{theirs}' is not one this server reads (GET / readsSystems: {string.Join(", ", caps.ReadsSystems)}).");
        if (ourCarding != null && !Lists(caps.Cardings, ourCarding))
            return Translation.Fail($"ourCarding '{ourCarding}' is not one this server plays (GET / cardings: {string.Join(", ", caps.Cardings)}).");
        if (theirCarding != null && !Lists(caps.Cardings, theirCarding))
            return Translation.Fail($"theirCarding '{theirCarding}' is not one this server reads (GET / cardings: {string.Join(", ", caps.Cardings)}).");

        ours ??= caps.Defaults.GetValueOrDefault("ourSystem");
        theirs ??= caps.Defaults.GetValueOrDefault("theirSystem");
        if (ours == null || theirs == null)
            return Translation.Fail("This server has no default system to play for an absent ourSystem/theirSystem.");

        string ourSystem = SystemFor(ours)!, theirSystem = SystemFor(theirs)!;
        string? cardingSystem = ourCarding != null && SystemFor(ourCarding) is { } c
            && !string.Equals(c, ourSystem, StringComparison.OrdinalIgnoreCase) ? c : null;

        bool weAreNs = seat is "N" or "S";
        return new Translation(weAreNs ? ourSystem : theirSystem, weAreNs ? theirSystem : ourSystem, cardingSystem, null);
    }
}
