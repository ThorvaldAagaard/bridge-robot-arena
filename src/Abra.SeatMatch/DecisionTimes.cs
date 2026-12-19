using System.Globalization;
using System.Text;
using Abra.SeatMatch;
using Abra.Pbn;

namespace Abra.SeatMatch
{
    /// <summary>
    /// The thinking time of every call and card of one room, written into the match PBN as the standard's own
    /// tables: PBN 2.1 §5.4 <c>[AuctionTimeTable]</c> and §5.8 <c>[PlayTimeTable]</c>. Before 2026-12-01 each
    /// decision's time was measured (the clocks, <c>_timing.json</c>, the live page) and then thrown away, so a
    /// reviewer could not see which cards took a robot over its time -- only a robot that keeps its own trace
    /// could say. From 2026-12-01 to 2026-12-09 they were written as private escape lines (<c>% Times v1</c>,
    /// <c>% AuctionTimes</c>, <c>% PlayTimes</c>), which the match viewer still reads.
    ///
    /// <code>
    /// % Times v2 (seconds with tenths; dummy's cards are declarer's time)
    /// % TimeUsed NS 53.1; EW 325.4
    /// [AuctionTimeTable "Time"]
    /// 0.1
    /// 2.3
    /// ...
    /// [PlayTimeTable "Time"]
    /// 0.6
    /// 43.2
    /// ...
    /// </code>
    ///
    /// One row per token, in the order of the tokens in <c>[Auction]</c> / <c>[Play]</c>, as the standard
    /// says. <c>[Play]</c> is laid out by seat column, not in played order, so a row's time is the card's
    /// in the same place -- which is also why there is no <c>TotalTime</c> column: in that order it would
    /// not always increase. The standard's time is whole seconds (<c>SS</c>); tenths are the one liberty
    /// taken. A card not played (a claim) is <c>-</c>, irrelevant; a decision the table did not time is
    /// <c>?</c>, unknown (§5.2). The two escape lines go before the tables, never between their rows.
    /// The tables follow the play's <c>*</c> (on a passed-out board, the auction's notes).
    /// </summary>
    internal static class DecisionTimes
    {
        public const string Version = "v2";

        /// <summary>Appends the time sections of one room. Nothing when the table made no decisions.</summary>
        public static void Append(StringBuilder sb, RobotTableResult table)
        {
            var decisions = table.Decisions;
            if (decisions == null || decisions.All(d => d.Untimed)) return;

            sb.AppendLine($"% Times {Version} (seconds with tenths; dummy's cards are declarer's time)");

            // Each side's total, charged to the seat that DECIDED (declarer for dummy), as the clocks are.
            TimeSpan ns = TimeSpan.Zero, ew = TimeSpan.Zero;
            foreach (var d in decisions)
            {
                if (d.Decider is PbnPlayer.N or PbnPlayer.S) ns += d.Elapsed;
                else ew += d.Elapsed;
            }
            sb.AppendLine($"% TimeUsed NS {Seconds(ns)}; EW {Seconds(ew)}");

            // The calls, in the order they were made: the n-th Bid decision is the n-th call.
            var callTimes = decisions.Where(d => d.Phase == RobotDecisionPhase.Bid).ToList();
            sb.AppendLine("[AuctionTimeTable \"Time\"]");
            for (int i = 0; i < table.Calls.Count; i++)
                sb.AppendLine(i < callTimes.Count && !callTimes[i].Untimed ? Seconds(callTimes[i].Elapsed) : "?");

            if (!table.IsPassedOut && table.PlayedTricks.Count > 0)
            {
                // A card is played once, so it identifies its decision. Same columns as AppendPbn's [Play]:
                // every trick under the first trick's leader.
                var cardTimes = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
                foreach (var d in decisions)
                    if (d.Phase == RobotDecisionPhase.Play && !d.Untimed && d.Card is { } card)
                        cardTimes[card.ToPbnString()] = d.Elapsed;

                var first = table.PlayedTricks[0].Leader;
                sb.AppendLine("[PlayTimeTable \"Time\"]");
                foreach (var trick in table.PlayedTricks)
                {
                    var row = new string[4];
                    Array.Fill(row, "-");
                    for (int i = 0; i < trick.Seats.Count; i++)
                    {
                        int column = (((int)trick.Seats[i] - (int)first) + 4) % 4;
                        row[column] = cardTimes.TryGetValue(trick.Cards[i].ToPbnString(), out var t) ? Seconds(t) : "?";
                    }
                    foreach (var cell in row) sb.AppendLine(cell);
                }
            }
        }

        private static string Seconds(TimeSpan t) =>
            t.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
    }
}
