using System.Text;
using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>
    /// Builds a BBO handviewer URL from a parsed <see cref="PbnGame"/>, so a board loaded in Bidding/Play
    /// Analysis, or a row of an imported match report, can be opened in the online viewer.
    ///
    /// <para>The auction goes out with its EXPLANATIONS (an|...| after each mb|...|), so a link
    /// carries what each call meant and not just the calls -- which is most of the value of
    /// linking a board at all.</para>
    ///
    /// </summary>
    public static class HandViewerLink
    {
        /// <summary>
        /// Returns the handviewer URL for <paramref name="game"/>, or null when the game has no
        /// deal to render. <paramref name="playedCards"/> (in play order) is included as the LIN
        /// play sequence when supplied; otherwise the game's own <see cref="PbnPlay"/> is used.
        /// <paramref name="auction"/> replaces the game's own auction when given -- that is how
        /// the "HandViewer (Engine)" button views the engine's auction without the engine bids
        /// ever being written onto the shared board record.
        /// </summary>
        public static string? Build(PbnGame? game, IReadOnlyList<PbnCard>? playedCards = null,
            PbnAuction? auction = null)
        {
            if (game?.Deal?.Hands == null) return null;
            string? lin = BuildLin(game, playedCards, auction);
            if (string.IsNullOrEmpty(lin)) return null;
            return "https://www.bridgebase.com/tools/handviewer.html?lin=" + Uri.EscapeDataString(lin);
        }

        /// <summary>
        /// The LIN <c>vg|Event,Segment,Matchtype,FirstBoard,LastBoard,Team1,Carry1,Team2,Carry2|</c> header that
        /// carries the board's SCORING, or "" when the scoring is unknown. The match type is the only place LIN
        /// names it (BridgeVu manual, "Vugraph Presentations": I = IMPs, M = matchpoints, B = board-a-match),
        /// and without it a reader of the link. <paramref name="scoring"/> is a PBN <c>[Scoring]</c> value
        /// ("IMP", "MP", "MatchPoints", "BAM", ...). The fields the header must carry but a single board has no
        /// use for are left empty, carry-overs 0. Shared with the web app's <c>PbnManager.vugraphHeader</c> and
        /// Brill.DailyReview's link.
        ///
        /// <para><b>The <c>qx|o&lt;board&gt;|</c> label after it is not optional.</b> A <c>vg|</c>
        /// puts BBO's handviewer into vugraph mode, where a board starts at its <c>qx|</c> label;
        /// <c>vg|…|pn|…|md|…</c> without one renders four empty hands with no names and no auction
        /// (checked 2026-11-14). <c>vg|…|qx|o6|pn|…</c> renders exactly like the link without the
        /// header.</para>
        ///
        /// <para><b>IMP writes NO header.</b> With match type <c>I</c> BBO's handviewer always shows
        /// its team-score panel (<c>showScoreDiv</c>: <c>vugraphScoring == 'I'</c>), and for a
        /// single-board file (first board == last) it never fills the team names or scores in, so
        /// the panel reads "undefined undefined IMPs" (Daily IMP 2026-11-13 board 8). For <c>M</c>
        /// and <c>B</c> the panel stays hidden. Every reader already falls back to IMP when there
        /// is no header, so leaving it out says the same thing.</para>
        /// </summary>
        public static string VugraphHeader(string? scoring, string? eventName, string? board)
        {
            string s = (scoring ?? "").Trim().ToUpperInvariant();
            string? type = s.Contains("IMP") ? "I"
                : s.Contains("BAM") || s.Contains("BOARD") ? "B"
                : s.Contains("MP") || s.Contains("MATCH") || s.Contains("PAIRS") ? "M"
                : null;
            // Unknown: no guess. IMP: the readers' default -- and BBO renders an "undefined" score panel.
            if (type == null || type == "I") return "";

            static string Field(string? text) =>
                (text ?? "").Replace("|", " ").Replace(",", " ").Trim();
            string b = Field(board);
            string label = string.IsNullOrEmpty(b) ? "1" : b;
            return $"vg|{Field(eventName)},,{type},{b},{b},,0,,0|qx|o{label}|";
        }

        private static string? BuildLin(PbnGame game, IReadOnlyList<PbnCard>? playedCards,
            PbnAuction? auctionOverride)
        {
            string? linDeal = BuildLinDeal(game.Deal!);
            if (linDeal == null) return null; // incomplete deal -- nothing to view

            // LIN dealer numbering: S=1, W=2, N=3, E=4.
            PbnAuction? auction = auctionOverride ?? game.Auction;
            PbnPlayer dealer = game.Dealer != PbnPlayer.Unknown
                ? game.Dealer
                : (auction?.Dealer ?? PbnPlayer.N);
            int dealerNum = dealer switch
            {
                PbnPlayer.S => 1,
                PbnPlayer.W => 2,
                PbnPlayer.N => 3,
                PbnPlayer.E => 4,
                _ => 3
            };

            string vul = game.Vulnerable switch
            {
                PbnVulnerability.NS => "n",
                PbnVulnerability.EW => "e",
                PbnVulnerability.All => "b",
                _ => "o"
            };

            var sb = new StringBuilder();
            sb.Append(VugraphHeader(game.GetTagValue("Scoring"), game.GetTagValue("Event"), NumericBoard(game.Board)));
            // pn| order is South, West, North, East.
            sb.Append($"pn|{SafeName(game.South, "South")},{SafeName(game.West, "West")},{SafeName(game.North, "North")},{SafeName(game.East, "East")}|");
            sb.Append($"md|{dealerNum}{linDeal}|");
            sb.Append("rh||");
            string board = NumericBoard(game.Board);
            if (!string.IsNullOrEmpty(board)) sb.Append($"ah|Board {board}|");
            sb.Append($"sv|{vul}|");

            // Auction: one mb| per call, optional an| explanation. Each caller says WHICH
            // auction it wants and gets exactly that -- there is no fallback in either
            // direction. The board's own [Auction] is the record, the engine's is not, so a
            // link that quietly swapped one for the other would misrepresent the board. When
            // the requested auction is absent the viewer simply opens at the first call.
            if (auction?.Bids != null)
            {
                foreach (var bid in auction.Bids)
                {
                    foreach (var linBid in ToLinBids(bid))
                    {
                        sb.Append($"mb|{linBid}|");
                        if (!string.IsNullOrWhiteSpace(bid.Explanation))
                            sb.Append($"an|{bid.Explanation.Replace("|", " ").Trim()}|");
                    }
                }
                sb.Append("pg||");
            }

            // Play: pc| per card, pg|| after each complete trick.
            var cards = FlattenPlay(game, playedCards);
            for (int i = 0; i < cards.Count; i++)
            {
                sb.Append($"pc|{cards[i]}|");
                if ((i + 1) % 4 == 0) sb.Append("pg||");
            }

            return sb.ToString();
        }

        /// <summary>Hands in LIN order S,W,N,E, each as "S&lt;spades&gt;H&lt;hearts&gt;D&lt;diamonds&gt;C&lt;clubs&gt;".</summary>
        private static string? BuildLinDeal(PbnDeal deal)
        {
            string? Hand(PbnPlayer p)
            {
                if (!deal.Hands.TryGetValue(p, out var h) || h == null) return null;
                var suits = h.ToPbnHandString().Split('.');
                if (suits.Length != 4) return null;
                return $"S{suits[0]}H{suits[1]}D{suits[2]}C{suits[3]}";
            }

            string? s = Hand(PbnPlayer.S), w = Hand(PbnPlayer.W), n = Hand(PbnPlayer.N), e = Hand(PbnPlayer.E);
            if (s == null || w == null || n == null || e == null) return null;
            return $"{s},{w},{n},{e}";
        }

        // Pass/Double/Redouble map to p/d/r; contract bids are already canonical ("1C".."7N").
        // AllPass expands to three passes so the auction terminates correctly in the viewer.
        private static IEnumerable<string> ToLinBids(PbnBid bid)
        {
            switch (bid.Type)
            {
                case PbnBidType.Pass: yield return "p"; break;
                case PbnBidType.AllPass: yield return "p"; yield return "p"; yield return "p"; break;
                case PbnBidType.Double: yield return "d"; break;
                case PbnBidType.Redouble: yield return "r"; break;
                case PbnBidType.Bid: yield return bid.Bid; break;
            }
        }

        /// <summary>
        /// The cards in PLAY order, which is what LIN <c>pc|</c> means.
        ///
        /// <para><b>A PBN <c>[Play]</c> block is not in play order.</b> It lists each trick in
        /// fixed SEAT-COLUMN order starting from the tag's player, and <c>SimplePbnParser</c>
        /// stores it that way -- so only trick 1 comes out right, because there the tag's player
        /// IS the opening leader. From trick 2 the leader is the previous trick's winner, and
        /// emitting the seat columns hands the viewer a card the leader does not hold; it
        /// renders what it can and stops. That is the "only the first couple of tricks" symptom.
        /// (The same trap gives DDS <c>AnalysePlayPBN</c> rc=-98 -- see
        /// <c>BlunderCardAnalysis.OrderedPlay</c>, which this mirrors.)</para>
        ///
        /// <para><paramref name="playedCards"/>, when the caller supplies it, is already in play
        /// order by contract and is passed through untouched.</para>
        /// </summary>
        private static List<string> FlattenPlay(PbnGame game, IReadOnlyList<PbnCard>? playedCards)
        {
            var result = new List<string>();
            if (playedCards != null && playedCards.Count > 0)
            {
                foreach (var card in playedCards)
                    if (card != null) result.Add(card.ToPbnPlayString());
                return result;
            }

            if (game.Play?.Tricks == null) return result;

            PbnSuit trump = TrumpSuit(game);
            PbnPlayer lead = OpeningLeader(game);
            if (lead == PbnPlayer.Unknown) return result;

            foreach (var trick in game.Play.Tricks)
            {
                var bySeat = new Dictionary<PbnPlayer, PbnCard>(4);
                foreach (var pc in trick.PlayedCards)
                    if (pc?.Card != null) bySeat[pc.Player] = pc.Card;

                // Walk clockwise from the leader. A gap means the record stops here -- an
                // abandoned last trick, or a seat we could not read; emit what precedes it in
                // play order rather than dropping the whole trick.
                var seq = new List<(PbnPlayer Seat, PbnCard Card)>(4);
                var seat = lead;
                for (int k = 0; k < 4; k++)
                {
                    if (!bySeat.TryGetValue(seat, out var card)) break;
                    seq.Add((seat, card));
                    seat = seat.GetNextPlayer();
                }

                foreach (var (_, card) in seq) result.Add(card.ToPbnPlayString());
                if (seq.Count < 4) break;                       // partial trick ends the play

                lead = seq[WinnerIndex(seq, trump)].Seat;
            }

            return result;
        }

        /// <summary>
        /// Who led to trick 1: the <c>[Play]</c> tag's player, else declarer's left-hand
        /// opponent, else North so a deal-only board still renders.
        /// </summary>
        private static PbnPlayer OpeningLeader(PbnGame game)
        {
            if (game.Play != null && game.Play.OpeningLeadPlayer != PbnPlayer.Unknown)
                return game.Play.OpeningLeadPlayer;

            var declarer = ParseSeat(game.Declarer);
            return declarer != PbnPlayer.Unknown ? declarer.GetNextPlayer() : PbnPlayer.N;
        }

        /// <summary>Trump strain from the [Contract] tag; NoTrump when absent or unreadable.</summary>
        private static PbnSuit TrumpSuit(PbnGame game)
        {
            string contract = (game.Contract ?? "").Trim().TrimEnd('X', 'x');
            if (contract.Length < 2) return PbnSuit.NoTrump;
            return contract.Substring(1).ToUpperInvariant() switch
            {
                "S" => PbnSuit.Spades,
                "H" => PbnSuit.Hearts,
                "D" => PbnSuit.Diamonds,
                "C" => PbnSuit.Clubs,
                _ => PbnSuit.NoTrump
            };
        }

        private static PbnPlayer ParseSeat(string? raw) => (raw ?? "").Trim().ToUpperInvariant() switch
        {
            "N" => PbnPlayer.N,
            "E" => PbnPlayer.E,
            "S" => PbnPlayer.S,
            "W" => PbnPlayer.W,
            _ => PbnPlayer.Unknown
        };

        /// <summary>Index within the trick of the card that won it.</summary>
        private static int WinnerIndex(List<(PbnPlayer Seat, PbnCard Card)> trick, PbnSuit trump)
        {
            int best = 0;
            for (int k = 1; k < trick.Count; k++)
            {
                PbnCard candidate = trick[k].Card, leader = trick[best].Card;
                bool candidateTrumps = trump != PbnSuit.NoTrump && candidate.Suit == trump;
                bool leaderTrumps = trump != PbnSuit.NoTrump && leader.Suit == trump;

                if (candidateTrumps && !leaderTrumps) best = k;
                else if (candidateTrumps == leaderTrumps
                         && candidate.Suit == leader.Suit
                         && (int)candidate.Rank > (int)leader.Rank) best = k;
            }
            return best;
        }

        // LIN is comma/pipe-delimited, so strip those from names. A board without [North] etc.
        // (a generated deal, or a PBN that carries only the deal) would otherwise render four
        // "?" seats in the viewer, so fall back to the seat name. PBN spells an unknown name as
        // a literal "?", so that counts as missing too.
        private static string SafeName(string? name, string seat)
        {
            string cleaned = (name ?? "").Replace(",", " ").Replace("|", " ").Trim();
            return cleaned.Length == 0 || cleaned == "?" ? seat : cleaned;
        }

        // Board tags can carry room suffixes ("46 (Open)"); the viewer wants just the number.
        private static string NumericBoard(string? board)
        {
            if (string.IsNullOrWhiteSpace(board)) return "";
            var digits = new string(board.TakeWhile(char.IsDigit).ToArray());
            return string.IsNullOrEmpty(digits) ? board.Trim() : digits;
        }
    }
}
