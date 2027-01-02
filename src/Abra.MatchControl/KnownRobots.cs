namespace Abra.MatchControl
{
    /// <summary>
    /// A robot ABRA knows, so that one added on the page Robots is told about its opponents, and they about it, with no settings.
    /// </summary>
    /// <param name="Name">Its name in the opponent tables (OpponentCards.cs, TmRobotSeating.cs).</param>
    /// <param name="ReadAs">The robot whose system it plays, for opponents that do not know it by its own name; null = itself.</param>
    /// <param name="Reads">How it is told about an opponent (EngineCatalog's read modes). "none" = by what its own GET / lists.</param>
    /// <param name="Plays">The system it plays unless another is chosen, where its own GET / names a different one; null = what it names.</param>
    /// <param name="Card">The card that describes it best, told to an opponent that lists it; null = the one it says it plays.</param>
    public sealed record KnownRobot(string Name, string? ReadAs = null, string Reads = "none", string? Plays = null, string? Card = null);

    public static class KnownRobots
    {
        private static readonly KnownRobot[] All =
        {
            new("Brill"), new("BEN"), new("Lia"), new("WBridge5"), new("PowerShark"), new("MicroBridge"), new("QPlus"),
            new("RaysBridgeGame"), new("GIB", Card: "GIB-21GF"), new("BlueChip"), new("Rusty"), new("Meadowlark"), new("DownTwo"),
            new("BBA", Plays: "BBA-21GF"),
            // BEN with another card player: in matches it bids BEN's own system too.
            new("BENCB", "BEN"),
            // They play GIB's 2/1 as BBO does.
            new("BrilliaNN", "BBOBen", Plays: "GIB-BBO"),
            new("MortyAI", "GIB"), new("MortyAINovel", "GIB", Card: "MortyAINovel"), new("Jethro", "GIB", Card: "Jethro"),
            new("Tenace", "GIB", Card: "Tenace"), new("OpenBridge", "GIB"), new("Redoublet", "GIB"), new("BridgeCaptain", "GIB"),
            new("Sid", "GIB"), new("BridgeCup", "GIB"),
            // Built on Creole, on GIB-BBO only. Read as BBO's own, so every table says GIB-BBO and none GIB 6.2.
            new("Contr52", "BBOBen"),
            new("CardBot", "BEN"),
            new("BBAZBridge", "BBA", "bba"),
            // It names its system 21GF: BBA's 2/1 with changes of its own.
            new("BridgePro", "BBA"),
            // By the same author; its card is close to Bridge Pro's (v1.2: eight settings differ, three of them leads).
            new("Kinjal", "BBA"),
            new("RoboBridge", null, "robobridge"),
            // These do not list the systems they read, or only under names of their own.
            new("Pidgin", null, "pidgin"), new("Creole", null, "creole"),
            // It plays Pidgin's system; what it reads is by its own list.
            new("Lundi", "Pidgin"),
            new("BRL", null, "forced"), new("BRL-StrongPass", null, "forced"),
            // It names its system STARK-PFSP: BRL's PFSP model, natural and near BRL's (2027-01-01; the strong pass before).
            new("Stark-AlphaBridge", "BRL"),
            // BEN with BRL's strong pass bidding and CardBot's card play. What it reads is by its own list.
            new("Muppet", "BRL-StrongPass", Card: "BRL-StrongPass"),
            // A system of its own: 1H shows spades, 1S hearts, 1C and 1NT are artificial. No other robot's card comes near it.
            new("BridgeDuo"),
            new("BBOBen", null, "forced"), new("BridgeBaron", null, "forced", Card: "BridgeBaron"),
        };

        /// <summary>What a robot calls itself in GET /, where that is not its name above.</summary>
        private static readonly Dictionary<string, string> Says = new(StringComparer.OrdinalIgnoreCase)
        {
            ["BRLRL"] = "BRL",
            ["BRL"] = "BRL-StrongPass",   // the model named BRL is the one with the strong pass; BRL-RL is the natural one
            ["PidginV4"] = "Pidgin",
            ["STARKAlphaBridgeG"] = "Stark-AlphaBridge",   // the letter is its engine generation
            ["STARKAlphaBridgeH"] = "Stark-AlphaBridge",
        };

        /// <summary>Names an operator may have given it.</summary>
        private static readonly Dictionary<string, string> Called = new(StringComparer.OrdinalIgnoreCase)
        {
            ["SharkBridge"] = "PowerShark", ["Shark"] = "PowerShark", ["QPlusBridge"] = "QPlus", ["BBASeatApi"] = "BBA", ["BRLWBridge"] = "BRL",
        };

        /// <summary>
        /// The robot at <paramref name="url"/>: by what it <paramref name="says"/> it is, else by the <paramref name="name"/> on the
        /// list. Null when it is none of these.
        /// </summary>
        public static KnownRobot? Find(string name, string? says, string url)
        {
            string said = Plain(says), called = Plain(name);
            var robot = Named(Says.GetValueOrDefault(said) ?? said) ?? Named(Called.GetValueOrDefault(called) ?? called);
            // The same server as BEN, asked for another card player.
            return robot?.Name == "BEN" && url.Contains("playEngine=BENCB", StringComparison.OrdinalIgnoreCase) ? Named("BENCB") : robot;
        }

        private static KnownRobot? Named(string name)
            => Plain(name) is { Length: > 0 } plain ? All.FirstOrDefault(r => Plain(r.Name).Equals(plain, StringComparison.OrdinalIgnoreCase)) : null;

        /// <summary>"BBO Ben", "BBO-Ben" and "BBOBen" are one name.</summary>
        private static string Plain(string? name) => new((name ?? "").Where(char.IsLetterOrDigit).ToArray());
    }
}
