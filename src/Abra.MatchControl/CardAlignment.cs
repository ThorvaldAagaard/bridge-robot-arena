using SeatApi;

namespace Abra.MatchControl
{
    /// <summary>
    /// What an engine's <c>GET /</c> says about reading the opponents: its <c>readsSystems</c> as listed (null = it
    /// lists none, or was never reached) and <c>Players</c>: it learns the opponents' card from the players' names, as
    /// Abra.TmSeatApi does. Not simply its <c>"players": true</c>: see <see cref="EngineCards.ReadsOf"/>.
    /// </summary>
    public sealed record EngineReads(IReadOnlyList<string>? ReadsSystems, bool Players, IReadOnlyList<string>? Cardings = null);

    /// <summary>
    /// How one team reads the other's card. <see cref="Told"/> is the name the reader is given (a card or
    /// generic name it lists, a Systems/&lt;name&gt; for Brill, or the robot its tables read); <see
    /// cref="Quality"/> is one of:
    /// <list type="bullet">
    /// <item><c>exact</c>: it reads the card itself;</item> <item><c>nearest</c>: a card further down the card's
    /// nearest chain (carding.json <c>"nearest"</c>);</item> <item><c>generic</c>: only the card's generic
    /// system (21GF, SAYC, ...);</item> <item><c>none</c>: nothing it reads fits, so it reads the team as an
    /// unknown opponent (its own default);</item> <item><c>table</c>: the team plays its default card and the
    /// reader's own table for that robot decides (the launchers', BEN's, Lia's, ...), as before ;</item>
    /// <item><c>unchecked</c>: sent without knowing what the reader lists (BBO's servers).</item>
    /// </list>
    /// </summary>
    public sealed record CardReading(string Reader, string Opponent, string Card, bool Chosen, string? Told, string? Robot, string Quality, string How)
    {
        /// <summary>Below exact and not the reader's own table: worth a confirmation before a match is queued.</summary>
        public bool Weak => Quality is "nearest" or "generic" or "none";

        public override string ToString() => $"{Reader} reads {Opponent}'s {Card}: {Quality} -- {How}";
    }

    /// <summary>
    /// The alignment of for a reader and the card its opponents play, the best name the reader can be told --
    /// the card itself, else the first card of its nearest chain the reader lists, else its generic system, else
    /// nothing. Used by <see cref="TeamArguments.For"/> to tell the reader (for a chosen card), and by
    /// /api/check, the Accept dialog and the tournaments' queue to show how each side reads the other.
    /// </summary>
    public static class CardAlignment
    {
        /// <summary>
        /// Each card's nearest chain (carding.json <c>"nearest"</c>, SeatApiCardFiles.NearestChains), set at start-up
        /// from the Systems/ folder published beside Match Control. Empty by default: only the card itself.
        /// </summary>
        public static Func<string, IReadOnlyList<string>> Nearest { get; set; } = _ => Array.Empty<string>();

        /// <summary>The names to try for a card, in order: the card, its nearest chain, its generic family, then the system in its name.</summary>
        public static List<string> PathOf(string card)
        {
            var path = new List<string> { card };
            foreach (var step in Nearest(SeatApiCardNames.CardOrSelf(card)))
                if (!path.Contains(step, StringComparer.OrdinalIgnoreCase)) path.Add(step);
            if (SeatApiCardNames.Family(card) is { } family && !path.Contains(family, StringComparer.OrdinalIgnoreCase)) path.Add(family);
            // A card no table knows yet (a robot's new system) still says its system in its name: BridgeCup-21GF is a 2/1.
            if (!path.Any(SeatApiCardNames.GenericSystems.Contains) && SeatApiCardNames.GenericByName(card) is { } generic) path.Add(generic);
            return path;
        }

        /// <summary>
        /// The first name on the card's path that <paramref name="lookup"/> answers for, with how good it is; (null,
        /// null, "none") when none does.
        /// </summary>
        public static (string? Found, string? Step, string Quality) Walk(string card, Func<string, string?> lookup)
        {
            var path = PathOf(card);
            for (int i = 0; i < path.Count; i++)
                if (lookup(path[i]) is { } found)
                    return (found, path[i], i == 0 ? "exact" : SeatApiCardNames.GenericSystems.Contains(path[i]) ? "generic" : "nearest");
            return (null, null, "none");
        }

        /// <summary>
        /// A name in a reader's list: exactly as listed, or (for a card name) by its old alias. A generic name is
        /// matched only as itself, so SAYC never picks Robo-Sayc.
        /// </summary>
        public static string? Listed(string name, IReadOnlyList<string> list)
            => SeatApiCardNames.GenericSystems.Contains(name)
                ? list.FirstOrDefault(l => string.Equals(l, name, StringComparison.OrdinalIgnoreCase))
                : SeatApiCardNames.Advertised(name, list);

        /// <summary>
        /// <see cref="Listed"/> for an Abra.TmSeatApi robot. Those list robots' cards, not the generic SAYC, so SAYC is told as
        /// Robo-Sayc. Without it they read a SAYC card by the players' names: as the robot's default, often a 2/1.
        /// </summary>
        public static string? ListedByTmRobot(string name, IReadOnlyList<string> list)
            => Listed(name, list) ?? (string.Equals(name, "SAYC", StringComparison.OrdinalIgnoreCase) ? Listed("Robo-Sayc", list) : null);

        /// <summary>The robot the robot-keyed tables read a card as, walking the card's path.</summary>
        public static (string? Robot, string? Step, string Quality) RobotFor(string card)
        {
            var (robot, step, quality) = Walk(card, SeatApiCardNames.RobotForCard);
            return (robot, step, quality);
        }

        /// <summary>
        /// How <paramref name="reader"/> reads <paramref name="opponent"/> entered with <paramref name="opponentCard"/>
        /// (null or its default = its default card). <paramref name="reads"/>: what the reader's GET / said.
        /// </summary>
        public static CardReading For(EngineDef reader, EngineDef opponent, string? opponentCard, EngineReads reads)
        {
            string? chosen = TeamArguments.Chosen(opponent, opponentCard);
            string card = chosen ?? TeamArguments.SharedNameOf(opponent);
            CardReading R(string? told, string? robot, string quality, string how)
                => new(reader.Name, opponent.Name, card, chosen != null, told, robot, quality, how);

            if (reader.Kind == "brill")
            {
                if (chosen == null)
                    return R($"Systems/{opponent.System ?? "Brill"}", null, "exact", $"Brill reads it with Systems/{opponent.System ?? "Brill"}, its model of {opponent.Name}");
                var (system, step, q) = Walk(card, SeatApiSystems.SystemFor);
                return system != null
                    ? R($"Systems/{system}", null, q, $"Brill reads it with Systems/{system}" + (q == "exact" ? "" : $" (its model of {step})"))
                    : R($"Systems/{opponent.System}", null, "none", $"Brill has no model of {card} or its nearest cards; it reads it with Systems/{opponent.System}, {opponent.Name}'s default");
            }
            string mode = TeamArguments.ReadsBy(reader, opponent, reads);
            if (mode == "forced")
                return R(TeamArguments.ForcedName(card), null, "unchecked", $"sent theirSystem={TeamArguments.ForcedName(card)} (its server lists nothing; it ignores it today)");

            // Abra.TmSeatApi (players): the players' names pick the robot for its launcher's tables, unless the card was
            // chosen -- then opponentCard, the nearest card it lists, says whom to read.
            if (reads.Players)
            {
                if (chosen == null)
                    return R(null, TeamArguments.Robot(opponent), "table", $"reads {TeamArguments.Robot(opponent)} by the players' names (its own table for that robot)");
                if (reads.ReadsSystems is { } tmList)
                {
                    var (told, step, q) = Walk(card, n => ListedByTmRobot(n, tmList));
                    return told != null
                        ? R(told, SeatApiCardNames.RobotForCard(told), q, $"told opponentCard={told}" + (q == "exact" ? "" : $" (nearest it lists to {card})") + $": its launcher reads {SeatApiCardNames.RobotForCard(told) ?? told}")
                        : R(null, TeamArguments.Robot(opponent), "none", $"it lists nothing near {card}; it reads {TeamArguments.Robot(opponent)} by the players' names");
                }
            }

            // A server that lists what it reads, told by card name (an author's server, BEN, BBA ZBridge, BBA-SeatApi).
            if (reads.ReadsSystems is { } list && mode is "none" or "ben" or "bba" or "bbaseat")
            {
                if (chosen == null && mode != "none")
                    return R(null, TeamArguments.Robot(opponent), "table", $"told by its table for {opponent.Name}");
                // The opponent's own card, if this one lists it, is closer than the robot it is read as.
                if (chosen == null && opponent.KnownAs != null)
                    foreach (string? itsOwn in new[] { opponent.DescribedBy, TeamArguments.AdvertisedDefault(opponent) })
                        if (itsOwn != null && Listed(itsOwn, list) is { } as_)
                            return new(reader.Name, opponent.Name, itsOwn, false, as_, null, "exact", $"told theirSystem={as_}");
                // Bridge Pro and Kinjal are read as BBA, but BEN lists a card nearer to theirs (OpponentCards.BenReadName). BENCB is BEN's server.
                if (chosen == null && reader.KnownAs is "BEN" or "BENCB" && opponent.KnownAs is "BridgePro" or "Kinjal"
                    && TeamArguments.BenReadName(opponent) is { } nearer && Listed(nearer, list) is { } nearest)
                    return R(nearest, null, "nearest", $"told theirSystem={nearest} (the nearest it lists to {opponent.Name}'s own card)");
                var (told, step, q) = Walk(card, n => Listed(n, list));
                return told != null
                    ? R(told, null, q, $"told theirSystem={told}" + (q == "exact" ? "" : $" (the nearest it lists to {card})"))
                    : R(null, null, "none", $"it lists nothing near {card}: it is told nothing and reads it as an unknown opponent");
            }

            // Robot-keyed tables (Lia, RoboBridge, Pidgin, Creole; BEN and the BBAs when their list is not known).
            if (mode is "lia" or "robobridge" or "pidgin" or "creole" or "ben" or "bba" or "bbaseat")
            {
                if (chosen == null)
                    return R(null, TeamArguments.Robot(opponent), "table", $"told by its table for {TeamArguments.Robot(opponent)}");
                var (robot, step, q) = RobotFor(card);
                return robot != null
                    ? R(null, robot, q, $"told by its table for {robot}" + (q == "exact" ? "" : $" (the robot of {step}, the nearest card to {card})"))
                    : R(null, TeamArguments.Robot(opponent), "none", $"no robot plays {card} or its nearest cards; told by its table for {TeamArguments.Robot(opponent)}");
            }

            return R(null, null, "none", "its GET / lists no readsSystems: it is not told the opponents' card");
        }
    }
}
