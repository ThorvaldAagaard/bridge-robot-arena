namespace SeatApi
{
    /// <summary>
    /// How each robot is told the system and card of the robot it MEETS, by the round robin's engine names
    /// (<c>Brill</c>, <c>WBridge5</c>, <c>BBOBen</c>, <c>MortyAI</c>, ...): the Seat Robot API names each server
    /// reads, BEN's opponent cards, Lia's per-request pair, Pidgin's and Creole's nearest names. The Table
    /// Manager robots' own tables (cards by compass side) stay in <see cref="TmRobotSeating"/>. <para>Two names
    /// per opponent where it matters: <c>name</c> is the engine itself (MortyAI), <c>robot</c> what it is read
    /// as elsewhere (GIB for MortyAI; Brill for every Brill.Service and BrilliaNN). Callers with no such
    /// distinction pass the same name twice.</para>
    /// </summary>
    public static class OpponentCards
    {
        /// <summary>BBA's round-robin card, as a system name.</summary>
        public const string BbaOwnSystem = "BBA-21GF";

        /// <summary>BBA ZBridge's own card in matches, in its /team playsSystems (author, 2026-11-30).</summary>
        public const string BbaZBridgeOwnSystem = "BBA-ZBridge";

        /// <summary>
        /// The card BBA reads <paramref name="opponent"/> with (TmRobotSeating.BbaCard, the table our BBA's
        /// launchers use), by name: "GIB-21GF.bbsa" is "GIB-21GF". No card there: BBA reads them with its own.
        /// BBA ZBridge's server lists Brill's card under its old name, <c>Brill</c> (readsSystems of 2026-11-29),
        /// and answers 400 to a name it does not list, so Brill-21GF is sent as Brill until it lists the new name.
        /// <para>The same holds for the cards added on 2026-12-06 (Rays-Sayc, Rusty): its image carries the cards of
        /// our 2026-12-01 deploy, so until the author takes the new ones it is sent the card it read those robots
        /// with before.</para>
        /// </summary>
        public static string BbaReadName(string opponent) => BbaCardName(opponent) switch
        {
            "Brill-21GF" => "Brill",
            // Rusty, Rays-Sayc and DownTwo-21GF are in BBA ZBridge's readsSystems since its image of 2026-12-10 (they were
            // sent GIB-BBO, BBA-Sayc and GIB-BBO before).
            "BridgeBaron" => "GIB-BBO",   // its own card since 2026-12-06; BBA ZBridge's image does not carry it yet
            "Pidgin" => "Natural",        // the same: Pidgin.bbsa (2026-12-06) is not in BBA ZBridge's image
            "Creole" => "GIB-BBO",        // the same: Creole.bbsa (2026-12-06, a copy of GIB-BBO)
            var name => name,
        };

        /// <summary>
        /// The card BBA reads <paramref name="opponent"/> with, as its file name without .bbsa (what BBA's own
        /// Seat API takes as theirSystem); no card there: BBA's own.
        /// </summary>
        public static string BbaCardName(string opponent) =>
            TmRobotSeating.BbaCard(opponent) is { } card ? Path.GetFileNameWithoutExtension(card) : BbaOwnSystem;

        /// <summary>
        /// Get-SharedSystemName, at the round robin's defaults (-LiaCard ADVANCED_TWO_OVER_ONE, -SharkCard
        /// Shark, -MicroBridgeCard Own). Bridge Baron is 21GF-GIB, not SAYC: probed 2026-11-30, its 2/1 auctions
        /// are game forcing (a 12-count opener never stops below game after 1S-2C-2S-2N/3C), as on BBO's GIB
        /// 2/1. <para>The names are the robots' BBA card names (the Seat Robot API section 3, "Robot names";
        /// Shared/SeatApiCardNames.cs): each robot is named by ITS OWN card. SeatMatch sends each in the
        /// spelling the server's GET / lists, the old alias where that is all it lists, and the generic system
        /// (21GF) where the server lists that but not the card. Until 2026-12-03 BBA and Lia were named BEN-21GF
        /// here, so a robot told the opponents were BBA read them with BEN's card.</para>
        /// </summary>
        public static string SharedName(string engine) => engine switch
        {
            "GIB" or "BBOBen" or "BridgeBaron" => "GIB-BBO",
            // DownTwo: its own card (2026-12-05), named by it since 2026-12-10. A reader that does not list it
            // is told GIB-BBO, its nearest (carding.json "nearest"; SeatApiCardNames.Families for SeatMatch).
            "DownTwo" => "DownTwo-21GF",
            // Rusty: its own card since 2026-12-06, GIB-BBO with the differences its probe showed (RKC 0314 kept).
            "Rusty" => "Rusty",
            "BEN" => "BEN-21GF",
            // Creole: its own card (2026-12-06), a copy of GIB-BBO, by the default below. A server that does not
            // list Creole is sent GIB-BBO (SeatApiCardNames.Families), or nothing if it lists neither.
            "BBA" => BbaOwnSystem,
            "BBAZBridge" => BbaZBridgeOwnSystem,
            "Lia" => "LIA-21GF",   // LiaOwnSystem, ADVANCED_TWO_OVER_ONE
            "RoboBridge" => "Robo-Sayc",
            "RaysBridgeGame" => "Rays-Sayc",   // its own card since 2026-12-06: a plain SAYC, few conventions
            "PowerShark" => "Shark-Sayc",
            "WBridge5" => "WBridge5-Sayc",   // no old name to find it by (WBRIDGE5:OWN is withdrawn)
            _ => SeatApiCardNames.Card(engine.ToUpperInvariant() + ":OWN") ?? engine,
        };

        /// <summary>
        /// A shared name as a server that advertises nothing is sent it (BBO's, "reads": "forced"): the generic
        /// system for a 2/1 card (BBA-21GF -> 21GF), else the old name (GIB-BBO -> 21GF-GIB), else the name itself.
        /// </summary>
        public static string ForcedName(string sharedName)
            => SeatApiCardNames.OldName(SeatApiCardNames.Family(sharedName) ?? sharedName);

        private static readonly string[] PidginReads = { "PIDGIN:VIENNA", "PIDGIN:OWN", "21GF-GIB", "21GF", "SAYC", "WBRIDGE5:OWN" };

        public static string PidginReadName(string opponent)
        {
            // Pidgin lists the old names: a card name is sent as the alias it lists, or as its generic system.
            if (SeatApiCardNames.AdvertisedOrFamily(SharedName(opponent), PidginReads) is { } name) return name;
            return opponent switch
            {
                "WBridge5" or "QPlus" => "WBRIDGE5:OWN",   // Pidgin's own name for its WBridge5 model
                "BRL" => "SAYC",   // BRL-RL is a plain natural 5-card-major system, not WBridge5's (2026-12-06 probe)
                "PowerShark" or "MicroBridge" => "SAYC",
                "Meadowlark" => "21GF",
                _ => "21GF-GIB",
            };
        }

        /// <summary>Pidgin's theirCarding: Brill's UDCA (BRILL:OWN is not in its list; UDCA is), else the system's name.</summary>
        public static string PidginReadCarding(string opponent) => opponent == "Brill" ? "UDCA" : PidginReadName(opponent);

        /// <summary>The system Creole plays in matches: GIB 2/1 as BBO plays it (its card: Creole.bbsa).</summary>
        public const string CreoleOwnSystem = "gib_bbo";

        public static string CreoleReadName(string opponent) => opponent switch
        {
            "Brill" => "ep_brill",
            "BEN" => "2/1",
            "BBOBen" or "BridgeBaron" or "Rusty" or "DownTwo" or "Creole" => "gib_bbo",
            "GIB" => "ep_gib-21gf",
            "BBA" => "ep_21gf",
            "Lia" => "ep_lia-21gf",
            "WBridge5" => "wb5",
            "BRL" => "SAYC",   // BRL-RL: a plain natural 5-card-major system, not WBridge5's (2026-12-06 probe)
            "BRL-StrongPass" or "Muppet" => "brl_fsp",   // the model they bid with, by its own name (2026-12-29)
            "Pidgin" => "VieNNa",
            "PowerShark" => "ep_shark-sayc",
            "MicroBridge" => "SAYC",
            "QPlus" => "ep_qplus-21gf",
            "RoboBridge" => "ep_robo-sayc",
            "RaysBridgeGame" => "SAYC",
            "Meadowlark" => "ep_meadowlark",
            _ => "2/1",
        };

        /// <summary>Creole's theirCarding: UDCA where the opponent's carding.json says low encourages (Brill, BBA, PowerShark).</summary>
        public static string CreoleReadCarding(string opponent) => opponent is "Brill" or "BBA" or "PowerShark" ? "UDCA" : "STANDARD";

        /// <summary>
        /// By the engine's own name first: Bridge Pro and Kinjal are read as BBA elsewhere (readAs), but both state standard signals
        /// (high encourages, high-low even) in their GET /carding.
        /// </summary>
        public static string CreoleReadCarding(string name, string robot) => name is "BridgePro" or "Kinjal" ? "STANDARD" : CreoleReadCarding(robot);

        /// <summary>The system RoboBridge plays: its own card.</summary>
        public const string RoboBridgeOwnSystem = "Robo-Sayc";   // "RoboBridge" before build 2026-12-11

        /// <summary>
        /// The card RoboBridge's Seat API client (RoboBridge.Brill.Client) reads <paramref name="opponent"/>
        /// with: one of the names its GET / lists in readsSystems -- an unknown one is a 400 on every call.
        /// Since build 2026-12-11 (1.1.5, 20261211.0716) it lists the shared card names (BEN-21GF, LIA-21GF,
        /// Brill-21GF, GIB-BBO, BBA-ZBridge, ...), which the match hook's shared names already were; its old
        /// names (Ben21, Lia21, Brill, Gib6, QPlusBridge, ...) are no longer listed. Not the Table Manager GUI's
        /// card names: those are TmRobotSeating.RoboBridgeCard.
        /// </summary>
        public static string RoboBridgeCard(string opponent) => opponent switch
        {
            "WBridge5" => "WBridge5-Sayc",
            "BRL" => "SAYC",   // BRL-RL: a plain natural 5-card-major system, not WBridge5's (2026-12-06 probe)
            "Lia" => "LIA-21GF",
            "PowerShark" => "Shark-Sayc",
            "Brill" => "Brill-21GF",
            "QPlus" => "QPlus-21GF",
            "BridgeBaron" => "BridgeBaron",
            "MicroBridge" => "MicroBridge",
            "Meadowlark" => "Meadowlark",
            "Pidgin" or "RaysBridgeGame" => "SAYC",
            "GIB" => "GIB-21GF",   // was Gib6 (GIB 6.2's 2/1)
            // The engines playing GIB's 2/1 as BBO does: GIB-BBO, which it now reads by name (before, Brill's card).
            "BBOBen" or "Rusty" or "DownTwo" or "Creole" => "GIB-BBO",
            "RoboBridge" => "Robo-Sayc",
            _ => "BEN-21GF",   // BEN, BBA
        };

        /// <summary>
        /// The card RoboBridge reads the engine <paramref name="name"/> (read as <paramref name="robot"/>) with, by the
        /// engine's own name first. MortyAI, Jethro, Tenace, OpenBridge, Redoublet, Sid and BridgeCup are read as GIB elsewhere (readAs), but they bid GIB 2/1
        /// as BBO plays it, which RoboBridge reads as GIB-BBO, as BBOBen, Rusty and DownTwo are; Jack plays
        /// GIBBO too. Before 2026-12-06 the three got Gib6 (GIB 6.2) and Jack fell through to Ben21. Null for
        /// BRL-StrongPass, whose strong pass no card describes: nothing is sent, as for BEN (BenReadName).
        /// </summary>
        public static string? RoboBridgeCard(string name, string robot) => name switch
        {
            "MortyAI" or "MortyAINovel" or "Jethro" or "Tenace" or "OpenBridge" or "Redoublet" or "Sid" or "BridgeCup" or "Jack" => "GIB-BBO",
            // BBA ZBridge's own card, which it reads since build 2026-12-11 (before, BBA's: Ben21).
            "BBAZBridge" => "BBA-ZBridge",
            // CardBot's own card, which RoboBridge lists in build 20261226.2217 (before, BEN's by its readAs: BEN-21GF).
            "CardBot" => "CardBot-RL",
            // Bridge Pro plays 21GF, which RoboBridge does not list. Of the cards it lists, Lia's is the nearest to Bridge Pro's own
            // (40 of 210 settings differ; BBA-ZBridge 44, BEN-21GF 47): 1NT semi-forcing, Bergen, Multi-Landy, RKC 1430 (2026-12-27).
            "BridgePro" or "Kinjal" => "LIA-21GF",   // the nearest to Kinjal's card too (v1.2, 2027-01-01: 35 settings differ, BBA-ZBridge 43, BEN-21GF 48)
            // Muppet (2026-12-31) bids with the same strong-pass model as BRL-StrongPass. Stark-AlphaBridge did until 2027-01-01; it is
            // natural now and read as BRL (readAs).
            "BRL-StrongPass" or "Muppet" => null,
            // BridgeDuo's own system (1H shows spades, 1S hearts, 1C and 1NT are artificial) is like no card (2026-12-30).
            "BridgeDuo" => null,
            _ => RoboBridgeCard(robot),
        };

        /// <summary>Lia's own system and carding in the round robin (-LiaCard; Get-LiaOwnCarding).</summary>
        public const string LiaOwnSystem = "ADVANCED_TWO_OVER_ONE";
        public const string LiaOwnCarding = "ADVANCED_TWO_OVER_ONE_PLAY";

        /// <summary>
        /// The system and carding Lia's Seat API reads <paramref name="opponent"/> with (Get-LiaCard). As
        /// TmRobotSeating.LiaCard except Meadowlark's carding: lia --seat-api answers 400 on every call to its
        /// Meadowlark carding (Lia v Meadowlark, 2026-11-30).
        /// </summary>
        public static (string System, string Carding) LiaCard(string opponent) => opponent switch
        {
            "Meadowlark" => ("Meadowlark", "GIB/BRILL"),
            _ => TmRobotSeating.LiaCard(opponent),
        };

        /// <summary>
        /// The opponent's convention card, by its name: what BEN is told as theirSystem and theirCarding, and
        /// reads that opponent with (its systems.conf, one entry per card, since 2026-12-04; before, its old
        /// opponent names, accepted as aliases for one release) -- also the name of BEN's
        /// <c>config\opponent\&lt;name&gt;.conf</c> for a gameapi started here (Get-BenOpponentFile). Looked up
        /// by the engine's own name first: MortyAI, Jethro, Tenace and BBA ZBridge are read as GIB or BBA
        /// elsewhere, but each has a card of its own. Null for an engine with no card (Jack, BRL-StrongPass):
        /// nothing is sent, and BEN reads it as it reads an unknown opponent. Every name must be in BEN's
        /// readsSystems -- an unlisted one is a 400 on every call (OpponentCardTests, and Brill.RobotProbe
        /// --opponents against the server).
        /// </summary>
        public static string? BenReadName(string name, string robot) => name switch
        {
            // Rusty, Creole, BridgeBaron and Rays-Sayc (below): their own cards, which BEN lists from 0.9.0.7. An older BEN
            // answers 400 to them.
            "MortyAI" or "Jethro" or "Tenace" or "Rusty" => name,
            "MortyAINovel" => "MortyAI",   // its own card is not in BEN's systems.conf yet; MortyAINovel.bbsa is a copy of MortyAI's
            // OpenBridge (2026-12-14): GIB 2/1 as on BBO; its card (OpenBridge.bbsa, a copy of GIB-BBO) is not in BEN's
            // systems.conf, and its readAs GIB would give GIB 6.2's card.
            "OpenBridge" => "GIB-BBO",
            "Sid" => "GIB-BBO",         // likewise: it plays GIB-BBO
            "BridgeCup" => "GIB-BBO",   // likewise: GIB-BBO is its default; its other cards are chosen per match
            "Redoublet" => "GIB-BBO",   // likewise (2026-12-17): its authors' card is GIB-BBO without 22 settings
            "BBAZBridge" => "BBA-ZBridge",
            // CardBot's own artificial card, in BEN from 0.9.0.9 (an older one answers 400 to the name). Read as BEN-21GF, by its
            // readAs, its calls fitted no hand, and BEN sampled to its limit call after call.
            "CardBot" => "CardBot-RL",
            // Read as BBA elsewhere, but Lia's card is the nearest BEN lists: 35 settings differ for each, against 40 (Bridge Pro)
            // and 46 (Kinjal) for BBA-21GF, which they were sent until 2027-01-01. BEN ignores theirCarding.
            "BridgePro" or "Kinjal" => "LIA-21GF",
            "Jack" or "BRL-StrongPass" or "Muppet" or "BridgeDuo" => null,
            _ => robot switch
            {
                "Brill" => "Brill-21GF",                // Brill and BrilliaNN
                "GIB" => "GIB-21GF",                    // GIB 6.2
                "BBOBen" or "DownTwo" => "GIB-BBO",
                "BridgeBaron" => "BridgeBaron",
                "Creole" => "Creole",
                "BBA" => "BBA-21GF",
                "BEN" => "BEN-21GF",
                "Lia" => "LIA-21GF",
                // The system WBridge5 plays in matches. BEN lists it from 0.9.0.7, where WBridge5-21GF means a WBridge5 that plays
                // 2/1 GF; 0.9.0.6 listed only WBridge5-21GF and answered 400 to this name.
                "WBridge5" => "WBridge5-Sayc",
                "BRL" => "BRL-Sayc",                    // BRL-WBridge
                "QPlus" => "QPlus-21GF",
                "PowerShark" => "Shark-Sayc",
                "MicroBridge" => "MicroBridge",
                "RoboBridge" => "Robo-Sayc",
                "RaysBridgeGame" => "Rays-Sayc",
                "Meadowlark" => "Meadowlark",
                "Pidgin" => "Natural",
                _ => null,
            },
        };
    }
}
