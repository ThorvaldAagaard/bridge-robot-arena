using System.Globalization;
using System.Text;
using Abra.Shared;

namespace Abra.LiveHost
{
    /// <summary>
    /// Matches that other arenas share with this one (docs/Sharing.md), when SHARED_MATCHES=yes. Anybody on the internet can send
    /// one, so a file is never kept as it came: <see cref="SharedMatch"/> makes it again from the parts it knows. Nobody can read
    /// them here: they wait in <c>shared/&lt;year-month&gt;/</c> for the operator, who decides what is published.
    /// </summary>
    internal sealed class SharedMatches
    {
        internal const int MaxPerHour = 60;
        private const int MaxSenders = 10_000;

        private readonly string _dir;
        private readonly HashSet<string> _not;
        private readonly long _maxTotal;
        private readonly object _gate = new();
        private readonly Dictionary<string, (DateTime Since, int Count)> _senders = new();
        private readonly HashSet<string> _have = new(StringComparer.OrdinalIgnoreCase);
        private long _total;

        public bool Enabled { get; }

        /// <param name="not">Robots whose matches are not taken, with commas between.</param>
        /// <param name="maxTotal">All the matches together, in bytes: the disk is the live page's too.</param>
        public SharedMatches(string dataDir, bool enabled, string? not, long maxTotal = 2L * 1024 * 1024 * 1024)
        {
            (_dir, Enabled, _maxTotal) = (Path.Combine(dataDir, "shared"), enabled, maxTotal);
            // The two sample robots only open 1NT and follow suit: nobody learns from their matches.
            _not = $"{not},Robot A,Robot B".Split(',').Select(Plain).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!enabled || !Directory.Exists(_dir)) return;
            foreach (var f in new DirectoryInfo(_dir).EnumerateFiles("*.pbn", SearchOption.AllDirectories))
            {
                _have.Add(Path.GetFileNameWithoutExtension(f.Name));
                _total += f.Length;
            }
        }

        private static string Plain(string name) => new(name.Where(char.IsLetterOrDigit).ToArray());

        /// <summary>False when this sender has sent enough for this hour.</summary>
        public bool Admit(string sender, DateTime now)
        {
            lock (_gate)
            {
                if (_senders.Count >= MaxSenders)
                    foreach (var old in _senders.Where(s => now - s.Value.Since >= TimeSpan.FromHours(1)).Select(s => s.Key).ToList()) _senders.Remove(old);
                bool known = _senders.TryGetValue(sender, out var s);
                if (!known && _senders.Count >= MaxSenders) return false;
                if (!known || now - s.Since >= TimeSpan.FromHours(1)) s = (now, 0);
                if (s.Count >= MaxPerHour) return false;
                _senders[sender] = (s.Since, s.Count + 1);
                return true;
            }
        }

        /// <summary>Takes a match. The status is 201 for a new one, 200 for one that is here already, else the text says why not.</summary>
        public (int Status, string Text) Take(string pbn, DateTime now)
        {
            var (match, why) = SharedMatch.From(pbn);
            if (match == null) return (400, why!);
            foreach (var robot in new[] { match.Home, match.Away })
                if (_not.Contains(Plain(robot))) return (403, $"Matches with {robot} are not collected here.");
            string name = SharedMatch.FileName(match);
            byte[] bytes = Encoding.UTF8.GetBytes(match.Text);
            lock (_gate)
            {
                if (_have.Contains(name)) return (200, "That match is here already.");
                if (_total + bytes.Length > _maxTotal) return (507, "There is no room for more matches now.");
                string month = Path.Combine(_dir, now.ToString("yyyy-MM", CultureInfo.InvariantCulture));
                Directory.CreateDirectory(month);
                string path = Path.Combine(month, name + ".pbn");
                File.WriteAllBytes(path + ".tmp", bytes);
                File.Move(path + ".tmp", path, overwrite: true);
                _have.Add(name);
                _total += bytes.Length;
            }
            return (201, "Thank you.");
        }
    }
}
