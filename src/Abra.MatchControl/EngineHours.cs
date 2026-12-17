using System.Globalization;

namespace Abra.MatchControl
{
    /// <summary>
    /// When an engine may play (engines.json <c>"hours"</c>), in the arena's time zone: <c>"06:00-12:00"</c>, or several
    /// windows <c>"06:00-12:00, 18:00-22:00"</c>; a window that ends before it starts runs past midnight
    /// (<c>"22:00-02:00"</c>). The round robin script's <c>-Schedule</c> windows, per engine. DownTwo, an
    /// author's own PC, is open 06:00-12:00.
    ///
    /// <para>Outside its hours a match with the engine is not STARTED (it waits in the queue, keeping its
    /// place), and one that is playing is PAUSED after the board in play (SeatMatch's pause file) and resumed
    /// when the window opens again -- so a long match plays a window a day until it is done.</para>
    ///
    /// <para><c>"closed"</c>: never open. The engine is listed (Match Control's pickers) but cannot play: a match
    /// with it is refused, and it is not offered to visitors or teams tournaments.</para>
    /// </summary>
    public sealed class EngineHours
    {
        private readonly List<(TimeSpan From, TimeSpan To)> _windows;

        public string Text { get; }

        private EngineHours(string text, List<(TimeSpan, TimeSpan)> windows)
        {
            Text = text;
            _windows = windows;
        }

        /// <summary>The arena's time zone, summer time included: the TZ setting, else Danish time.</summary>
        public static readonly TimeZoneInfo Zone = FindZone();

        private static TimeZoneInfo FindZone()
        {
            foreach (var id in new[] { Environment.GetEnvironmentVariable("TZ") ?? "", "Europe/Copenhagen", "Romance Standard Time" })
            {
                if (id.Length == 0) continue;
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
                catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { }
            }
            return TimeZoneInfo.Local;
        }

        /// <summary>No window at all (<c>"hours": "closed"</c>): the engine never plays.</summary>
        public bool Never => _windows.Count == 0;

        /// <summary>Null for no hours (always open); an exception naming what is wrong for a bad one.</summary>
        public static EngineHours? Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (text.Trim().Equals("closed", StringComparison.OrdinalIgnoreCase)) return new EngineHours("closed", new());
            var windows = new List<(TimeSpan, TimeSpan)>();
            foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var ends = part.Split('-', StringSplitOptions.TrimEntries);
                if (ends.Length != 2 || !TryTime(ends[0], out var from) || !TryTime(ends[1], out var to) || from == to)
                    throw new FormatException($"hours '{text}': '{part}' is not HH:mm-HH:mm");
                windows.Add((from, to));
            }
            return new EngineHours(text.Trim(), windows);
        }

        private static bool TryTime(string s, out TimeSpan t)
        {
            if (TimeSpan.TryParseExact(s, new[] { @"h\:mm", @"hh\:mm" }, CultureInfo.InvariantCulture, out t) && t < TimeSpan.FromDays(1)) return true;
            // "24:00" as the end of the day.
            if (s == "24:00") { t = TimeSpan.FromDays(1); return true; }
            return false;
        }

        private static DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

        public bool IsOpen(DateTime utc)
        {
            var t = Local(utc).TimeOfDay;
            foreach (var (from, to) in _windows)
                if (from < to ? t >= from && t < to : t >= from || t < to) return true;
            return false;
        }

        /// <summary>The next time (UTC) the engine opens, at or after <paramref name="utc"/>: utc itself when open.</summary>
        public DateTime NextOpen(DateTime utc)
        {
            if (IsOpen(utc) || Never) return utc;
            // Minute steps over two days: simple, and immune to the summer-time edge cases.
            var probe = new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc).AddMinutes(1);
            for (int i = 0; i < 2 * 24 * 60; i++, probe = probe.AddMinutes(1))
                if (IsOpen(probe)) return probe;
            return utc;
        }

        /// <summary>"opens 06:00" in the arena's time zone, for the page.</summary>
        public string Describe(DateTime utc)
            => Never ? "closed (change it with Hours)" : IsOpen(utc) ? $"open {Text} (arena time)" : $"closed until {Local(NextOpen(utc)):ddd HH:mm} (open {Text}, arena time)";
    }
}
