using Abra.Pbn;

namespace Abra.Pbn
{
    public static class Scoring
    {
        /// <summary>
        /// The recorded result relative to the contract -- <c>+2</c>, <c>=</c>, <c>-1</c> -- or null
        /// when there is no usable contract or result (a bidding-only PBN, a passed-out board).
        /// </summary>
        public static string? FormatResultRelative(string? contract, string? result)
        {
            if (string.IsNullOrWhiteSpace(contract) || string.IsNullOrWhiteSpace(result)) return null;
            string c = contract.Trim();
            if (c.Length == 0 || c[0] < '1' || c[0] > '7') return null;
            if (!int.TryParse(result.Trim(), out int tricks) || tricks < 0 || tricks > 13) return null;

            int diff = tricks - (c[0] - '0' + 6);
            return diff == 0 ? "=" : diff > 0 ? $"+{diff}" : diff.ToString();
        }

        /// <summary>
        /// Converts a score difference into International Match Points (IMPs).
        /// Uses the standard WBF IMP scale.
        /// </summary>
        /// <param name="difference">The difference in scores between two results.</param>
        /// <returns>The signed IMP value (positive if difference is positive, negative if difference is negative).</returns>
        public static int DifferenceToImps(int difference)
        {
            int absDiff = Math.Abs(difference);
            int imp = absDiff switch
            {
                < 20 => 0,
                < 50 => 1,
                < 90 => 2,
                < 130 => 3,
                < 170 => 4,
                < 220 => 5,
                < 270 => 6,
                < 320 => 7,
                < 370 => 8,
                < 430 => 9,
                < 500 => 10,
                < 600 => 11,
                < 750 => 12,
                < 900 => 13,
                < 1100 => 14,
                < 1300 => 15,
                < 1500 => 16,
                < 1750 => 17,
                < 2000 => 18,
                < 2250 => 19,
                < 2500 => 20,
                < 3000 => 21,
                < 3500 => 22,
                < 4000 => 23,
                _ => 24
            };
            return difference >= 0 ? imp : -imp;
        }

        // C# equivalent of the TRICK_VAL dictionary, using your Trump enum/class
        private static readonly Dictionary<PbnSuit, int> _trickValues = new()
            {
                { PbnSuit.Clubs, 20 },
                { PbnSuit.Diamonds, 20 },
                { PbnSuit.Hearts, 30 },
                { PbnSuit.Spades, 30 },
                { PbnSuit.NoTrump, 30 } // Base value, extra 10 is added separately
            };

        // Pre-calculated penalty arrays for undertricks
        // Vulnerable
        private static readonly int[] _vulnUndoubledPenalties = Enumerable.Repeat(100, 13).ToArray();
        private static readonly int[] _vulnDoubledPenalties = new[] { 200, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300 };
        private static readonly int[] _vulnRedoubledPenalties = new[] { 400, 600, 600, 600, 600, 600, 600, 600, 600, 600, 600, 600, 600 };

        // Not Vulnerable
        private static readonly int[] _notVulnUndoubledPenalties = Enumerable.Repeat(50, 13).ToArray();
        private static readonly int[] _notVulnDoubledPenalties = new[] { 100, 200, 200, 300, 300, 300, 300, 300, 300, 300, 300, 300, 300 };
        private static readonly int[] _notVulnRedoubledPenalties = new[] { 200, 400, 400, 600, 600, 600, 600, 600, 600, 600, 600, 600, 600 };

        /// <summary>
        /// Calculates the duplicate bridge score for a given contract and result.
        /// </summary>
        /// <param name="contract">The contract being played.</param>
        /// <param name="isDeclarerVulnerable">Whether the declaring side is vulnerable.</param>
        /// <param name="tricksTaken">The number of tricks taken by the declaring side.</param>
        /// <returns>The final score.</returns>
        public static int CalculateScore(PbnContract contract, bool isDeclarerVulnerable, int tricksTaken)
        {
            // Handle a passed-out board
            if (contract == null || contract.Level == 0) // Assuming Level 0 means "Pass"
            {
                return 0;
            }

            int level = contract.Level;
            int target = 6 + level;

            if (tricksTaken >= target)
            {
                // --- Contract Made ---
                int baseScore = _trickValues[contract.Suit] * level;
                if (contract.Suit == PbnSuit.NoTrump)
                {
                    baseScore += 10;
                }

                int bonus = 0;

                // Apply doubling/redoubling to base score
                if (contract.IsRedoubled)
                {
                    baseScore *= 4;
                    bonus += 100; // Insult bonus
                }
                else if (contract.IsDoubled)
                {
                    baseScore *= 2;
                    bonus += 50; // Insult bonus
                }

                // Game and Slam Bonuses
                if (baseScore < 100)
                {
                    bonus += 50; // Part-score bonus
                }
                else
                {
                    bonus += isDeclarerVulnerable ? 500 : 300; // Game bonus
                }

                if (level == 6) // Small Slam
                {
                    bonus += isDeclarerVulnerable ? 750 : 500;
                }
                else if (level == 7) // Grand Slam
                {
                    bonus += isDeclarerVulnerable ? 1500 : 1000;
                }

                // Overtrick Score
                int overtricks = tricksTaken - target;
                int overtrickScore = 0;
                if (overtricks > 0)
                {
                    if (contract.IsRedoubled)
                    {
                        overtrickScore = overtricks * (isDeclarerVulnerable ? 400 : 200);
                    }
                    else if (contract.IsDoubled)
                    {
                        overtrickScore = overtricks * (isDeclarerVulnerable ? 200 : 100);
                    }
                    else
                    {
                        overtrickScore = overtricks * _trickValues[contract.Suit];
                    }
                }

                return baseScore + overtrickScore + bonus;
            }
            else
            {
                // --- Contract Failed ---
                int undertricks = target - tricksTaken;
                int[] penalties;

                if (isDeclarerVulnerable)
                {
                    if (contract.IsRedoubled) penalties = _vulnRedoubledPenalties;
                    else if (contract.IsDoubled) penalties = _vulnDoubledPenalties;
                    else penalties = _vulnUndoubledPenalties;
                }
                else // Not vulnerable
                {
                    if (contract.IsRedoubled) penalties = _notVulnRedoubledPenalties;
                    else if (contract.IsDoubled) penalties = _notVulnDoubledPenalties;
                    else penalties = _notVulnUndoubledPenalties;
                }

                // Sum the penalties for the number of undertricks
                return -penalties.Take(undertricks).Sum();
            }
        }
    }
}
