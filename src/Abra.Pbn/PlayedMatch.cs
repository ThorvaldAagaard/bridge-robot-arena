using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Abra.Pbn
{
    /// <summary>A call as it was made. <see cref="Seconds"/>: the time it took, null when the file does not say.</summary>
    public sealed record PlayedCall(string Call, string? Explanation, double? Seconds);

    /// <summary>A card as it was played, in playing order.</summary>
    public sealed record PlayedCardOf(PbnPlayer Seat, PbnCard Card, double? Seconds);

    /// <summary>One table's board: the auction, the play as far as the file has it, and the result.</summary>
    public sealed class PlayedRoom
    {
        public required IReadOnlyDictionary<PbnPlayer, string> Names { get; init; }
        /// <summary>Empty when the file has only the result.</summary>
        public required IReadOnlyList<PlayedCall> Calls { get; init; }
        /// <summary>Fewer than 52 after a claim.</summary>
        public required IReadOnlyList<PlayedCardOf> Cards { get; init; }
        /// <summary>Null when the board was passed out.</summary>
        public required PbnContract? Contract { get; init; }
        /// <summary>Declarer's tricks, the claimed ones included.</summary>
        public required int Tricks { get; init; }
        public required int NsScore { get; init; }
    }

    public sealed record PlayedBoard(string Number, PbnPlayer Dealer, PbnVulnerability Vulnerable, PbnDeal Deal, PlayedRoom Open, PlayedRoom Closed);

    /// <summary>
    /// A teams match that has been played, read from a PBN file or from a BBO Vugraph file (LIN), so that it can be shown
    /// again. The home team sits North/South in the Open room.
    ///
    /// <para>Every board is checked: the deal, the auction, and that each card was in the hand that played it. A board that
    /// does not hold, or that only one table has a result for, is left out, and <see cref="LeftOut"/> says why.</para>
    /// </summary>
    public sealed class PlayedMatch
    {
        private const int MaxBoards = 2000;

        public string? Title { get; private set; }
        public string Home { get; private set; } = "Home";
        public string Away { get; private set; } = "Away";
        /// <summary>What each team had before the first board.</summary>
        public decimal CarryHome { get; private set; }
        public decimal CarryAway { get; private set; }
        public IReadOnlyList<PlayedBoard> Boards { get; private set; } = Array.Empty<PlayedBoard>();
        public IReadOnlyList<string> LeftOut { get; private set; } = Array.Empty<string>();
        /// <summary>The file says how long the calls or cards took.</summary>
        public bool Timed => Boards.Any(b => new[] { b.Open, b.Closed }.Any(r => r.Calls.Any(c => c.Seconds != null) || r.Cards.Any(c => c.Seconds != null)));

        /// <summary>The text of a file: UTF-8, or Latin-1 when it is not.</summary>
        public static string Decode(byte[] bytes)
        {
            try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
        }

        /// <exception cref="FormatException">The file holds no match that can be shown; the message says why.</exception>
        public static PlayedMatch Read(string text)
        {
            var draft = Regex.IsMatch(text, @"(?m)^\s*\[Deal\s") ? FromPbn(text)
                : Regex.IsMatch(text, @"(^|\|)\s*md\|", RegexOptions.IgnoreCase) ? FromLin(text)
                : throw new FormatException("This is neither a PBN file nor a BBO (LIN) file: it holds no deals.");
            var match = draft.Match;
            var boards = new List<PlayedBoard>();
            var leftOut = new List<string>();
            foreach (var b in draft.Boards)
            {
                try
                {
                    if (b.Deal == null) throw new FormatException("the deal is missing");
                    if (b.Deal.Validate() is { Count: > 0 } wrong) throw new FormatException(wrong[0].TrimEnd('.'));
                    boards.Add(new PlayedBoard(b.Number, b.Dealer, b.Vulnerable, b.Deal, Finish(b, b.Open, "Open"), Finish(b, b.Closed, "Closed")));
                }
                catch (FormatException ex) { leftOut.Add($"Board {b.Number}: {ex.Message}."); }
                if (boards.Count > MaxBoards) throw new FormatException($"The file has more than {MaxBoards} boards.");
            }
            (match.Boards, match.LeftOut) = (boards, leftOut);
            if (boards.Count > 0) return match;
            throw new FormatException(draft.Boards.Count == 0 ? "The file holds no boards."
                : draft.Boards.All(b => b.Open == null || b.Closed == null)
                    ? "The file has one table only (a pairs event?). ABRA shows team matches: every board at two tables."
                : $"No board of the file can be shown. {leftOut[0]}");
        }

        // ------------------------------------------------------------------ What both formats are read into

        private sealed class Draft
        {
            public PlayedMatch Match { get; } = new();
            public List<DraftBoard> Boards { get; } = new();
        }

        private sealed class DraftBoard
        {
            public required string Number { get; init; }
            public PbnPlayer Dealer { get; set; }
            public PbnVulnerability Vulnerable { get; set; }
            public PbnDeal? Deal { get; set; }
            public DraftRoom? Open { get; set; }
            public DraftRoom? Closed { get; set; }
        }

        private sealed class DraftRoom
        {
            public Dictionary<PbnPlayer, string> Names { get; set; } = new();
            public List<PlayedCall> Calls { get; } = new();
            /// <summary>The cards in playing order (LIN), or by trick and seat (PBN: <see cref="Rows"/>).</summary>
            public List<(PbnCard Card, double? Seconds)> Cards { get; } = new();
            public List<Dictionary<PbnPlayer, (PbnCard Card, double? Seconds)>>? Rows { get; set; }
            public int? Tricks { get; set; }
            public bool PassedOut { get; set; }
            /// <summary>The contract as the file states it, used when it has no auction.</summary>
            public (int Level, PbnSuit Suit, PbnPlayer Declarer, int Doubled)? Stated { get; set; }
            public bool HasPlay => Calls.Count > 0;
        }

        /// <summary>Works out the contract, who played each card, and the score.</summary>
        private static PlayedRoom Finish(DraftBoard board, DraftRoom? room, string name)
        {
            if (room == null) throw new FormatException($"the {name} room has no result");
            FormatException Wrong(string why) => new($"{name} room: {why}");

            var calls = room.Calls.ToList();
            PbnContract? contract = null;
            bool passedOut = room.PassedOut;
            if (calls.Count > 0)
            {
                var auction = new PbnAuction(board.Dealer);
                try
                {
                    foreach (var c in calls) auction.AddBid(c.Call);
                    // A file may leave out the passes that end the auction.
                    while (!auction.CheckIfAuctionHasEnded() && (room.Cards.Count > 0 || room.Rows is { Count: > 0 } || room.Tricks != null))
                    {
                        auction.AddBid("P");
                        calls.Add(new PlayedCall("Pass", null, null));
                    }
                }
                catch (Exception ex) when (ex is not FormatException) { throw Wrong($"the auction is not legal ({ex.Message.TrimEnd('.')})"); }
                contract = auction.DetermineFinalContract() ?? throw Wrong("the auction is not finished");
                passedOut = contract.IsPassedOut;
            }
            else if (room.Stated is { } s)
                contract = new PbnContract(s.Level, s.Suit, board.Vulnerable, s.Declarer, s.Doubled == 1, s.Doubled == 2);
            if (passedOut)
                return new PlayedRoom { Names = room.Names, Calls = calls, Cards = Array.Empty<PlayedCardOf>(), Contract = null, Tricks = 0, NsScore = 0 };
            if (contract == null) throw Wrong("it has no result");

            var cards = new List<PlayedCardOf>();
            var held = board.Deal!.Hands.ToDictionary(h => h.Key, h => h.Value.AllCards().Select(c => c.ToString()).ToHashSet());
            var leader = contract.Declarer.GetNextPlayer();
            int won = 0, complete = 0, next = 0;
            for (int trick = 0; trick < 13; trick++)
            {
                var played = new List<PlayedCardOf>();
                var seat = leader;
                for (int i = 0; i < 4; i++, seat = seat.GetNextPlayer())
                {
                    (PbnCard Card, double? Seconds) c;
                    if (room.Rows != null)
                    {
                        if (trick >= room.Rows.Count || !room.Rows[trick].TryGetValue(seat, out c)) break;
                    }
                    else if (next < room.Cards.Count) c = room.Cards[next++];
                    else break;
                    if (!held[seat].Remove(c.Card.ToString())) throw Wrong($"{seat} does not have {c.Card} in trick {trick + 1}");
                    played.Add(new PlayedCardOf(seat, c.Card, c.Seconds));
                }
                cards.AddRange(played);
                if (played.Count < 4) break;
                leader = Winner(played, contract.Suit);
                complete++;
                if (leader.IsNorthSouth() == contract.Declarer.IsNorthSouth()) won++;
            }
            int tricks = complete == 13 ? won : room.Tricks ?? throw Wrong("the number of tricks is missing");
            if (tricks is < 0 or > 13) throw Wrong($"{tricks} tricks is not possible");
            int score = Scoring.CalculateScore(contract, board.Vulnerable.IsSideVulnerable(contract.Declarer), tricks);
            return new PlayedRoom
            {
                Names = room.Names, Calls = calls, Cards = cards, Contract = contract, Tricks = tricks,
                NsScore = contract.Declarer.IsNorthSouth() ? score : -score,
            };
        }

        /// <summary>Who wins a trick of four cards; the first one led.</summary>
        public static PbnPlayer Winner(IReadOnlyList<PlayedCardOf> trick, PbnSuit trumps)
        {
            var best = trick[0];
            foreach (var c in trick.Skip(1))
                if (c.Card.Suit == best.Card.Suit ? c.Card.Rank > best.Card.Rank : c.Card.Suit == trumps) best = c;
            return best.Seat;
        }

        private static PbnSuit SuitOf(char c) => char.ToUpperInvariant(c) switch
        {
            'S' => PbnSuit.Spades, 'H' => PbnSuit.Hearts, 'D' => PbnSuit.Diamonds, 'C' => PbnSuit.Clubs, _ => PbnSuit.NoTrump,
        };

        private static PbnPlayer SeatOf(string s) => PbnPlayerExtensions.TryParse(s, out var p) ? p : PbnPlayer.Unknown;

        private static PbnPlayer DealerOf(string number)
            => Regex.Match(number, @"\d+") is { Success: true } m && int.TryParse(m.Value, out int n) && n > 0 ? (PbnPlayer)((n - 1) % 4) : PbnPlayer.N;

        private static PbnCard CardOf(string s) => new(s.ToUpperInvariant().Replace("10", "T"));

        /// <summary>A name fit for a page and a PBN tag.</summary>
        private static string Clean(string s, int most = 60)
        {
            s = Regex.Replace(s.Replace('"', '\'').Replace('[', '(').Replace(']', ')'), @"[\p{Cc}\s]+", " ").Trim();
            return s.Length > most ? s[..most].TrimEnd() : s;
        }

        // ------------------------------------------------------------------ BBO Vugraph (LIN)
        //
        // vg|title,segment,scoring,first board,last board,team 1,its score before,team 2,its score before|
        // rs|3NS=,4HE-1,...|    every result, Open and Closed in turn from the first board; empty = not played
        // pn|S,W,N,E,S,W,N,E|   the players, Open room first. Team 1 is North/South in the Open room.
        // qx|o1| ... qx|c1|     Open room board 1, Closed room board 1
        // md|3 S W N E|         dealer (1 = South, then West, North, East) and the hands; East may be left out
        // sv|o n e b|  mb|1N!|  an|explanation|  pc|c4|  mc|9| (claimed: declarer's tricks in all)

        private static readonly PbnPlayer[] LinSeats = { PbnPlayer.S, PbnPlayer.W, PbnPlayer.N, PbnPlayer.E };
        private static readonly Regex LinCall = new(@"([1-7][CDHSN]|XX|X|D|R|P)(!?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex LinCard = new(@"[SHDC](?:10|[2-9TJQKA])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex LinResult = new(@"^([1-7])([CDHSN])([NESW])(X{0,2})(=|[+-]\d+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static Draft FromLin(string text)
        {
            var draft = new Draft();
            var match = draft.Match;
            string[] parts = text.Split('|'), results = Array.Empty<string>();
            int first = 1;
            var names = new Dictionary<string, Dictionary<PbnPlayer, string>> { ["o"] = new(), ["c"] = new() };
            var byNumber = new Dictionary<string, DraftBoard>(StringComparer.Ordinal);
            DraftBoard? board = null;
            DraftRoom? room = null;
            string side = "o";

            for (int i = 0; i + 1 < parts.Length; i += 2)
            {
                string tag = parts[i].Trim().ToLowerInvariant(), value = parts[i + 1].Trim();
                switch (tag)
                {
                    case "vg":
                        string[] v = value.Split(',');
                        string title = Clean(v[0]), segment = v.Length > 1 ? Clean(v[1]) : "";
                        match.Title = string.Join(" - ", new[] { title, segment }.Where(s => s.Length > 0)) is { Length: > 0 } t ? t : null;
                        if (v.Length > 3 && int.TryParse(v[3], out int from)) first = from;
                        if (v.Length > 5 && Clean(v[5]) is { Length: > 0 } one) match.Home = one;
                        if (v.Length > 7 && Clean(v[7]) is { Length: > 0 } two) match.Away = two;
                        match.CarryHome = Before(v, 6);
                        match.CarryAway = Before(v, 8);
                        break;
                    case "rs": results = value.Split(','); break;
                    case "pn":
                        string[] p = value.Split(',');
                        if (p.Length >= 8) { names["o"] = Players(p, 0); names["c"] = Players(p, 4); }
                        else names[side] = Players(p, 0);
                        if (room != null) room.Names = names[side];
                        break;
                    case "qx":
                        var q = Regex.Match(value, @"^([oc]?)\D*(\d+)", RegexOptions.IgnoreCase);
                        if (!q.Success) { (board, room) = (null, null); break; }
                        side = q.Groups[1].Value.ToLowerInvariant() is { Length: > 0 } s0 ? s0 : "o";
                        board = BoardOf(q.Groups[2].Value);
                        // The operator may come back to a board: the last time counts.
                        room = new DraftRoom { Names = names[side] };
                        if (side == "o") board.Open = room; else board.Closed = room;
                        break;
                    case "md" when board != null && value.Length > 0: ReadDeal(board, value); break;
                    case "sv" when board != null:
                        board.Vulnerable = value.ToLowerInvariant() switch
                        {
                            "n" => PbnVulnerability.NS, "e" => PbnVulnerability.EW, "b" => PbnVulnerability.All, _ => PbnVulnerability.None,
                        };
                        break;
                    case "mb" when room != null:
                        foreach (Match m in LinCall.Matches(value))
                            room.Calls.Add(new PlayedCall(m.Groups[1].Value.ToUpperInvariant() switch
                            {
                                "P" => "Pass", "D" or "X" => "X", "R" or "XX" => "XX", var bid => bid.EndsWith('N') ? bid + "T" : bid,
                            }, m.Groups[2].Length > 0 ? "Alerted" : null, null));
                        break;
                    case "an" when room is { Calls.Count: > 0 } && value.Length > 0:
                        room.Calls[^1] = room.Calls[^1] with { Explanation = Clean(value, 300) };
                        break;
                    case "pc" when room != null:
                        foreach (Match m in LinCard.Matches(value)) room.Cards.Add((CardOf(m.Value), null));
                        break;
                    case "mc" when room != null && int.TryParse(value, out int claimed): room.Tricks = claimed; break;
                }
            }

            // The list of results: for a table the file does not show, and a play without its end.
            for (int i = 0; i < results.Length; i++)
            {
                string result = results[i].Trim();
                if (result.Length == 0) continue;
                if (!byNumber.TryGetValue((first + i / 2).ToString(CultureInfo.InvariantCulture), out var b)) continue;   // no deal, nothing to show
                var r = i % 2 == 0 ? b.Open : b.Closed;
                if (r == null)
                {
                    r = new DraftRoom { Names = names[i % 2 == 0 ? "o" : "c"] };
                    if (i % 2 == 0) b.Open = r; else b.Closed = r;
                }
                if (result.StartsWith("P", StringComparison.OrdinalIgnoreCase)) { if (!r.HasPlay) r.PassedOut = true; continue; }
                if (LinResult.Match(result) is not { Success: true } m) continue;
                int level = m.Groups[1].Value[0] - '0';
                r.Tricks ??= 6 + level + (m.Groups[5].Value == "=" ? 0 : int.Parse(m.Groups[5].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
                r.Stated = (level, SuitOf(m.Groups[2].Value[0]), SeatOf(m.Groups[3].Value), m.Groups[4].Length);
            }
            foreach (var b in draft.Boards)
            {
                if (b.Open is { HasPlay: false, Stated: null, PassedOut: false }) b.Open = null;
                if (b.Closed is { HasPlay: false, Stated: null, PassedOut: false }) b.Closed = null;
            }
            return draft;

            DraftBoard BoardOf(string number)
            {
                number = number.TrimStart('0') is { Length: > 0 } n ? n : "0";
                if (byNumber.TryGetValue(number, out var known)) return known;
                var made = new DraftBoard { Number = number, Dealer = DealerOf(number) };
                byNumber[number] = made;
                draft.Boards.Add(made);
                return made;
            }
            static decimal Before(string[] v, int i)
                => i < v.Length && decimal.TryParse(v[i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal d) && d <= 1000 ? d : 0;
            static Dictionary<PbnPlayer, string> Players(string[] p, int at)
                => LinSeats.Select((seat, i) => (seat, Name: at + i < p.Length ? Clean(p[at + i]) : "")).ToDictionary(x => x.seat, x => x.Name);
        }

        private static void ReadDeal(DraftBoard board, string value)
        {
            if (value[0] is >= '1' and <= '4') board.Dealer = LinSeats[value[0] - '1'];
            string[] given = (char.IsDigit(value[0]) ? value[1..] : value).Split(',');
            var hands = new Dictionary<PbnPlayer, List<PbnCard>>();
            for (int i = 0; i < 4; i++)
            {
                var cards = new List<PbnCard>();
                char suit = ' ';
                foreach (char c in i < given.Length ? given[i].ToUpperInvariant().Replace("10", "T") : "")
                {
                    if (c is 'S' or 'H' or 'D' or 'C') suit = c;
                    else if (suit != ' ' && "23456789TJQKA".Contains(c)) cards.Add(new PbnCard($"{suit}{c}"));
                }
                hands[LinSeats[i]] = cards;
            }
            // A hand left out has the cards nobody else has.
            if (hands.Where(h => h.Value.Count == 0).Select(h => h.Key).ToList() is [var missing])
            {
                var seen = hands.Values.SelectMany(h => h).Select(c => c.ToString()).ToHashSet();
                hands[missing] = "SHDC".SelectMany(s => "AKQJT98765432".Select(r => $"{s}{r}")).Where(c => !seen.Contains(c)).Select(c => new PbnCard(c)).ToList();
            }
            board.Deal = new PbnDeal(hands.ToDictionary(h => h.Key, h => new PbnHand(h.Value)));
        }

        // ------------------------------------------------------------------ PBN

        private static readonly Regex TagLine = new(@"^\s*\[(\w+)\s+""(.*)""\s*\]\s*$", RegexOptions.Compiled);

        /// <summary>One game of the file: its tags, and the lines under each.</summary>
        private sealed class PbnRecord
        {
            public StringBuilder Text { get; } = new();
            public Dictionary<string, string> Tags { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, StringBuilder> Sections { get; } = new(StringComparer.OrdinalIgnoreCase);
            public string? Tag(string name) => Tags.TryGetValue(name, out var v) && v.Trim() is { Length: > 0 } t && t != "?" && t != "#" ? t : null;
            public string[] Tokens(string name)
                => Sections.TryGetValue(name, out var s) ? Regex.Replace(s.ToString(), @"\{[^}]*\}", " ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();
        }

        private static Draft FromPbn(string text)
        {
            var draft = new Draft();
            var match = draft.Match;
            if (Regex.Match(text, @"(?m)^% Carry-over ([\d.]+)-([\d.]+) IMPs") is { Success: true } carry)
            {
                match.CarryHome = decimal.Parse(carry.Groups[1].Value, CultureInfo.InvariantCulture);
                match.CarryAway = decimal.Parse(carry.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            var byDeal = new Dictionary<(string, string), DraftBoard>();
            bool named = false;
            foreach (var record in Records(text))
            {
                var game = new SimplePbnParser().ParseGame(record.Text.ToString());
                string number = Clean(record.Tag("Board") ?? (draft.Boards.Count + 1).ToString(CultureInfo.InvariantCulture), 12);
                string deal = game?.Deal?.ToPbnDealString() ?? "";
                if (!byDeal.TryGetValue((number, deal), out var board))
                {
                    board = new DraftBoard
                    {
                        Number = number, Deal = game?.Deal,
                        Dealer = SeatOf(record.Tag("Dealer") ?? "") is var d && d != PbnPlayer.Unknown ? d : DealerOf(number),
                        Vulnerable = PbnVulnerabilityExtensions.FromString(record.Tag("Vulnerable") ?? "") is var vul && vul != PbnVulnerability.Unknown ? vul : PbnVulnerability.None,
                    };
                    byDeal[(number, deal)] = board;
                    draft.Boards.Add(board);
                }
                // Without a [Room] the first record of a deal is the Open room.
                bool closed = record.Tag("Room")?.StartsWith("c", StringComparison.OrdinalIgnoreCase) ?? board.Open != null;
                if (closed ? board.Closed != null : board.Open != null) continue;
                var room = RoomOf(record, game);
                if (closed) board.Closed = room; else board.Open = room;
                if (named) continue;
                named = true;
                match.Home = Clean(record.Tag("HomeTeam") ?? Pair(room, closed ? PbnPlayer.E : PbnPlayer.N) ?? "Home");
                match.Away = Clean(record.Tag("VisitTeam") ?? Pair(room, closed ? PbnPlayer.N : PbnPlayer.E) ?? "Away");
                if (record.Tag("Event") is { } title && title != "Abra.SeatMatch") match.Title = Clean(title);
            }
            return draft;

            static string? Pair(DraftRoom room, PbnPlayer seat)
            {
                var two = new[] { seat, seat.GetPartner() }.Select(s => room.Names[s]).Where(n => n.Length > 0).Distinct().ToList();
                return two.Count == 0 ? null : string.Join("-", two);
            }
        }

        private static IEnumerable<PbnRecord> Records(string text)
        {
            var all = new List<PbnRecord>();
            PbnRecord? record = null;
            StringBuilder? section = null;
            foreach (string line in text.Split('\n').Select(l => l.TrimEnd('\r')))
            {
                if (line.StartsWith('%')) continue;
                if (TagLine.Match(line) is { Success: true } tag)
                {
                    string name = tag.Groups[1].Value;
                    // A new game starts at its [Event], or at [Board] when the file has no [Event].
                    if (record == null || (name.Equals("Event", StringComparison.OrdinalIgnoreCase) || name.Equals("Board", StringComparison.OrdinalIgnoreCase))
                                          && (record.Tags.ContainsKey(name) || record.Tags.ContainsKey("Deal")))
                        all.Add(record = new PbnRecord());
                    record.Tags.TryAdd(name, tag.Groups[2].Value);
                    record.Sections[name] = section = new StringBuilder();
                }
                else section?.Append(line.Split(';')[0]).Append('\n');
                record?.Text.Append(line).Append('\n');
            }
            return all.Where(r => r.Tags.ContainsKey("Deal"));
        }

        private static DraftRoom RoomOf(PbnRecord record, PbnGame? game)
        {
            var room = new DraftRoom
            {
                Names = new()
                {
                    [PbnPlayer.N] = Clean(record.Tag("North") ?? ""), [PbnPlayer.E] = Clean(record.Tag("East") ?? ""),
                    [PbnPlayer.S] = Clean(record.Tag("South") ?? ""), [PbnPlayer.W] = Clean(record.Tag("West") ?? ""),
                },
            };
            var callTimes = Times(record, "AuctionTimeTable");
            if (game?.Auction != null)
                for (int i = 0; i < game.Auction.Bids.Count; i++)
                {
                    var bid = game.Auction.Bids[i];
                    string call = bid.Type switch
                    {
                        PbnBidType.Pass => "Pass", PbnBidType.Double => "X", PbnBidType.Redouble => "XX",
                        PbnBidType.AllPass => "", _ => bid.Bid.EndsWith('N') ? bid.Bid + "T" : bid.Bid,
                    };
                    if (call.Length == 0) break;   // AP: the passes are added
                    room.Calls.Add(new PlayedCall(call, string.IsNullOrWhiteSpace(bid.Explanation) ? null : bid.Explanation, i < callTimes.Count ? callTimes[i] : null));
                }

            if (Regex.Match(record.Tag("Result") ?? "", @"\d+") is { Success: true } result) room.Tricks = int.Parse(result.Value, CultureInfo.InvariantCulture);
            string contract = (record.Tag("Contract") ?? "").ToUpperInvariant();
            if (contract.StartsWith("PASS", StringComparison.Ordinal)) room.PassedOut = true;
            else if (Regex.Match(contract, @"^([1-7])\s*(NT|[NSHDC])\s*(X{0,2})$") is { Success: true } c && SeatOf((record.Tag("Declarer") ?? "").TrimStart('^')) is var by && by != PbnPlayer.Unknown)
                room.Stated = (c.Groups[1].Value[0] - '0', SuitOf(c.Groups[2].Value[0]), by, c.Groups[3].Length);

            // [Play "W"]: a line a trick, each column one seat from the tag's. The times stand in the same places.
            var column = SeatOf(record.Tag("Play") ?? "");
            if (column == PbnPlayer.Unknown) return room;
            var cardTimes = Times(record, "PlayTimeTable");
            room.Rows = new();
            int at = 0;
            foreach (string token in record.Tokens("Play"))
            {
                if (token is "*" or "+") break;
                if (token.StartsWith('$') || Regex.IsMatch(token, @"^=\d+=$")) continue;
                if (at % 4 == 0) room.Rows.Add(new());
                if (LinCard.Match(token) is { Success: true, Index: 0 } card)
                    room.Rows[^1][(PbnPlayer)(((int)column + at % 4) % 4)] = (CardOf(card.Value), at < cardTimes.Count ? cardTimes[at] : null);
                at++;
            }
            return room;
        }

        /// <summary>The "Time" column of a PBN time table in seconds; null where the time is not known ("?", "-").</summary>
        private static List<double?> Times(PbnRecord record, string table)
        {
            if (record.Tag(table) is not { } header) return new();
            var columns = header.Split(';').Select(c => c.TrimStart('+', '-').Split('\\')[0].Trim()).ToList();
            int time = columns.FindIndex(c => c.Equals("Time", StringComparison.OrdinalIgnoreCase));
            if (time < 0) return new();
            return record.Tokens(table).Where((_, i) => i % columns.Count == time).Select(Seconds).ToList();

            // SS, MM:SS or HH:MM:SS, with or without tenths.
            static double? Seconds(string s)
            {
                double total = 0;
                foreach (string part in s.Split(':'))
                {
                    if (!double.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n)) return null;
                    total = total * 60 + n;
                }
                return total <= 24 * 3600 ? total : null;
            }
        }
    }
}
