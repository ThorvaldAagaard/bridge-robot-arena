using System.Net;
using System.Net.Sockets;

namespace SeatApi
{
    /// <summary>
    /// The card each Table Manager robot reads an opponent with: its OWN card on its own side, and on the other
    /// side one chosen per opponent.
    ///
    /// <para><b>Both rooms.</b> A team sits N/S in one room and E/W in the other. Most of these robots take
    /// their cards by COMPASS SIDE (RoboBridge's <c>ccNS</c>/<c>ccEW</c>, Lia's <c>--conventions_ns</c>/<c>_ew</c>,
    /// BBA's <c>--CC1</c>/<c>--CC2</c>, WBridge5's Ns/EO blocks), so one setting is right in one room and has the
    /// robot play the opponents' card in the other. Every command here is built for the seat and room it
    /// starts: the robot's own card always goes on the side it holds THERE. SeatMatch gets the same result by
    /// exchanging the Open room's settings for the Closed room.</para>
    ///
    /// </summary>
    public static class TmRobotSeating
    {
        public enum Robot { RoboBridge, Lia, PowerShark, MicroBridge, QPlus, BBA, WBridge5, GIB, RaysBridgeGame, BlueChip }

        public enum Room { Open, Closed }

        public enum Seat { North, East, South, West }

        /// <summary>Team 1 sits N/S in the Open room and E/W in the Closed room; Team 2 the other way
        /// round.</summary>
        public enum Side { Team1, Team2 }

        public enum Rooms { Both, OpenOnly, ClosedOnly }

        /// <summary>
        /// What the window offers for one robot. <see cref="DefaultOwnCard"/> null: the robot has no own-card
        /// setting here. <see cref="BrillSystem"/> is what Team 2's System picker should say for Brill to read it.
        /// </summary>
        public sealed record RobotInfo(Robot Robot, string Name, string DefaultTeam, string? DefaultOwnCard, string? OwnCardHint,
                                       bool HasOpponentSetting, string BrillSystem);

        public static IReadOnlyList<RobotInfo> Robots { get; } = new[]
        {
            new RobotInfo(Robot.RoboBridge, "RoboBridge", "RoboBridge", "RoboBridge", "a card built into its engine", true, "RoboBridge"),
            new RobotInfo(Robot.Lia, "Lia", "Lia", "ADVANCED_TWO_OVER_ONE", "one of Lia's systems; its carding is <system>_PLAY where Lia has one", true, "Lia"),
            new RobotInfo(Robot.PowerShark, "PowerShark", "PowerShark", "Shark", "a card in the shipped shark cards (Shark = the factory card)", true, "Shark"),
            new RobotInfo(Robot.MicroBridge, "Micro Bridge", "MicroBridge", "Own", "Own (its WCBC tables) or Brill (BLL)", true, "MicroBridge"),
            new RobotInfo(Robot.QPlus, "Q-Plus", "QPlus", "Q-SY2-X", "a Q-Plus .RCE card name", true, "QPlus"),
            new RobotInfo(Robot.BBA, "BBA", "BBA", "BBA-21GF.bbsa", "a .bbsa beside BBA.exe or in robots\\BBA", true, "BBA"),
            new RobotInfo(Robot.WBridge5, "WBridge5", "WBridge5", null, null, true, "WBridge5"),
            new RobotInfo(Robot.GIB, "GIB", "GIB", null, null, false, "GIB620"),
            // Its own "card" is the configuration of its one natural system (SAYC): raysbb-tm-connect.ps1 -Config.
            new RobotInfo(Robot.RaysBridgeGame, "Ray's Bridge Game", "RaysBridgeGame", "Medium",
                "its configuration: Low, Medium, High, StaymanOnly or NoStaymanJacoby (Medium = 15-17 1NT)", true, "RaysBridgeGame"),
            // Its own "card" is one of its systems, on BOTH convention cards (bluechip-tm-connect.ps1 -System): it
            // cannot be told the opponents' system, so it reads everyone as its own. No Brill model of it: Brill
            // reads it as Brill (its Five-card Majors is closest to 2/1; nothing reads Acol).
            new RobotInfo(Robot.BlueChip, "Blue Chip Bridge", "BlueChipBridge", "Acol",
                "Acol (its default) or 5CM (Five-card Majors with weak twos, Jacoby 2NT, transfers, RKCB, ...)", false, "Brill"),
        };

        public static RobotInfo Info(Robot robot) => Robots.First(r => r.Robot == robot);

        /// <summary>
        /// The opponents, by the round robin's engine names (what the connect scripts' <c>-Opponent</c> takes)
        /// with a display name.
        /// </summary>
        public static IReadOnlyList<(string Id, string Name)> Opponents { get; } = new[]
        {
            ("Brill", "Brill"), ("BEN", "BEN"), ("BBOBen", "BBO Ben"), ("BridgeBaron", "Bridge Baron"),
            ("WBridge5", "WBridge5"), ("GIB", "GIB"), ("BBA", "BBA"), ("Lia", "Lia"), ("Pidgin", "Pidgin"),
            ("BRL", "BRL"), ("Rusty", "Rusty"), ("PowerShark", "PowerShark"), ("RoboBridge", "RoboBridge"),
            ("MicroBridge", "Micro Bridge"), ("QPlus", "Q-Plus"), ("RaysBridgeGame", "Ray's Bridge Game"),
            ("Meadowlark", "Meadowlark"), ("DownTwo", "DownTwo"), ("Creole", "Creole"),
        };

        /// <summary>The robot's own name among <see cref="Opponents"/>, so it is not offered as its own opponent.</summary>
        public static string OpponentId(Robot robot) => robot switch
        {
            Robot.RoboBridge => "RoboBridge", Robot.Lia => "Lia", Robot.PowerShark => "PowerShark",
            Robot.MicroBridge => "MicroBridge", Robot.QPlus => "QPlus", Robot.BBA => "BBA",
            Robot.WBridge5 => "WBridge5", Robot.RaysBridgeGame => "RaysBridgeGame", Robot.BlueChip => "BlueChipBridge", _ => "GIB",
        };

        public sealed class Setup
        {
            public Robot Robot { get; set; }
            /// <summary>The opponent, by its <see cref="Opponents"/> id.</summary>
            public string Opponent { get; set; } = "Brill";
            /// <summary>The table manager's name for the robot's team.</summary>
            public string Team { get; set; } = "";
            public Side Side { get; set; } = Side.Team2;
            public Rooms Rooms { get; set; } = Rooms.Both;
            public string Host { get; set; } = "127.0.0.1";
            public int OpenPort { get; set; } = 2000;
            public int ClosedPort { get; set; } = 2001;
            /// <summary>The robot's own card, for a robot with <see cref="RobotInfo.DefaultOwnCard"/>.</summary>
            public string OwnCard { get; set; } = "";

            public static Setup For(Robot robot)
            {
                var info = Info(robot);
                return new Setup { Robot = robot, Team = info.DefaultTeam, OwnCard = info.DefaultOwnCard ?? "" };
            }
        }

        public sealed record SeatLaunch(Room Room, Seat Seat, int Port, string Arguments);

        #region Seats

        public static IReadOnlyList<(Room Room, Seat Seat)> SeatsFor(Side side, Rooms rooms)
        {
            var ns = new[] { Seat.North, Seat.South };
            var ew = new[] { Seat.East, Seat.West };
            var result = new List<(Room, Seat)>();
            if (rooms is Rooms.Both or Rooms.OpenOnly)
                result.AddRange((side == Side.Team1 ? ns : ew).Select(s => (Room.Open, s)));
            if (rooms is Rooms.Both or Rooms.ClosedOnly)
                result.AddRange((side == Side.Team1 ? ew : ns).Select(s => (Room.Closed, s)));
            return result;
        }

        public static int PortOf(Setup setup, Room room) => room == Room.Open ? setup.OpenPort : setup.ClosedPort;

        /// <summary>The rooms the robot plays, each with its port and the pair it holds there.</summary>
        public static IReadOnlyList<(Room Room, int Port, bool NorthSouth)> RoomsFor(Setup setup) =>
            SeatsFor(setup.Side, setup.Rooms).GroupBy(s => s.Room)
                .Select(g => (g.Key, PortOf(setup, g.Key), g.First().Seat is Seat.North or Seat.South)).ToList();

        private static bool IsNorthSouth(Seat seat) => seat is Seat.North or Seat.South;

        #endregion

        #region Cards per opponent (the round robin's tables)

        /// <summary>The card RoboBridge reads an opponent with (<c>Get-RoboBridgeCard</c>).</summary>
        public static string RoboBridgeCard(string opponent) => opponent switch
        {
            "WBridge5" or "BRL" => "WBridge5",
            "Lia" => "Lia21",
            "PowerShark" => "SharkBridge",
            "Brill" or "BBOBen" or "Rusty" or "DownTwo" or "Creole" => "Brill",
            // QPlusBridge, not QPlus: the engine refuses "QPlus" and every board goes void.
            "QPlus" => "QPlusBridge",
            "BridgeBaron" => "BridgeBaron",
            "MicroBridge" => "MicroBridge",
            "Meadowlark" => "Meadowlark",
            "Pidgin" => "Acol",
            "RaysBridgeGame" => "SAYC72",
            "GIB" => "Gib6",
            _ => "Ben21",   // BEN, BBA
        };

        /// <summary>
        /// Brill signals UDCA attitude, which no Lia preset describes; this is the GIB/BRILL carding with
        /// attitude and count reversed.
        /// </summary>
        public const string LiaBrillUdcaCarding =
            "king_in_nt_just_shows_queen,reverse_count_in_nt,reverse_attitude_in_suit,second_fourth_nt,lead_second_from_third_honnor_in_NT,"
            + "reverse_attitude_in_nt,third_fifth_suit,no_count_when_declarer_leads,reverse_count_in_suit";

        /// <summary>Lia's system and carding for an opponent (<c>Get-LiaCard</c>).</summary>
        public static (string System, string Carding) LiaCard(string opponent) => opponent switch
        {
            "Brill" => ("GIB/BRILL", LiaBrillUdcaCarding),
            "BEN" => ("BEN", "BEN"),
            "WBridge5" or "BRL" => ("WB5", "WB5"),
            "PowerShark" => ("PowerShark", "PowerShark"),
            "RoboBridge" => ("RoboBridge", "SAYC_PLAY"),
            "MicroBridge" => ("Microbridge", "Microbridge"),
            "Pidgin" => ("ACOL_BEGINNER", "ACOL"),
            "RaysBridgeGame" => ("SAYC", "SAYC_PLAY"),
            "QPlus" => ("QPlus", "QPlus"),
            "Meadowlark" => ("Meadowlark", "Meadowlark"),
            _ => ("GIB/BRILL", "GIB/BRILL"),   // GIB, BBOBen, BBA, Rusty, DownTwo, BridgeBaron, Creole
        };

        private static readonly HashSet<string> LiaSystemsWithPlayCarding = new(StringComparer.Ordinal)
        {
            "ADVANCED_TWO_OVER_ONE", "BEGINNER_SYSTEM", "DUTCH_STANDARD", "EBED_ADVANCED", "EBED_BEGINNER",
            "GAVIN_ADVANCED", "GAVIN_LIGHT", "ITALIAN_EXPERT", "LARRY_COHEN_ADVANCED", "LARRY_COHEN_LIGHT",
            "SAYC", "SEF", "SEF_COMPETITION", "SPELENDERWIJS_BEGINNER", "SWEDISH_ADVANCED", "SWEDISH_BASIC",
            "TWO_OVER_ONE", "UCBC_2025",
        };

        /// <summary>Lia's own carding goes with its system: &lt;system&gt;_PLAY where Lia has one (<c>Get-LiaOwnCarding</c>).</summary>
        public static string LiaOwnCarding(string system) => LiaSystemsWithPlayCarding.Contains(system) ? system + "_PLAY" : system;

        /// <summary>The .bbsa BBA reads an opponent with (<c>Get-BbaCard</c>), or null: BBA then reads them with its own card.</summary>
        public static string? BbaCard(string opponent) => opponent switch
        {
            "Brill" => "Brill-21GF.bbsa",
            "GIB" => "GIB-21GF.bbsa",
            "DownTwo" => "DownTwo-21GF.bbsa",   // its author's own card (2026-12-05); GIB 6.2's card until 2026-12-10
            "BBOBen" => "GIB-BBO.bbsa",
            "BridgeBaron" => "BridgeBaron.bbsa",   // GIB-BBO with Bridge Baron's own differences (2026-12-06 probe)
            "Rusty" => "Rusty.bbsa",   // GIB-BBO with Rusty's own differences (2026-12-06 probe)
            "BEN" => "BEN-21GF.bbsa",
            "Creole" => "Creole.bbsa",   // a copy of GIB-BBO: Creole plays gib_bbo in matches (2026-12-06)
            "Lia" => "LIA-21GF.bbsa",
            "WBridge5" => "WBridge5-Sayc.bbsa",
            "BRL" => "BRL-Sayc.bbsa",   // WBridge5-Sayc with a weak 2D: BRL-RL opens one, WBridge5 plays a strong 2D
            "QPlus" => "QPlus-21GF.bbsa",
            "Meadowlark" => "Meadowlark.bbsa",
            "PowerShark" => "Shark-Sayc.bbsa",
            "RoboBridge" => "Robo-Sayc.bbsa",
            "MicroBridge" => "MicroBridge.bbsa",
            "RaysBridgeGame" => "Rays-Sayc.bbsa",
            "Pidgin" => "Pidgin.bbsa",   // Natural plus what its round-robin probe shows (2026-12-06)
            "Jethro" => "Jethro.bbsa",   // BBA ZBridge's author, 2026-11-29
            "Tenace" => "Tenace.bbsa",
            "MortyAI" => "MortyAI.bbsa",
            "MortyAINovel" => "MortyAINovel.bbsa",
            "OpenBridge" => "OpenBridge.bbsa",   // a copy of GIB-BBO (2026-12-14) until its probe corrects it
            "Redoublet" => "Redoublet.bbsa",   // its authors' own card (2026-12-17): GIB-BBO without 22 settings
            "Sid" => "Sid.bbsa",
            "BridgePro" => "BridgePro-21GF.bbsa",
            "Kinjal" => "Kinjal-21GF.bbsa",
            "Stark-AlphaBridge" => "STARK-PFSP.bbsa",   // BRL-Sayc with six settings changed
            "BridgeCup" => "GIB-BBO.bbsa",   // its default
            "BBAZBridge" => "BBA-ZBridge.bbsa",   // its author's own card in matches (2026-11-30)
            // Each card's file from its probe.
            "CardBot" => "CardBot-RL.bbsa",
            "CardBot-Brill" => "CardBot-Brill.bbsa",
            "CardBot-RL" => "CardBot-RL.bbsa",
            _ => null,
        };

        /// <summary>
        /// The configuration Ray's Bridge Game reads an opponent with (<c>Get-RaysOpponentConfig</c>): Medium
        /// (15-17 1NT), except Low (12-14) for Micro Bridge, whose own WCBC tables play a weak notrump. The round
        /// robin also checks that Micro Bridge plays Own; a launcher opponent is assumed to.
        /// </summary>
        public static string RaysOpponentConfig(string opponent) => opponent == "MicroBridge" ? "Low" : "Medium";

        /// <summary>WBridge5's card for an opponent: its own block in Ns, the opponent's in EO.</summary>
        public static string WBridge5Card(string opponent) => $"WBridge5-{opponent}.INI";

        /// <summary>One line for the window: what the robot plays and how it reads the opponent.</summary>
        public static string Describe(Setup setup)
        {
            string opp = Opponents.FirstOrDefault(o => o.Id == setup.Opponent).Name ?? setup.Opponent;
            return setup.Robot switch
            {
                Robot.RoboBridge => $"Plays card {setup.OwnCard}; reads {opp} with card {RoboBridgeCard(setup.Opponent)}.",
                Robot.Lia => $"Plays {setup.OwnCard} / {LiaOwnCarding(setup.OwnCard)}; reads {opp} as {LiaCard(setup.Opponent).System} / {LiaCard(setup.Opponent).Carding}.",
                Robot.PowerShark => $"Plays card {setup.OwnCard}; reads {opp} with the card shark-tm-connect.ps1 picks for it (each seat's window prints it).",
                Robot.MicroBridge => $"Plays card {setup.OwnCard}; reads {opp} with the system pair microbridge-tm-connect.ps1 picks for it (each seat's window prints it).",
                Robot.QPlus => $"Plays {setup.OwnCard}; reads {opp} with the card qplus-tm-connect.ps1 picks for it (each seat's window prints it).",
                Robot.BBA => $"Plays {setup.OwnCard}; reads {opp} with {BbaCard(setup.Opponent) ?? setup.OwnCard + " (no card of its own)"}.",
                Robot.WBridge5 => $"Plays and reads with {WBridge5Card(setup.Opponent)} (its own block, and the {opp} block), one WBridge5 folder per room.",
                Robot.RaysBridgeGame => $"Plays SAYC as configuration {setup.OwnCard}; reads {opp} as configuration {RaysOpponentConfig(setup.Opponent)}. Needs Java 25.",
                Robot.BlueChip => $"Plays {(setup.OwnCard == "5CM" ? "Five-card Majors" : setup.OwnCard)} on both convention cards: it cannot be told {opp}'s system, so it reads them as its own. Alerts nothing.",
                _ => "Plays Brill's GIB620 sys.ns / sys.ew; GIB has no opponent setting, so it reads everyone as itself.",
            };
        }

        #endregion

        #region Command lines

        /// <summary>
        /// One command line per seat for the robots started one process per seat. For the script robots
        /// (PowerShark, Micro Bridge, Q-Plus, Ray's Bridge Game, Blue Chip Bridge) it is the connect script's arguments; the caller adds the
        /// script and the robot's install. <paramref name="bbaCardPath"/> turns a .bbsa name into its path
        /// (BBA only). WBridge5 and GIB are started per room / from their own launchers: see the caller.
        /// </summary>
        public static IReadOnlyList<SeatLaunch> SeatLaunches(Setup setup, Func<string, string>? bbaCardPath = null)
        {
            bbaCardPath ??= name => name;
            return SeatsFor(setup.Side, setup.Rooms).Select(s =>
            {
                int port = PortOf(setup, s.Room);
                bool ns = IsNorthSouth(s.Seat);
                string arguments = setup.Robot switch
                {
                    Robot.RoboBridge => RoboBridgeArguments(setup, s.Seat, port, ns),
                    Robot.Lia => LiaArguments(setup, s.Seat, port, ns),
                    Robot.PowerShark => $"-Port {port} -Seat {s.Seat} -TableHost {setup.Host} -Name {setup.Team} -Scoring IMP -Card {setup.OwnCard} -Opponent {setup.Opponent}",
                    Robot.MicroBridge => $"-Port {port} -Seat {s.Seat} -TableHost {setup.Host} -Name {setup.Team} -Scoring IMP -Card {setup.OwnCard} -Opponent {setup.Opponent}",
                    Robot.QPlus => $"-Port {port} -Seat {s.Seat} -TableHost {setup.Host} -Name {setup.Team} -Card {setup.OwnCard} -Opponent {setup.Opponent}",
                    Robot.BBA => BbaArguments(setup, s.Seat, port, ns, bbaCardPath),
                    // The script writes -Config / -OpponentConfig into the seat's rules file by the seat's side itself.
                    Robot.RaysBridgeGame => $"-Port {port} -Seat {s.Seat} -TableHost {setup.Host} -Name {setup.Team} -Config {setup.OwnCard} -OpponentConfig {RaysOpponentConfig(setup.Opponent)}",
                    // The Network form names both pairs' teams; the robot's own is the one its seat holds.
                    Robot.BlueChip => $"-Port {port} -Seat {s.Seat} -TableHost {setup.Host} -NorthSouthTeam {setup.Team} -EastWestTeam {setup.Team} -System {setup.OwnCard}",
                    _ => $"-s {s.Seat} -p {port} -n {setup.Team}",   // GIB (TMGib); the caller appends the rest
                };
                return new SeatLaunch(s.Room, s.Seat, port, arguments);
            }).ToList();
        }

        private static string RoboBridgeArguments(Setup setup, Seat seat, int port, bool ns)
        {
            string theirs = RoboBridgeCard(setup.Opponent);
            string ccNS = ns ? setup.OwnCard : theirs, ccEW = ns ? theirs : setup.OwnCard;
            return $"seat={seat}&port={port}&ipaddress={PaddedIpAddress(setup.Host)}&networkname={setup.Team}&ccNS={ccNS}&ccEW={ccEW}&match=imps";
        }

        private static string LiaArguments(Setup setup, Seat seat, int port, bool ns)
        {
            var own = (System: setup.OwnCard, Carding: LiaOwnCarding(setup.OwnCard));
            var theirs = LiaCard(setup.Opponent);
            var (nsCard, ewCard) = ns ? (own, theirs) : (theirs, own);
            return $"--cli --host {setup.Host} --port {port} --name {setup.Team} --seat {seat} "
                 + $"--conventions_ns {nsCard.System} --conventions_ew {ewCard.System} "
                 + $"--carding_conventions_ns {nsCard.Carding} --carding_conventions_ew {ewCard.Carding} "
                 + "--type_of_game IMP --send_alerts";
        }

        private static string BbaArguments(Setup setup, Seat seat, int port, bool ns, Func<string, string> cardPath)
        {
            string own = Quote(cardPath(setup.OwnCard));
            string theirs = Quote(cardPath(BbaCard(setup.Opponent) ?? setup.OwnCard));
            string cc1 = ns ? own : theirs, cc2 = ns ? theirs : own;   // --CC1 is North/South, --CC2 East/West
            return $"--CC1 {cc1} --CC2 {cc2} --TM_MEMBER {(int)seat} --SERVER {setup.Host} --PORT {port} --ALERTS 2";
        }

        public static string Quote(string token) => token.Length == 0 || token.Any(char.IsWhiteSpace) ? $"\"{token}\"" : token;

        // "Ns2Kfort=1" pairs with "EO2Kfort=0": the prefix without regard to case, the name exactly.
        private static readonly System.Text.RegularExpressions.Regex WBridge5Key =
            new(@"^(?<side>Ns|EO)(?<name>[^=;\[\r\n]+?)\s*=(?<value>.*?)(?<eol>\r?)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// A <c>WBRIDGE5.INI</c> with its two cards exchanged: every <c>Ns...</c> value that has an <c>EO...</c>
        /// partner takes the partner's value and the other way round. The <c>WBridge5-&lt;opponent&gt;.INI</c> cards
        /// carry WBridge5's own card in Ns, so in a room where WBridge5 sits East/West they are exchanged first.
        /// The same exchange as SeatMatch's <c>EngineIniSwap</c>; the text should be read as Latin-1 so a French
        /// comment survives byte for byte.
        /// </summary>
        public static string ExchangeWBridge5Sides(string iniText)
        {
            string[] lines = iniText.Split('\n');
            var values = new Dictionary<string, (string? Ns, string? EO)>(StringComparer.Ordinal);
            foreach (var line in lines)
            {
                var m = WBridge5Key.Match(line);
                if (!m.Success) continue;
                string name = m.Groups["name"].Value.TrimEnd();
                var (ns, eo) = values.GetValueOrDefault(name);
                if (m.Groups["side"].Value.Equals("Ns", StringComparison.OrdinalIgnoreCase)) ns = m.Groups["value"].Value;
                else eo = m.Groups["value"].Value;
                values[name] = (ns, eo);
            }
            for (int i = 0; i < lines.Length; i++)
            {
                var m = WBridge5Key.Match(lines[i]);
                if (!m.Success) continue;
                if (!values.TryGetValue(m.Groups["name"].Value.TrimEnd(), out var card) || card.Ns == null || card.EO == null) continue;
                bool isNs = m.Groups["side"].Value.Equals("Ns", StringComparison.OrdinalIgnoreCase);
                lines[i] = lines[i][..m.Groups["value"].Index] + (isNs ? card.EO : card.Ns) + m.Groups["eol"].Value;
            }
            return string.Join("\n", lines);
        }

        #endregion

        /// <summary>What is wrong with <paramref name="setup"/> for a launch, or null.</summary>
        public static string? Problem(Setup setup)
        {
            // The values go onto a command line, and RoboBridge's into a query string it splits on '&' and '='.
            static bool Clean(string value) => value.Length > 0 && !value.Any(c => char.IsWhiteSpace(c) || c is '&' or '=' or '"');
            var info = Info(setup.Robot);
            if (!Clean(setup.Team)) return "Enter the team name -- exactly the table manager's name for this robot's team (no spaces, '&' or '=').";
            if (info.HasOpponentSetting && !Opponents.Any(o => o.Id == setup.Opponent)) return "Choose the opponent.";
            if (info.DefaultOwnCard != null && !Clean(setup.OwnCard)) return $"Enter {info.Name}'s own card ({info.OwnCardHint}).";
            if (setup.Robot == Robot.BlueChip && setup.OwnCard is not ("Acol" or "5CM")) return $"Blue Chip Bridge's system must be Acol or 5CM ({info.OwnCardHint}).";
            if (!Clean(setup.Host)) return "Enter the table manager's host (127.0.0.1 when it runs on this PC).";
            if (setup.Rooms is Rooms.Both or Rooms.OpenOnly && setup.OpenPort is < 1 or > 65535) return "The Open room's port must be 1-65535.";
            if (setup.Rooms is Rooms.Both or Rooms.ClosedOnly && setup.ClosedPort is < 1 or > 65535) return "The Closed room's port must be 1-65535.";
            if (setup.Rooms == Rooms.Both && setup.OpenPort == setup.ClosedPort) return "The Open and Closed rooms cannot share a port.";
            return null;
        }

        /// <summary>
        /// An IPv4 address with every octet written as three digits (<c>127.000.000.001</c>), the form every
        /// RoboBridge command line we have seen uses; anything else (a host name) is passed on as given.
        /// </summary>
        public static string PaddedIpAddress(string host)
        {
            if (IPAddress.TryParse(host.Trim(), out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
                return string.Join(".", ip.GetAddressBytes().Select(b => b.ToString("000")));
            return host.Trim();
        }
    }
}
