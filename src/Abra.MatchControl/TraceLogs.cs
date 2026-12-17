using System.Globalization;
using System.Text;

namespace Abra.MatchControl
{
    /// <summary>
    /// A robot's own daily trace files, cut to the time a match ran -- for the owner mails (RequestMail.cs) of a
    /// robot that runs on the match PC in a Windows container (RoboBridge), whose log Docker's Linux engine
    /// cannot give us. engines.json <c>"logDirs"</c> names the folders as Match Control sees them.
    ///
    /// <para>Each folder holds <c>Trace-&lt;UTC date&gt;.txt</c>. A line that starts with an ISO-8601 UTC time
    /// (<c>2026-11-25T19:13:58.7Z [Information] ...</c>) sets the time; the lines without one (the AI's own
    /// blocks) go with the line before them. The file the client is still writing is read with sharing, never
    /// locked. Bytes are copied as they are (Latin-1 both ways): the AI's blocks are not valid UTF-8.</para>
    /// </summary>
    public static class TraceLogs
    {
        /// <summary>More than this of one folder is cut (the start kept, with a line saying so).</summary>
        private const int MaxBytes = 100 * 1024 * 1024;

        /// <summary>The folder's trace lines from <paramref name="fromUtc"/> to <paramref name="toUtc"/>; null with the reason when there are none.</summary>
        public static (byte[]? Text, string? Why) Read(string dir, DateTime fromUtc, DateTime toUtc)
        {
            if (!Directory.Exists(dir)) return (null, $"its log folder {dir} is not mounted into Match Control");
            var ms = new MemoryStream();
            bool anyFile = false;
            using (var writer = new StreamWriter(ms, Encoding.Latin1, leaveOpen: true) { NewLine = "\n" })
            {
                for (var day = fromUtc.Date; day <= toUtc.Date; day = day.AddDays(1))
                {
                    string file = Path.Combine(dir, $"Trace-{day:yyyy-MM-dd}.txt");
                    if (!File.Exists(file)) continue;
                    anyFile = true;
                    using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(fs, Encoding.Latin1);
                    bool inside = false;
                    string? line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (TryStamp(line, out var t))
                        {
                            if (t > toUtc) break;   // a day's file only goes forward
                            inside = t >= fromUtc;
                        }
                        if (!inside) continue;
                        writer.WriteLine(line);
                        if (ms.Length + 4096 > MaxBytes)
                        {
                            writer.WriteLine($"... cut here: more than {MaxBytes / 1048576} MB for this match.");
                            writer.Flush();
                            return (ms.ToArray(), null);
                        }
                    }
                }
            }
            if (!anyFile) return (null, $"no Trace file in {dir} for {fromUtc:yyyy-MM-dd}");
            return ms.Length == 0 ? (null, "it logged nothing while the match ran") : (ms.ToArray(), null);
        }

        /// <summary>The UTC time a trace line starts with (<c>2026-11-25T19:13:58.7Z ...</c>).</summary>
        internal static bool TryStamp(string line, out DateTime utc)
        {
            utc = default;
            if (line.Length < 20 || line[4] != '-' || line[10] != 'T') return false;
            int end = line.IndexOf(' ');
            ReadOnlySpan<char> s = end < 0 ? line.AsSpan() : line.AsSpan(0, end);
            return s.Length <= 34 && s[^1] == 'Z'
                && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc);
        }
    }
}
