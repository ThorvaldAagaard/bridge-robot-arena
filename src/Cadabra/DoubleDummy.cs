using System.Runtime.InteropServices;
using Abra.Pbn;

namespace Cadabra
{
    /// <summary>What is possible with all four hands in view.</summary>
    public interface IDoubleDummy
    {
        /// <summary>The tricks each declarer makes in each strain, or null for a deal that cannot be solved.</summary>
        IReadOnlyDictionary<(PbnPlayer Declarer, PbnSuit Strain), int>? Table(string deal);

        /// <summary>
        /// Declarer's double-dummy tricks before the first card and after each of <paramref name="cards"/> ("SA", "H2" in
        /// the order played): one number more than there are cards. Null when the play cannot be followed.
        /// </summary>
        IReadOnlyList<int>? Trace(string deal, PbnPlayer declarer, PbnSuit strain, IReadOnlyList<string> cards);
    }

    /// <summary>
    /// Bo Haglund and Soren Hein's DDS 2.9 (libdds), built from source in the Dockerfile. One call at a time: the
    /// library uses several threads itself, and its thread numbers must not be shared.
    /// </summary>
    public sealed class Dds : IDoubleDummy
    {
        private static readonly object Gate = new();
        private static bool _ready;

        private static void Prepare()
        {
            if (_ready) return;
            SetResources(1000, Math.Clamp(Environment.ProcessorCount, 1, 8));
            _ready = true;
        }

        public IReadOnlyDictionary<(PbnPlayer, PbnSuit), int>? Table(string deal)
        {
            lock (Gate)
            {
                Prepare();
                var input = new TableDeal { Cards = Text(deal, 80) };
                if (CalcDDtablePBN(input, out var result) != 1) return null;
                var table = new Dictionary<(PbnPlayer, PbnSuit), int>();
                for (int strain = 0; strain < 5; strain++)
                    for (int hand = 0; hand < 4; hand++)
                        table[((PbnPlayer)hand, (PbnSuit)strain)] = result.Tricks[strain * 4 + hand];
                return table;
            }
        }

        public IReadOnlyList<int>? Trace(string deal, PbnPlayer declarer, PbnSuit strain, IReadOnlyList<string> cards)
        {
            if (cards.Count is 0 or > 52) return null;
            lock (Gate)
            {
                Prepare();
                var start = new PlayDeal
                {
                    Trump = (int)strain, First = ((int)declarer + 1) % 4,
                    TrickSuit = new int[3], TrickRank = new int[3], Cards = Text(deal, 80),
                };
                var play = new PlayTrace { Number = cards.Count, Cards = Text(string.Concat(cards), 106) };
                if (AnalysePlayPBN(start, play, out var solved, 0) != 1) return null;
                // The trace may stop a card or two early, when nothing can change any more: the last number holds.
                return Enumerable.Range(0, cards.Count + 1).Select(i => solved.Tricks[Math.Min(i, solved.Number - 1)]).ToList();
            }
        }

        private static byte[] Text(string text, int size)
        {
            var bytes = new byte[size];
            System.Text.Encoding.ASCII.GetBytes(text, 0, Math.Min(text.Length, size - 1), bytes, 0);
            return bytes;
        }

        // dll.h of DDS 2.9.0. PbnPlayer (N E S W) and PbnSuit (S H D C NT) are numbered as DDS numbers them.
        [StructLayout(LayoutKind.Sequential)]
        private struct TableDeal { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 80)] public byte[] Cards; }

        [StructLayout(LayoutKind.Sequential)]
        private struct TableResult { [MarshalAs(UnmanagedType.ByValArray, SizeConst = 20)] public int[] Tricks; }

        [StructLayout(LayoutKind.Sequential)]
        private struct PlayDeal
        {
            public int Trump, First;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public int[] TrickSuit;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public int[] TrickRank;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 80)] public byte[] Cards;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PlayTrace { public int Number; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 106)] public byte[] Cards; }

        [StructLayout(LayoutKind.Sequential)]
        private struct PlayResult { public int Number; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 53)] public int[] Tricks; }

        [DllImport("dds")] private static extern void SetResources(int maxMemoryMb, int maxThreads);
        [DllImport("dds")] private static extern int CalcDDtablePBN(TableDeal deal, out TableResult result);
        [DllImport("dds")] private static extern int AnalysePlayPBN(PlayDeal deal, PlayTrace play, out PlayResult solved, int thread);
    }
}
