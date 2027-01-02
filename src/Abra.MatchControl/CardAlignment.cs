using SeatApi;

namespace Abra.MatchControl
{
    /// <summary>
    /// What an engine's <c>GET /</c> says about reading the opponents: its <c>readsSystems</c> as listed (null = it lists none, or was
    /// never reached), and its <c>cardings</c>. <paramref name="Players"/>: an Abra.TmSeatApi robot, which picks the opponents' card
    /// from the players' names unless it is told one (<c>opponentCard</c>). <paramref name="Matches"/>: what was answered before.
    /// </summary>
    public sealed record EngineReads(IReadOnlyList<string>? ReadsSystems, bool Players, IReadOnlyList<string>? Cardings = null, CardMatches? Matches = null);

    /// <summary>
    /// How one team reads the other's card. <see cref="Told"/> is the name the reader is given; null = none. <see cref="Quality"/>:
    /// <list type="bullet">
    /// <item><c>exact</c>: it reads the card itself;</item>
    /// <item><c>saved</c>: as somebody answered for this reader and card (<see cref="CardMatches"/>);</item>
    /// <item><c>nearest</c>: a card the opponent's own server names as near to its card (<c>"nearest"</c>);</item>
    /// <item><c>generic</c>: only the general system in the card's name (21GF, SAYC, ...): to be confirmed;</item>
    /// <item><c>none</c>: nothing it lists fits: somebody must choose;</item>
    /// <item><c>unlisted</c>: it does not say what it reads, so there is nothing to choose from.</item>
    /// </list>
    /// </summary>
    public sealed record CardReading(string Reader, string Opponent, string Card, bool Chosen, string? Told, string Quality, string How)
    {
        /// <summary>Not settled: somebody is asked before the match is queued. A match queued without asking is played with <see cref="Told"/>.</summary>
        public bool Asks => Quality is "generic" or "none";

        /// <summary>What the question is filled in with: what was answered for the card with another reader, else the general system. Null = no idea.</summary>
        public string? Suggest { get; init; }

        public override string ToString() => $"{Reader} reads {Opponent}'s {Card}: {Quality} -- {How}";
    }

    /// <summary>
    /// The name a reader is told for the card its opponents play. No robot is known here: it comes from what the two servers say, and
    /// from what was answered before. Used by <see cref="TeamArguments.For"/>, and by the pages to show it and to ask.
    /// </summary>
    public static class CardAlignment
    {
        /// <summary>
        /// A name in a reader's list: exactly as listed, or (for a card name) by its old alias. A general name is matched only as
        /// itself, so SAYC never picks Robo-Sayc.
        /// </summary>
        public static string? Listed(string name, IReadOnlyList<string> list)
            => SeatApiCardNames.GenericSystems.Contains(name)
                ? list.FirstOrDefault(l => string.Equals(l, name, StringComparison.OrdinalIgnoreCase))
                : SeatApiCardNames.Advertised(name, list);

        /// <summary>The names of the card <paramref name="opponent"/> plays: the one its opponents are told (<see cref="EngineDef.ToldAs"/>), then its own.</summary>
        internal static List<string> NamesOf(EngineDef opponent, string? chosen)
        {
            if (chosen != null) return new() { chosen };
            string own = TeamArguments.SharedNameOf(opponent);
            return opponent.ToldAs is { Length: > 0 } told && !SeatApiCardNames.Same(told, own) ? new() { told, own } : new() { own };
        }

        /// <summary>
        /// How <paramref name="reader"/> reads <paramref name="opponent"/> entered with <paramref name="opponentCard"/>
        /// (null or its default = its default card). <paramref name="reads"/>: what the reader's GET / said.
        /// </summary>
        public static CardReading For(EngineDef reader, EngineDef opponent, string? opponentCard, EngineReads reads)
        {
            string? chosen = TeamArguments.Chosen(opponent, opponentCard);
            var names = NamesOf(opponent, chosen);
            string card = names[0];
            var matches = reads.Matches ?? CardMatches.None;
            CardReading R(string? told, string quality, string how, string? name = null) => new(reader.Name, opponent.Name, name ?? card, chosen != null, told, quality, how);

            if (reader.Kind == "brill")
            {
                string with = TeamArguments.ReadWith(opponent, chosen) ?? "Brill";
                return R($"Systems/{with}", chosen == null || SeatApiSystems.SystemFor(chosen) != null ? "exact" : "unlisted", $"Brill reads it with Systems/{with}");
            }

            var list = reads.ReadsSystems;
            // What was answered for this reader goes before everything: it may correct a match that looks exact.
            if (matches.Answer(reader.Name, card) is { } answer)
            {
                if (answer.Length == 0)
                    return R(null, "saved", reads.Players ? "goes by the opponents' names, as you chose" : "is told nothing, as you chose");
                if (list == null) return R(answer, "saved", $"told {answer}, as you wrote");
                // One it no longer lists would be refused: asked about again.
                if (Listed(answer, list) is { } still) return R(still, SeatApiCardNames.Same(still, card) ? "exact" : "saved", $"told {still}, as you chose");
            }
            if (list == null) return R(null, "unlisted", "does not say which cards it reads, so it is told nothing");

            foreach (string name in names)
                if (Listed(name, list) is { } itself) return R(itself, "exact", $"told {itself}", name);
            foreach (string name in names)
                foreach (string near in TeamArguments.StatedNearest(opponent, name))
                    if (Listed(near, list) is { } stated) return R(stated, "nearest", $"told {stated}, which {opponent.Name} says is near to {name}");
            string? suggest = names.SelectMany(matches.AnsweredFor).Select(other => Listed(other, list)).FirstOrDefault(l => l != null);
            foreach (string name in names)
                if (SeatApiCardNames.GenericByName(name) is { } system && Listed(system, list) is { } general)
                    return R(general, "generic", $"knows the card only as a general {general}") with { Suggest = suggest ?? general };
            return R(null, "none", reads.Players ? $"lists nothing like {card}: it goes by the opponents' names" : $"lists nothing like {card}: it is told nothing") with { Suggest = suggest };
        }
    }
}
