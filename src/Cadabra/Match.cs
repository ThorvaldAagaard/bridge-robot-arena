using System.Globalization;
using Abra.Pbn;

namespace Cadabra
{
    /// <summary>One board at one table, as it was played.</summary>
    public sealed record Table(string Room, PbnContract Contract, int Tricks, bool Vulnerable, IReadOnlyList<(PbnPlayer Player, string Card)> Cards)
    {
        /// <summary>The auction, each call with what its robot said it means.</summary>
        public IReadOnlyList<TableCall> Calls { get; init; } = Array.Empty<TableCall>();

        public bool PassedOut => Contract.Level == 0;
        public PbnPlayer Declarer => Contract.Declarer;
        public bool Made => !PassedOut && Tricks >= Contract.Level + 6;

        /// <summary>The score for North/South when declarer takes <paramref name="tricks"/>.</summary>
        public int ScoreWith(int tricks)
        {
            if (PassedOut) return 0;
            int score = Scoring.CalculateScore(Contract, Vulnerable, tricks);
            return Declarer is PbnPlayer.N or PbnPlayer.S ? score : -score;
        }

        public int Score => ScoreWith(Tricks);

        /// <summary>"4S", "3NTX", "Pass".</summary>
        public string ContractText => PassedOut ? "Pass"
            : $"{Contract.Level}{(Contract.Suit == PbnSuit.NoTrump ? "NT" : Contract.Suit.ToChar())}{(Contract.IsRedoubled ? "XX" : Contract.IsDoubled ? "X" : "")}";

        /// <summary>"+1", "=", "-2".</summary>
        public string ResultText => PassedOut ? "" : (Tricks - Contract.Level - 6) switch { 0 => "=", > 0 and var over => $"+{over}", var under => under.ToString(CultureInfo.InvariantCulture) };
    }

    /// <summary>One call: "1NT", "X", "Pass", and its explanation if it has one; "?" and "*" alone explain nothing.</summary>
    public sealed record TableCall(PbnPlayer Player, string Call, string? Explanation, bool Alerted = false);

    /// <summary>One board at both tables.</summary>
    public sealed record Board(string Number, string Deal, Table Open, Table Closed)
    {
        /// <summary>IMPs to team 1, which sits North/South in the Open room.</summary>
        public int Imps => Scoring.DifferenceToImps(Open.Score - Closed.Score);
    }

    /// <summary>A teams match read from a PBN file: two records a board, told apart by [Room].</summary>
    public sealed record Match(string Team1, string Team2, IReadOnlyList<Board> Boards)
    {
        /// <summary>Who holds <paramref name="player"/>'s cards in <paramref name="room"/>: the teams change sides between the rooms.</summary>
        public string TeamOf(string room, PbnPlayer player) => (player is PbnPlayer.N or PbnPlayer.S) == (room == "Open") ? Team1 : Team2;

        public static Match Read(string pbn)
        {
            string? team1 = null, team2 = null;
            var rooms = new Dictionary<string, Dictionary<string, (Table Table, string Deal)>>();
            var order = new List<string>();
            foreach (var (_, game) in PbnFileReader.ParseBlocks(pbn))
            {
                if (game?.Deal == null || game.GetTagValue("Board", (string?)null) is not { Length: > 0 } number) continue;
                string room = game.GetTagValue("Room", (string?)null) ?? "";
                room = room.StartsWith("O", StringComparison.OrdinalIgnoreCase) ? "Open" : room.StartsWith("C", StringComparison.OrdinalIgnoreCase) ? "Closed" : "";
                if (room == "" || ReadTable(game, room) is not { } table) continue;
                if (room == "Open")
                {
                    team1 ??= game.GetTagValue("HomeTeam", (string?)null) ?? game.GetTagValue("North", (string?)null);
                    team2 ??= game.GetTagValue("VisitTeam", (string?)null) ?? game.GetTagValue("East", (string?)null);
                }
                if (!rooms.TryGetValue(number, out var both)) { rooms[number] = both = new(); order.Add(number); }
                both[room] = (table with { Calls = CallsOf(game) }, DealText(game.Deal));
            }
            var boards = order.Where(n => rooms[n].Count == 2 && rooms[n]["Open"].Deal == rooms[n]["Closed"].Deal)
                .Select(n => new Board(n, rooms[n]["Open"].Deal, rooms[n]["Open"].Table, rooms[n]["Closed"].Table)).ToList();
            return new Match(team1 ?? "Team 1", team2 ?? "Team 2", boards);
        }

        private static Table? ReadTable(PbnGame game, string room)
        {
            string contract = (game.GetTagValue("Contract", (string?)null) ?? "").Trim().ToUpperInvariant();
            if (contract is "PASS") return new Table(room, PbnContract.PassedOut(), 0, false, Array.Empty<(PbnPlayer, string)>());
            if (contract.Length < 2 || contract[0] is < '1' or > '7'
                || !int.TryParse(game.GetTagValue("Result", (string?)null), NumberStyles.Integer, CultureInfo.InvariantCulture, out int tricks)
                || !Enum.TryParse(game.GetTagValue("Declarer", (string?)null), out PbnPlayer declarer) || declarer == PbnPlayer.Unknown) return null;
            PbnSuit? strain = contract[1] switch { 'S' => PbnSuit.Spades, 'H' => PbnSuit.Hearts, 'D' => PbnSuit.Diamonds, 'C' => PbnSuit.Clubs, 'N' => PbnSuit.NoTrump, _ => null };
            if (strain == null) return null;
            bool redoubled = contract.EndsWith("XX", StringComparison.Ordinal), doubled = !redoubled && contract.EndsWith('X');
            var played = new PbnContract(contract[0] - '0', strain.Value, game.Vulnerable, declarer, doubled, redoubled);
            bool northSouth = declarer is PbnPlayer.N or PbnPlayer.S;
            bool vulnerable = game.Vulnerable == PbnVulnerability.All || game.Vulnerable == (northSouth ? PbnVulnerability.NS : PbnVulnerability.EW);
            return new Table(room, played, tricks, vulnerable, CardsInOrder(game, declarer, strain.Value));
        }

        private static List<TableCall> CallsOf(PbnGame game)
        {
            var calls = new List<TableCall>();
            var player = game.Dealer;
            if (player == PbnPlayer.Unknown) return calls;
            foreach (var bid in game.Auction?.Bids ?? new List<PbnBid>())
            {
                string call = bid.Type switch
                {
                    PbnBidType.Pass => "Pass", PbnBidType.Double => "X", PbnBidType.Redouble => "XX",
                    _ => $"{bid.Level}{(bid.Suit is null or PbnSuit.NoTrump ? "NT" : bid.Suit.Value.ToChar())}",
                };
                calls.Add(new TableCall(player, call, bid.Explanation?.Any(char.IsLetterOrDigit) == true ? bid.Explanation.Trim() : null, bid.IsAlerted));
                player = player.GetNextPlayer();
            }
            return calls;
        }

        /// <summary>"N:AKQ.. ... ... ...", North first, so the two rooms' deals can be compared as text.</summary>
        private static string DealText(PbnDeal deal)
            => "N:" + string.Join(' ', new[] { PbnPlayer.N, PbnPlayer.E, PbnPlayer.S, PbnPlayer.W }.Select(p => HandText(deal.Hands[p])));

        private static string HandText(PbnHand hand)
            => string.Join('.', new[] { PbnSuit.Spades, PbnSuit.Hearts, PbnSuit.Diamonds, PbnSuit.Clubs }
                .Select(s => string.Concat(hand.AllCards().Where(c => c.Suit == s).OrderByDescending(c => c.Rank).Select(c => c.Rank.ToChar()))));

        /// <summary>
        /// The cards in the order they were played. PBN writes a trick by seat, whoever led it. A trick that is not
        /// complete ends the list.
        /// </summary>
        private static List<(PbnPlayer, string)> CardsInOrder(PbnGame game, PbnPlayer declarer, PbnSuit trump)
        {
            var order = new List<(PbnPlayer, string)>();
            var holder = game.Deal!.Hands.SelectMany(h => h.Value.AllCards().Select(c => (c, h.Key))).ToDictionary(x => (x.c.Suit, x.c.Rank), x => x.Key);
            var leader = declarer.GetNextPlayer();
            foreach (var trick in game.Play?.Tricks ?? new List<PbnTrick>())
            {
                // Whose card it is says the deal, so it does not matter in which order a program writes a trick.
                var by = trick.PlayedCards.Where(c => holder.ContainsKey((c.Card.Suit, c.Card.Rank)))
                    .GroupBy(c => holder[(c.Card.Suit, c.Card.Rank)]).ToDictionary(g => g.Key, g => g.First().Card);
                if (by.Count != 4) break;
                var (winner, best) = (leader, by[leader]);
                for (int i = 0; i < 4; i++)
                {
                    var player = (PbnPlayer)(((int)leader + i) % 4);
                    var card = by[player];
                    order.Add((player, $"{card.Suit.ToChar()}{card.Rank.ToChar()}"));
                    if (card.Suit == best.Suit ? card.Rank > best.Rank : card.Suit == trump) (winner, best) = (player, card);
                }
                leader = winner;
            }
            return order;
        }
    }
}
