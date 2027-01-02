namespace SeatApi
{
    /// <summary>
    /// The Seat Robot API's system and carding names (the Seat Robot API section 3): a robot's system is named
    /// after its BBA convention card, and its carding by the same name (<c>carding/&lt;name&gt;.json</c>). A
    /// robot with no card keeps its own name (<c>Pidgin</c>).
    /// <para>
    /// The names used before the card names -- <c>BRILL:OWN</c>, <c>21GF-GIB</c>, <c>MICROBRIDGE:OWN</c>, ... -- stay
    /// valid as ALIASES: a server of ours accepts either, and a client sends whichever spelling the server
    /// advertises (<see cref="Advertised"/>), so a robot server that lists only the old names keeps working.
    /// </para>
    /// </summary>
    public static class SeatApiCardNames
    {
        /// <summary>Card name -> the old names that mean the same system.</summary>
        public static IReadOnlyList<(string Card, string[] Aliases)> All { get; } = new (string, string[])[]
        {
            // Brill's own 2/1 card. Named "Brill" until 2026-12-04: Brill will play more than one system, each a
            // card of its own, so the card is named for its system as the robots' are (BEN-21GF, LIA-21GF).
            ("Brill-21GF", new[] { "Brill", "BRILL:OWN" }),
            ("GIB-BBO", new[] { "21GF-GIB" }),
            // 2/1 game forcing with no robot's specifics: a copy of BBA-21GF.bbsa (2026-12-03). Until then
            // "21GF" was BEN-21GF's old name, so a robot described as 2/1 was read as BEN.
            ("21GF", Array.Empty<string>()),
            ("BEN-21GF", Array.Empty<string>()),
            // SAYC with no robot's specifics (SAYC.bbsa); BEN-SAYC is its old name. Until 2026-12-24 the bare "SAYC" was
            // Robo-Sayc's old name, so a robot's own SAYC card was compared with RoboBridge's.
            ("SAYC", new[] { "BEN-SAYC" }),
            ("Robo-Sayc", Array.Empty<string>()),
            // Ray's Bridge Game's own card since 2026-12-06 (read as BBA-Sayc / Robo-Sayc before): its rules file
            // is a plain SAYC with Stayman, Jacoby, weak twos, strong 2C and RKC, and none of BBA-Sayc's extras.
            ("Rays-Sayc", Array.Empty<string>()),
            ("Shark-Sayc", new[] { "SHARK:SHARK" }),
            ("MicroBridge", new[] { "MICROBRIDGE:OWN" }),
            // WBridge5 plays SEF: 2/1 forcing one round, not game forcing (its WCBC cards 2016-2019), so its
            // card is WBridge5-Sayc. It has no old name: WBridge5-21GF and WBRIDGE5:OWN are withdrawn and
            // accepted nowhere. A 2/1 card for WBridge5 would need an INI of its own first.
            ("WBridge5-Sayc", Array.Empty<string>()),
            ("Pidgin", new[] { "PIDGIN:OWN" }),
            ("BRL-Sayc", new[] { "BRL:OWN" }),
            ("QPlus-21GF", new[] { "QPLUS:OWN" }),
            ("Meadowlark", new[] { "MEADOWLARK:OWN" }),
            // Blue Chip Bridge (dailies only, its own Five-card Majors): its image plays BLUECHIP:OWN (TM_PLAYS), and
            // without this alias GET /cc could not find BlueChip-Sayc.bbsa for it (404, 2026-12-07).
            ("BlueChip-Sayc", new[] { "BLUECHIP:OWN" }),
        };

        /// <summary>
        /// The reserved generic system names (the Seat Robot API section 3, "Generic names"): a system, not a
        /// robot's card. 21GF and SAYC are also cards of their own that no robot is named for.
        /// </summary>
        public static readonly IReadOnlySet<string> GenericSystems =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "21GF", "SAYC", "ACOL", "SEF", "PRECISION", "POLISH" };

        /// <summary>
        /// The robot the robot-keyed opponent tables read a card as (the launchers' tables,
        /// Shared/OpponentCards.cs and Abra.TmSeatApi): keyed by CARD name. Moved here from Abra.TmSeatApi's
        /// SharedNames (2026-12-10) so Match Control can name the robot for a card an opponent was entered with.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> RobotOfCard = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Brill-21GF"] = "Brill",
            ["GIB-BBO"] = "GIB",
            ["Creole"] = "Creole",
            ["Rusty"] = "Rusty",
            ["BEN-21GF"] = "BEN",
            ["BBA-21GF"] = "BBA",
            // The generic 2/1 card, 21GF.bbsa, is a copy of BBA-21GF.bbsa: the launchers' tables give BBA's card
            // for it. Until 2026-12-03 "21GF" was BEN-21GF's old name and stood for BEN.
            ["21GF"] = "BBA",
            ["BBA-ZBridge"] = "BBAZBridge",
            ["LIA-21GF"] = "Lia",
            ["Robo-Sayc"] = "RoboBridge",
            // The generic SAYC card is no robot's; the tables have none for it and read it as RoboBridge.
            ["SAYC"] = "RoboBridge",
            ["Rays-Sayc"] = "RaysBridgeGame",
            ["Shark-Sayc"] = "PowerShark",
            ["MicroBridge"] = "MicroBridge",
            ["WBridge5-Sayc"] = "WBridge5",
            ["Pidgin"] = "Pidgin",
            ["BRL-Sayc"] = "BRL",
            ["QPlus-21GF"] = "QPlus",
            ["Meadowlark"] = "Meadowlark",
        };

        /// <summary>The robot <see cref="RobotOfCard"/> reads a card or its old alias as; null for a card it has none for.</summary>
        public static string? RobotForCard(string name)
            => RobotOfCard.TryGetValue(CardOrSelf(name.Trim()), out var robot) ? robot : null;

        /// <summary>The card name for <paramref name="name"/>, a card name or an alias; null for a name in neither.</summary>
        public static string? Card(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            foreach (var (card, aliases) in All)
                if (string.Equals(card, name, StringComparison.OrdinalIgnoreCase)
                    || aliases.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase)))
                    return card;
            return null;
        }

        /// <summary>The card name for a name, or the name itself when it is not in the table.</summary>
        public static string CardOrSelf(string name) => Card(name) ?? name;

        /// <summary>The old names of a card name (or of an alias: its card's other names); empty when it has none.</summary>
        public static IReadOnlyList<string> AliasesOf(string name)
            => All.FirstOrDefault(n => string.Equals(n.Card, Card(name), StringComparison.Ordinal)).Aliases ?? Array.Empty<string>();

        /// <summary>The first old name of a card name: for a server that cannot be asked what it lists. The name itself when it has none.</summary>
        public static string OldName(string name) => AliasesOf(name) is { Count: > 0 } a ? a[0] : name;

        /// <summary>Whether two names are the same system: equal (ignoring case), or a card name and its alias.</summary>
        public static bool Same(string a, string b)
            => string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
               || (Card(a) is { } ca && string.Equals(ca, Card(b), StringComparison.Ordinal));

        /// <summary>
        /// <paramref name="name"/> as <paramref name="advertised"/> spells it: the name itself if listed, else
        /// the listed card name or alias of the same system; null when the list has neither.
        /// </summary>
        public static string? Advertised(string name, IEnumerable<string> advertised)
        {
            var list = advertised as IReadOnlyCollection<string> ?? advertised.ToList();
            return list.FirstOrDefault(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase))
                ?? list.FirstOrDefault(a => Same(a, name));
        }

        /// <summary>
        /// The generic system a card named <c>&lt;Robot&gt;-&lt;System&gt;</c> says it is (<c>BridgeCup-21GF</c> -> <c>21GF</c>); null when
        /// the name does not end in a system. Only a guess, since a name can mislead: WBridge5-Sayc plays SEF.
        /// </summary>
        public static string? GenericByName(string? name)
        {
            int dash = name?.LastIndexOf('-') ?? -1;
            if (dash <= 0) return null;
            string system = name![(dash + 1)..].Trim().ToUpperInvariant();
            return system == "POLISHCLUB" ? "POLISH" : GenericSystems.Contains(system) ? system : null;
        }

        /// <summary>Old name -> card name, for a server's <c>GET /</c> (<c>aliases</c>).</summary>
        public static IReadOnlyDictionary<string, string> AliasMap(IEnumerable<string> cards)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var card in cards)
                foreach (var alias in AliasesOf(card))
                    map[alias] = Card(card)!;
            return map;
        }
    }
}
