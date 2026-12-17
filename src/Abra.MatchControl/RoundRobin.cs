using System.Text.Json.Serialization;

namespace Abra.MatchControl
{
    /// <summary>
    /// A round robin: every pair of the engines plays one match, in rounds.
    /// </summary>
    public sealed class RoundRobinEvent
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        /// <summary>The BridgeRez event every match is sent to; null = none.</summary>
        public string? BridgerezEvent { get; set; }
        /// <summary>
        /// The field in the order given; the entry named earlier is HOME of its pairings. Each entry is
        /// "Engine" (its default card) or "Engine=Card" (<see cref="RoundRobinPlan.Entry"/>), so the same robot may be
        /// entered on two cards: "BBA=BBA-Sayc" and "BBA" are two entrants. Events from before kept plain names here
        /// and their cards in <see cref="Cards"/>.
        /// </summary>
        public List<string> Engines { get; set; } = new();
        /// <summary>
        /// Events queued before an engine could be entered twice: the card of each plain-named entry not on its
        /// default. New events leave it empty -- the card is in the entry.
        /// </summary>
        public Dictionary<string, string> Cards { get; set; } = new();
        /// <summary>The engine an entry plays with.</summary>
        public static string EngineOf(string entry) => RoundRobinPlan.Entry(entry).Engine;
        /// <summary>The entry's chosen card, null = its engine's default.</summary>
        public string? CardOf(string entry) => RoundRobinPlan.Entry(entry).Card ?? (Cards.TryGetValue(entry, out var c) ? c : null);
        /// <summary>The entry as the standings name it: "BBA (BBA-Sayc)" when it is entered with a card of its choice.</summary>
        public string Label(string entry) => CardOf(entry) is { } c ? $"{EngineOf(entry)} ({c})" : EngineOf(entry);
        /// <summary>The entry a match's team is: its engine on its card (MatchJob.Home + HomeCard); null when none is.</summary>
        public string? EntryOf(string engine, string? card) => Engines.FirstOrDefault(e =>
            EngineOf(e) == engine && string.Equals(CardOf(e), card, StringComparison.OrdinalIgnoreCase));
        /// <summary>The home entry of an event's match.</summary>
        public string HomeOf(MatchJob m) => EntryOf(m.Home, m.HomeCard) ?? m.Home;
        /// <summary>The away entry of an event's match.</summary>
        public string AwayOf(MatchJob m) => EntryOf(m.Away, m.AwayCard) ?? m.Away;
        /// <summary>Boards per match.</summary>
        public int Boards { get; set; }
        public int First { get; set; } = 1;
        /// <summary>The BigDeal seed of the event's boards (null = an upload, or an event from before the seeds).</summary>
        public string? Seed { get; set; }
        public string? PbnName { get; set; }
        public int Start { get; set; } = 1;
        /// <summary>
        /// Every round plays its own boards: with a seed, round r is dealt as SquareDeal's session r; without
        /// one (an upload, or an event from before the seeds) round r starts (r-1) x Boards after the first. Off = every
        /// match plays the same boards (comparable board by board across opponents, as the script does).
        /// </summary>
        public bool NewBoardsEachRound { get; set; }
        public int Pace { get; set; }
        public int TimePerBoard { get; set; } = 120;
        public bool ParallelRooms { get; set; } = true;
        public bool IndependentRooms { get; set; }
        public bool Stream { get; set; } = true;
        /// <summary>
        /// The matches play at once in the parallel pool (as far as the engines and the load budget allow) instead
        /// of one after another in a lane. With <see cref="Stream"/> each of them may go on the live page
        /// (<see cref="MatchJob.StreamFallback"/>): one at a time, while the streamed lane is idle, with the event's
        /// standings naming that one as playing. Off for events from before it (2026-12-12).
        /// </summary>
        public bool Parallel { get; set; }
        /// <summary>A pause after each match, so the result and standings stay on the stream (not in a parallel event).</summary>
        public int BreakSeconds { get; set; }
        public DateTime CreatedUtc { get; set; }
        public bool Cancelled { get; set; }
        /// <summary>The event's folder under &lt;data&gt;/events (its uploaded boards, standings.txt).</summary>
        public string Folder { get; set; } = "";
    }

    public sealed record PlannedMatch(int Round, string Home, string Away, int First, int Start);

    public sealed record StandingRow(string Engine, double Vp, int Net, int Matches);

    public static class RoundRobinPlan
    {
        /// <summary>
        /// One entry of a field as the form sends it: "Engine" (its default card) or "Engine=Card". Card names
        /// have no '=' or ',', so the field stays one comma-separated parameter.
        /// </summary>
        public static (string Engine, string? Card) Entry(string entry)
        {
            int eq = entry.IndexOf('=');
            if (eq < 0) return (entry.Trim(), null);
            string card = entry[(eq + 1)..].Trim();
            return (entry[..eq].Trim(), card.Length == 0 ? null : card);
        }

        /// <summary>Rounds by the circle method: n-1 for an even field, n for an odd one (one engine sits out each round).</summary>
        public static int Rounds(int engines) => engines < 2 ? 0 : engines % 2 == 0 ? engines - 1 : engines;

        /// <summary>
        /// Every pairing once, round by round, with the boards each plays. The engine listed first of a pair is
        /// home.
        /// </summary>
        public static List<PlannedMatch> Plan(IReadOnlyList<string> engines, int boards, int first, int start, bool newBoardsEachRound)
        {
            var circle = engines.Select(e => (string?)e).ToList();
            if (circle.Count % 2 == 1) circle.Add(null);
            var list = new List<PlannedMatch>();
            for (int round = 1; round < circle.Count; round++)
            {
                int offset = newBoardsEachRound ? (round - 1) * boards : 0;
                for (int i = 0; i < circle.Count / 2; i++)
                {
                    string? a = circle[i], b = circle[circle.Count - 1 - i];
                    if (a == null || b == null) continue;
                    bool aFirst = IndexOf(engines, a) < IndexOf(engines, b);
                    list.Add(new PlannedMatch(round, aFirst ? a : b, aFirst ? b : a, first + offset, start + offset));
                }
                var last = circle[^1];
                circle.RemoveAt(circle.Count - 1);
                circle.Insert(1, last);
            }
            return list;
        }

        private static int IndexOf(IReadOnlyList<string> list, string s)
        {
            for (int i = 0; i < list.Count; i++) if (list[i] == s) return i;
            return -1;
        }

        /// <summary>
        /// Scaled by the boards actually played.
        /// </summary>
        public static double Vp(int impDiff, int boards)
        {
            double tau = (Math.Sqrt(5) - 1) / 2;
            double m = Math.Abs(impDiff), b = 15 * Math.Sqrt(Math.Max(1, boards));
            double win = m >= b ? 20.0 : m == 0 ? 10.0 : 10 + 10 * (1 - Math.Pow(tau, 3 * m / b)) / (1 - Math.Pow(tau, 3));
            win = Math.Round(win, 2);
            return impDiff >= 0 ? win : Math.Round(20 - win, 2);
        }

        /// <summary>Ranked by VP, then net IMPs; engines with no result yet at the bottom with nothing.</summary>
        public static List<StandingRow> Standings(RoundRobinEvent evt, IEnumerable<MatchJob> matches)
        {
            var vp = evt.Engines.ToDictionary(e => e, _ => 0.0);
            var net = evt.Engines.ToDictionary(e => e, _ => 0);
            var count = evt.Engines.ToDictionary(e => e, _ => 0);
            foreach (var m in matches.Where(Scored))
            {
                // Each team is the entry it plays as: the same engine on two cards is two entrants.
                if (evt.EntryOf(m.Home, m.HomeCard) is not { } home || evt.EntryOf(m.Away, m.AwayCard) is not { } away) continue;
                int d = m.HomeImps!.Value - m.AwayImps!.Value;
                vp[home] += Vp(d, m.Played!.Value); net[home] += d; count[home]++;
                vp[away] += Vp(-d, m.Played!.Value); net[away] -= d; count[away]++;
            }
            return evt.Engines.Select(e => new StandingRow(e, Math.Round(vp[e], 2), net[e], count[e]))
                .OrderByDescending(r => r.Matches > 0).ThenByDescending(r => r.Vp).ThenByDescending(r => r.Net)
                .ToList();
        }

        public static bool Scored(MatchJob m) => m.State == MatchState.Finished && m.HomeImps != null && m.Played is > 0;

        /// <summary>
        /// The name a match's PBN gets on the live host (its robot view): unique in the event, as its regex wants --
        /// a team on a card of its choice has the card in it, so the same robot on two cards gets two files.
        /// </summary>
        public static string EventFileName(MatchJob m)
            => $"{Safe(Team(m.Home, m.HomeCard))}-vs-{Safe(Team(m.Away, m.AwayCard))}.pbn".ToLowerInvariant();

        private static string Team(string engine, string? card) => card == null ? engine : $"{engine}-{card}";

        private static string Safe(string s) => new string(s.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
    }
}
