namespace Abra.Pbn
{

    using System;
    using System.Collections.Generic;
    using System.Text;

    public record PbnDeal
    {
        /// <summary>
        /// The player whose hand is listed first in the PBN deal string.
        /// Changed to 'init' for immutability. Defaults to North, the PBN standard.
        /// </summary>
        public PbnPlayer FirstHandPlayer { get; init; } = PbnPlayer.N;

        /// <summary>
        /// A dictionary containing the hand for each of the four players.
        /// Changed to 'init' for immutability.
        /// </summary>
        public Dictionary<PbnPlayer, PbnHand> Hands { get; init; } = new Dictionary<PbnPlayer, PbnHand>();

        public string? Comment { get; init; }

        /// <summary>
        /// Default constructor for creating an empty or partially built deal.
        /// </summary>
        public PbnDeal() { }

        /// <summary>
        /// Creates a new PbnDeal directly from a dictionary of hands.
        /// This is the constructor needed by the parallel DealFinder.
        /// </summary>
        /// <param name="hands">The dictionary containing the four hands for the deal.</param>
        /// <param name="firstHandPlayer">Optional: The player to list first. Defaults to North.</param>
        public PbnDeal(Dictionary<PbnPlayer, PbnHand> hands, PbnPlayer firstHandPlayer = PbnPlayer.N)
        {
            // It's good practice to validate the input.
            if (hands == null || hands.Count != 4)
            {
                throw new ArgumentException("A PBN deal must contain exactly four hands.", nameof(hands));
            }

            this.Hands = hands;
            this.FirstHandPlayer = firstHandPlayer;
        }

        public override string ToString() => ToPbnDealString();

        public string ToPbnDealString()
        {
            // The check for PbnPlayer.Unknown is less critical now that the property defaults to N.
            if (Hands.Count != 4)
            {
                return "N:... ... ... ..."; // Default for an incomplete deal
            }

            var sbDeal = new StringBuilder();
            sbDeal.Append(FirstHandPlayer.ToChar());
            sbDeal.Append(":");

            PbnPlayer currentPlayer = FirstHandPlayer;
            for (int i = 0; i < 4; i++)
            {
                if (Hands.TryGetValue(currentPlayer, out PbnHand? hand) && hand != null)
                {
                    sbDeal.Append(hand.ToPbnHandString());
                }
                else
                {
                    sbDeal.Append("..."); // Placeholder for a missing hand
                }

                if (i < 3) sbDeal.Append(" ");

                currentPlayer = currentPlayer.GetNextPlayer();
            }
            return sbDeal.ToString();
        }

        /// <summary>
        /// Checks that the four hands really are a legal deal: four hands of thirteen cards,
        /// every card in the pack dealt exactly once. Returns one human-readable line per
        /// problem, or an empty list when the deal is legal.
        /// </summary>
        /// <remarks>
        /// A deal that reads fine in a diagram can still be illegal -- a mistyped rank turns
        /// into a duplicated card plus a missing one, and the hands still show thirteen each.
        /// DDS rejects such a deal outright (RETURN_DUPLICATE_CARDS), so the double-dummy
        /// table silently disappears; call this first to say WHY.
        /// </remarks>
        public IReadOnlyList<string> Validate()
        {
            var problems = new List<string>();

            if (Hands.Count != 4)
            {
                problems.Add($"Deal has {Hands.Count} hand(s), expected 4.");
                return problems;
            }

            var owners = new Dictionary<string, List<PbnPlayer>>();
            foreach (var (player, hand) in Hands)
            {
                if (hand == null)
                {
                    problems.Add($"{player} has no hand.");
                    continue;
                }

                if (hand.TotalCards != 13)
                {
                    problems.Add($"{player} has {hand.TotalCards} cards, expected 13.");
                }

                foreach (var card in hand.AllCards())
                {
                    var key = card.ToString();
                    if (!owners.TryGetValue(key, out var holders))
                    {
                        holders = new List<PbnPlayer>();
                        owners[key] = holders;
                    }
                    holders.Add(player);
                }
            }

            foreach (var suit in new[] { PbnSuit.Spades, PbnSuit.Hearts, PbnSuit.Diamonds, PbnSuit.Clubs })
            {
                for (PbnRank rank = PbnRank.Two; rank <= PbnRank.Ace; rank++)
                {
                    var name = $"{suit.ToChar()}{rank.ToChar()}";
                    if (!owners.TryGetValue(name, out var holders))
                    {
                        problems.Add($"{name} is missing from the deal.");
                    }
                    else if (holders.Count > 1)
                    {
                        problems.Add($"{name} is held by {string.Join(" and ", holders)}.");
                    }
                }
            }

            return problems;
        }

        /// <summary>True when <see cref="Validate"/> finds nothing wrong.</summary>
        public bool IsLegal() => Validate().Count == 0;
    }
}
