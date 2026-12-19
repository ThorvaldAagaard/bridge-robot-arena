using SeatApi;
using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>
    /// Runs one board through four seat robots -- bidding, then cardplay -- with no Table
    /// Manager in the loop. The table owns the rules (whose turn it is, when the auction ends,
    /// who wins a trick, what it scores); a robot only ever answers "your call?" or "your card?".
    ///
    /// That split is what lets a seat be swapped for a foreign engine: the table never asks a
    /// robot anything it could get wrong, and it validates every answer, so a robot that returns
    /// an illegal call or a card it does not hold fails loudly on the board rather than quietly
    /// corrupting the result.
    ///
    /// <para><c>recordBrillReadings</c> (a daily's field table) writes, beside each foreign
    /// call's announcement, how Brill read it. Off for a match: <c>--rematch</c> and the match
    /// readers take a [Note] as what the robot ANNOUNCED, and Brill's reading is not that.</para>
    /// </summary>
    public static class RobotTableSession
    {
        public static async Task<RobotTableResult> RunAsync(
            PbnGame game,
            IReadOnlyDictionary<PbnPlayer, ISeatRobot> robots,
            IReadOnlyDictionary<PbnPlayer, string> systemNames,
            IProgress<RobotDecision>? progress = null,
            IProgress<RobotTrick>? trickProgress = null,
            CancellationToken cancellationToken = default,
            RobotTableArchive? archive = null,
            bool includePartnerMeanings = false,
            bool recordBrillReadings = false,
            IReadOnlyDictionary<PbnPlayer, SeatClock>? clocks = null,
            IReadOnlyDictionary<PbnPlayer, string>? playerNames = null,
            string? room = null)
        {
            ArgumentNullException.ThrowIfNull(game);
            if (game.Deal == null) throw new ArgumentException("The board has no deal.", nameof(game));

            // The seats' clocks, by DECIDING seat: two seats of one side share a clock object, and a
            // seat with none keeps no time. Started here, committed by the caller once the board counts.
            if (clocks != null)
                foreach (var clock in clocks.Values.Distinct())
                    clock.BeginBoard();

            var dealer = game.Dealer;
            var vulnerability = game.Vulnerable;
            string boardNumber = string.IsNullOrWhiteSpace(game.Board) ? "1" : game.Board;
            // What a robot reached over HTTP files this board's logs and snapshot under. Null
            // when the session is not archived, which is the behaviour every seat had before.
            string? pbnLabel = archive?.LabelFor(boardNumber);
            string? eventName = archive?.EventName;
            // Who sits where, as the match records it: the caller's names (a team per side), else each seat
            // robot's own name. A Seat Robot API robot passes them on to a server that asks for them (the Seat
            // Robot API, "Players").
            playerNames ??= PbnPlayerExtensions.AllPlayers
                .ToDictionary(p => p, p => RobotFor(robots, p).Name);
            var decisions = new List<RobotDecision>();

            // ---------------------------------------------------------------- Bidding

            var auction = new PbnAuction(dealer);
            var calls = new List<string>();

            // What each seat ANNOUNCED its call to mean, and which calls a foreign engine made.
            // Both are parallel to `calls` and travel on every later request: a Brill seat reads
            // an opposing call it has no rule for through the announced text, and marks a foreign
            // seat's calls External so the sampler treats the meaning it inferred as soft.
            // Without them a table of Brill against Lia throws away half of what Lia told it.
            var explanations = new List<string?>();
            var external = new List<bool>();
            // Per call: which robot made it, where its decision sits, and whether a Brill seat's
            // reading of it has been recorded yet -- see AddBrillReadings.
            var callRobots = new List<string>();
            var callDecisions = new List<int>();
            var callRead = new List<bool>();
            var seat = dealer;

            // A legal auction cannot run past 4 passes + 35 contract bids + doubles; the cap is
            // a guard against a robot that never passes, not a rule of the game.
            for (int i = 0; i < 80 && !auction.CheckIfAuctionHasEnded(); i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var robot = RobotFor(robots, seat);

                var request = new SeatBidRequest
                {
                    Seat = seat,
                    Dealer = dealer,
                    Vulnerability = vulnerability,
                    Hand = HandOf(game, seat),
                    Auction = calls.ToList(),
                    AuctionExplanations = explanations.ToList(),
                    AuctionIsExternal = external.ToList(),
                    IncludePartnerMeanings = includePartnerMeanings,
                    IncludeReadings = recordBrillReadings,
                    BoardNumber = boardNumber,
                    PbnLabel = pbnLabel,
                    EventName = eventName,
                    PlayerNames = playerNames,
                    Room = room,
                    SystemName = SystemFor(systemNames, seat),
                    OpponentSystemName = SystemFor(systemNames, seat.GetLHO()),
                    Clock = ClockFor(clocks, seat)?.Read(),
                };

                var answer = await robot.GetBidAsync(request, cancellationToken);
                ClockFor(clocks, seat)?.Charge(answer.Elapsed);
                if (recordBrillReadings)
                    AddBrillReadings(answer.Readings, auction, decisions, external, callRobots, callDecisions, callRead);

                // AddBid throws IllegalBidException on a call that is not legal here. Let it
                // out with the seat and robot named -- an illegal call is a defect in that
                // robot, and silently substituting a Pass would hide it.
                try
                {
                    auction.AddBid(answer.Bid);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        $"{robot.Name} at {seat} returned an illegal call \"{answer.Bid}\" after \"{string.Join("-", calls)}\": {ex.Message}", ex);
                }

                calls.Add(answer.Bid);
                explanations.Add(ExplanationAsHeard(answer));
                external.Add(robot.IsExternal);

                // Record the announcement on the auction itself, so it survives into the result:
                // the explanation panel, the alert star, and any replay of this board read the
                // meaning from here rather than from a robot object that is disposed with the
                // board. AddBid built the PbnBid from the call text alone.
                var recordedBid = auction.Bids[^1];
                if (!string.IsNullOrWhiteSpace(answer.Explanation)) recordedBid.Explanation = answer.Explanation;
                if (answer.Alert) recordedBid.Alerted = true;
                if (robot.IsExternal) recordedBid.Origin = BidOrigin.External;

                var decision = new RobotDecision(
                    decisions.Count, RobotDecisionPhase.Bid, seat, seat,
                    robot.Name, robot.Transport, answer.Bid, answer.Explanation, answer.Elapsed, answer.Log);
                callRobots.Add(robot.Name);
                callDecisions.Add(decisions.Count);
                callRead.Add(false);
                decisions.Add(decision);
                progress?.Report(decision);

                seat = seat.GetNextPlayer();
            }

            if (!auction.CheckIfAuctionHasEnded())
                throw new InvalidOperationException($"The auction did not end after {calls.Count} calls: {string.Join("-", calls)}");

            game.Auction = auction;
            var contract = auction.DetermineFinalContract();

            if (contract == null || contract.Level == 0 || contract.IsPassedOut)
            {
                await NotifyBoardCompletedAsync(robots, new SeatBoardCompletion
                {
                    Game = game,
                    BoardNumber = boardNumber,
                    Dealer = dealer,
                    Vulnerability = vulnerability,
                    Auction = calls.ToList(),
                    AuctionExplanations = explanations.ToList(),
                    Contract = null,
                    CardsPlayed = Array.Empty<PbnCard>(),
                    CardSeats = Array.Empty<PbnPlayer>(),
                }, cancellationToken);

                return new RobotTableResult
                {
                    Game = game,
                    Auction = auction,
                    Calls = calls,
                    Contract = null,
                    Tricks = 0,
                    Score = 0,
                    NsScore = 0,
                    PlayedTricks = Array.Empty<RobotTrick>(),
                    Decisions = decisions,
                };
            }

            game.Contract = contract.ToString();
            game.Declarer = contract.Declarer.ToString();

            // ---------------------------------------------------------------- Cardplay

            var declarer = contract.Declarer;
            var dummy = declarer.GetPartner();
            bool declarerVulnerable = vulnerability.IsSideVulnerable(declarer);

            // Declarer-perspective score by tricks taken, index 0..13 -- what every engine's
            // FindBestCardAsync expects, and what /play sends.
            var scoreTable = new List<int>(14);
            for (int t = 0; t <= 13; t++)
                scoreTable.Add(Scoring.CalculateScore(contract, declarerVulnerable, t));

            var cardsPlayed = new List<PbnCard>();
            var cardSeats = new List<PbnPlayer>();
            var tricks = new List<RobotTrick>();
            var leader = declarer.GetNextPlayer();
            int declarerTricks = 0;

            for (int trickNo = 1; trickNo <= 13; trickNo++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var trickCards = new List<PbnCard>(4);
                var trickSeats = new List<PbnPlayer>(4);

                for (int i = 0; i < 4; i++)
                {
                    var player = (PbnPlayer)(((int)leader + i) % 4);

                    // Dummy's cards are chosen by declarer, as at a real table. With four
                    // different robots this matters: dummy's own robot is not consulted.
                    var decider = player == dummy ? declarer : player;
                    var robot = RobotFor(robots, decider);

                    var request = new SeatCardRequest
                    {
                        Seat = player,
                        Decider = decider,
                        Dealer = dealer,
                        Vulnerability = vulnerability,
                        Contract = contract,
                        Auction = calls.ToList(),
                        AuctionExplanations = explanations.ToList(),
                        AuctionIsExternal = external.ToList(),
                        IncludePartnerMeanings = includePartnerMeanings,
                        CardsPlayed = cardsPlayed.ToList(),
                        CardSeats = cardSeats.ToList(),
                        ScoreByTricksTaken = scoreTable,
                        Hand = HandOf(game, decider),
                        Dummy = cardsPlayed.Count > 0 ? HandOf(game, dummy) : null,
                        BoardNumber = boardNumber,
                        PbnLabel = pbnLabel,
                        EventName = eventName,
                        PlayerNames = playerNames,
                        Room = room,
                        SystemName = SystemFor(systemNames, decider),
                        OpponentSystemName = SystemFor(systemNames, decider.GetLHO()),
                        Game = game,
                        // The DECIDER's clock: dummy's cards are declarer's time.
                        Clock = ClockFor(clocks, decider)?.Read(),
                    };

                    var answer = await robot.GetCardAsync(request, cancellationToken);
                    ClockFor(clocks, decider)?.Charge(answer.Elapsed);
                    ValidateCard(game, player, answer.Card, cardsPlayed, trickCards, robot, trickNo);

                    cardsPlayed.Add(answer.Card);
                    cardSeats.Add(player);
                    trickCards.Add(answer.Card);
                    trickSeats.Add(player);

                    var decision = new RobotDecision(
                        decisions.Count, RobotDecisionPhase.Play, player, decider,
                        robot.Name, robot.Transport, answer.Card.ToPbnString(),
                        $"trick {trickNo}, score {answer.Score:F3}", answer.Elapsed, answer.Log,
                        answer.Card);
                    decisions.Add(decision);
                    progress?.Report(decision);

                    await NotifyCardPlayedAsync(robots, new SeatBoardCompletion
                    {
                        Game = game,
                        BoardNumber = boardNumber,
                        Dealer = dealer,
                        Vulnerability = vulnerability,
                        Auction = calls.ToList(),
                        AuctionExplanations = explanations.ToList(),
                        Contract = contract,
                        CardsPlayed = cardsPlayed.ToList(),
                        CardSeats = cardSeats.ToList(),
                    }, cancellationToken);
                }

                var winner = DetermineTrickWinner(trickCards, leader, contract);
                bool declarerSideWon = winner == declarer || winner == dummy;
                if (declarerSideWon) declarerTricks++;

                var completed = new RobotTrick(trickNo, leader, trickSeats, trickCards, winner, declarerSideWon, declarerTricks);
                tricks.Add(completed);
                trickProgress?.Report(completed);
                leader = winner;
            }

            await NotifyBoardCompletedAsync(robots, new SeatBoardCompletion
            {
                Game = game,
                BoardNumber = boardNumber,
                Dealer = dealer,
                Vulnerability = vulnerability,
                Auction = calls.ToList(),
                AuctionExplanations = explanations.ToList(),
                Contract = contract,
                CardsPlayed = cardsPlayed.ToList(),
                CardSeats = cardSeats.ToList(),
            }, cancellationToken);

            int score = Scoring.CalculateScore(contract, declarerVulnerable, declarerTricks);
            int nsScore = declarer.IsNorthSouth() ? score : -score;

            return new RobotTableResult
            {
                Game = game,
                Auction = auction,
                Calls = calls,
                Contract = contract,
                Tricks = declarerTricks,
                Score = score,
                NsScore = nsScore,
                PlayedTricks = tricks,
                Decisions = decisions,
            };
        }

        /// <summary>
        /// Tells each robot that asked to know (<see cref="ISeatRobotBoardObserver"/>) that the board
        /// is over -- once per robot object, since one robot usually fills both seats of a partnership,
        /// and in seat order so a run is repeatable.
        /// </summary>
        private static async Task NotifyBoardCompletedAsync(
            IReadOnlyDictionary<PbnPlayer, ISeatRobot> robots, SeatBoardCompletion completion, CancellationToken cancellationToken)
        {
            var told = new HashSet<ISeatRobot>(ReferenceEqualityComparer.Instance);
            foreach (var seat in PbnPlayerExtensions.AllPlayers)
            {
                if (robots.TryGetValue(seat, out var robot) && told.Add(robot) && robot is ISeatRobotBoardObserver observer)
                    await observer.OnBoardCompletedAsync(completion, cancellationToken);
            }
        }

        /// <summary>
        /// The play so far, after every card -- once per robot, in seat order, like
        /// <see cref="NotifyBoardCompletedAsync"/>. Keeps dummy's engine in step (see
        /// <see cref="ISeatRobotBoardObserver.OnCardPlayedAsync"/>).
        /// </summary>
        private static async Task NotifyCardPlayedAsync(
            IReadOnlyDictionary<PbnPlayer, ISeatRobot> robots, SeatBoardCompletion playSoFar, CancellationToken cancellationToken)
        {
            var told = new HashSet<ISeatRobot>(ReferenceEqualityComparer.Instance);
            foreach (var seat in PbnPlayerExtensions.AllPlayers)
            {
                if (robots.TryGetValue(seat, out var robot) && told.Add(robot) && robot is ISeatRobotBoardObserver observer)
                    await observer.OnCardPlayedAsync(playSoFar, cancellationToken);
            }
        }

        private static SeatClock? ClockFor(IReadOnlyDictionary<PbnPlayer, SeatClock>? clocks, PbnPlayer seat)
            => clocks != null && clocks.TryGetValue(seat, out var clock) ? clock : null;

        private static ISeatRobot RobotFor(IReadOnlyDictionary<PbnPlayer, ISeatRobot> robots, PbnPlayer seat)
            => robots.TryGetValue(seat, out var robot)
                ? robot
                : throw new InvalidOperationException($"No robot is seated at {seat}.");

        /// <summary>
        /// The explanation the other seats are told: the robot's text, with the artificial marker
        /// in front when the call was ALERTED. A Table Manager engine alerts a conventional call
        /// with no text at all (WBridge5's <c>4C</c> over <c>1S-2N</c>), and the bare alert used
        /// to be recorded on the <see cref="PbnBid"/> only -- so the PBN carried <c>4C*</c> and
        /// a replay from it read the call as artificial, while the live seats were sent nothing
        /// and read it as natural clubs. Board 44 of SeatMatch 20260924-0021: led DA live, C4
        /// from the PBN. Same prefixing as <see cref="RobotTablePbn.NoteText"/>, so the two agree.
        /// </summary>
        /// <summary>
        /// Records, beside each FOREIGN call's own announcement, how a Brill seat read it:
        /// "Lia: 9+ hcp, forcing -- Brill: Inferred in ProcessBid (...)". The first Brill seat to
        /// bid after the call reads it, which is the foreign seat's left-hand opponent, so the
        /// reading is an opponent's, made with the announcement applied. Written to the recorded
        /// bid and its decision only -- the record a PBN, a field row and the explanation panel
        /// read -- and never to the `explanations` that go to later requests as the call's
        /// meaning: the engines are told what the robot announced, not what we made of it.
        /// </summary>
        private static void AddBrillReadings(IReadOnlyList<string?>? readings, PbnAuction auction,
            List<RobotDecision> decisions, List<bool> external, List<string> callRobots,
            List<int> callDecisions, List<bool> callRead)
        {
            if (readings == null) return;
            int n = Math.Min(readings.Count, auction.Bids.Count);
            for (int i = 0; i < n; i++)
            {
                if (!external[i] || callRead[i]) continue;
                string reading = readings[i]?.Trim() ?? "";
                if (reading.Length == 0) continue;
                callRead[i] = true;

                var bid = auction.Bids[i];
                string announced = bid.Explanation?.Trim() ?? "";
                // A leading "*" is the artificial mark, not text: it must stay the first thing in
                // the note, so it moves to Alerted (PbnFormatter writes it back as "* ").
                if (announced.StartsWith(PbnBid.ArtificialNoteMarker, StringComparison.Ordinal))
                {
                    bid.Alerted = true;
                    announced = announced[PbnBid.ArtificialNoteMarker.Length..].Trim();
                }
                string combined = (announced.Length > 0 ? $"{callRobots[i]}: {announced} -- " : "") + $"Brill: {reading}";
                bid.Explanation = combined;
                decisions[callDecisions[i]] = decisions[callDecisions[i]] with { Explanation = combined };
            }
        }

        private static string? ExplanationAsHeard(SeatBidResult answer)
        {
            if (!answer.Alert) return answer.Explanation;
            string text = answer.Explanation?.Trim() ?? "";
            return text.StartsWith(PbnBid.ArtificialNoteMarker, StringComparison.Ordinal)
                ? text
                : (PbnBid.ArtificialNoteMarker + " " + text).Trim();
        }

        private static string SystemFor(IReadOnlyDictionary<PbnPlayer, string> systems, PbnPlayer seat)
            => systems.TryGetValue(seat, out var name) && !string.IsNullOrWhiteSpace(name) ? name : "Brill";

        private static string HandOf(PbnGame game, PbnPlayer player)
            => game.Deal!.Hands.TryGetValue(player, out var hand)
                ? hand.ToPbnHandString()
                : throw new InvalidOperationException($"The deal has no hand for {player}.");

        /// <summary>
        /// Rejects a card the seat does not hold, one already played, and a revoke. A local
        /// Brill engine will not produce any of these, but a foreign robot can, and an
        /// unnoticed revoke silently invalidates the rest of the board.
        /// </summary>
        private static void ValidateCard(
            PbnGame game, PbnPlayer player, PbnCard card,
            List<PbnCard> cardsPlayed, List<PbnCard> trickCards, ISeatRobot robot, int trickNo)
        {
            var holding = game.Deal!.Hands[player].GetAllCards().ToList();
            if (!holding.Contains(card))
                throw new InvalidOperationException($"{robot.Name} at {player} played {card.ToPbnString()} on trick {trickNo}, which is not in that hand.");

            if (cardsPlayed.Contains(card))
                throw new InvalidOperationException($"{robot.Name} at {player} played {card.ToPbnString()} on trick {trickNo}, which was already played.");

            if (trickCards.Count > 0)
            {
                var ledSuit = trickCards[0].Suit;
                if (card.Suit != ledSuit)
                {
                    bool couldFollow = holding.Any(c => c.Suit == ledSuit && !cardsPlayed.Contains(c));
                    if (couldFollow)
                        throw new InvalidOperationException($"{robot.Name} at {player} revoked on trick {trickNo}: played {card.ToPbnString()} holding {ledSuit}.");
                }
            }
        }

        /// <summary>
        /// The seat that wins a completed trick. Mirrors the resolution /autoplay uses, so a
        /// board played here scores the same as the same board played through the service.
        /// </summary>
        private static PbnPlayer DetermineTrickWinner(List<PbnCard> trickCards, PbnPlayer leader, PbnContract contract)
        {
            var ledSuit = trickCards[0].Suit;
            PbnSuit? trump = contract.IsNoTrump ? null : contract.Suit;
            int best = 0;

            for (int i = 1; i < trickCards.Count; i++)
            {
                var card = trickCards[i];
                var bestCard = trickCards[best];
                bool cardIsTrump = trump.HasValue && card.Suit == trump.Value;
                bool bestIsTrump = trump.HasValue && bestCard.Suit == trump.Value;

                if (cardIsTrump && !bestIsTrump)
                    best = i;
                else if (cardIsTrump && bestIsTrump && RankValue(card.Rank) > RankValue(bestCard.Rank))
                    best = i;
                else if (!cardIsTrump && !bestIsTrump && card.Suit == ledSuit && bestCard.Suit == ledSuit
                         && RankValue(card.Rank) > RankValue(bestCard.Rank))
                    best = i;
                else if (!cardIsTrump && !bestIsTrump && card.Suit == ledSuit && bestCard.Suit != ledSuit)
                    best = i;
            }

            return (PbnPlayer)(((int)leader + best) % 4);
        }

        private static int RankValue(PbnRank rank) => rank switch
        {
            PbnRank.Two => 2, PbnRank.Three => 3, PbnRank.Four => 4, PbnRank.Five => 5,
            PbnRank.Six => 6, PbnRank.Seven => 7, PbnRank.Eight => 8, PbnRank.Nine => 9,
            PbnRank.Ten => 10, PbnRank.Jack => 11, PbnRank.Queen => 12, PbnRank.King => 13,
            PbnRank.Ace => 14, _ => 0
        };
    }

    public static class RobotDecisionPhase
    {
        public const string Bid = "Bid";
        public const string Play = "Play";
    }

    /// <summary>One question put to one robot, and what it answered.</summary>
    public sealed record RobotDecision(
        int Index,
        string Phase,
        PbnPlayer Seat,
        PbnPlayer Decider,
        string RobotName,
        string Transport,
        string Value,
        string? Explanation,
        TimeSpan Elapsed,
        IReadOnlyList<string> Log,
        /// <summary>The card, on a Play decision. Null for a call.</summary>
        PbnCard? Card = null)
    {
        /// <summary>Nobody knows how long it took: a match shown from a file without times (MatchReplay).</summary>
        public bool Untimed { get; init; }
    }

    public sealed record RobotTrick(
        int Number,
        PbnPlayer Leader,
        IReadOnlyList<PbnPlayer> Seats,
        IReadOnlyList<PbnCard> Cards,
        PbnPlayer Winner,
        bool WonByDeclarer,
        int DeclarerTricksAfter)
    {
        /// <summary>
        /// The defending side's running count. Every trick played goes to one side or the other,
        /// so it is the tricks played so far less declarer's -- derived rather than counted
        /// separately, which keeps the two from ever disagreeing.
        /// </summary>
        public int DefenderTricksAfter => Number - DeclarerTricksAfter;
    }

    public sealed record RobotTableResult
    {
        public required PbnGame Game { get; init; }
        public required PbnAuction Auction { get; init; }
        public required IReadOnlyList<string> Calls { get; init; }

        /// <summary>Null when the board was passed out.</summary>
        public required PbnContract? Contract { get; init; }

        public required int Tricks { get; init; }
        public required int Score { get; init; }
        public required int NsScore { get; init; }
        public required IReadOnlyList<RobotTrick> PlayedTricks { get; init; }
        public required IReadOnlyList<RobotDecision> Decisions { get; init; }

        public bool IsPassedOut => Contract == null;
    }
}
