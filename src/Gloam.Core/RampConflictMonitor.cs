using System;
using System.Collections.Generic;
using System.Linq;

namespace Gloam.Core
{
    /// <summary>
    /// Tells a one-off gamma ramp reset (a game or driver event) from another program that
    /// keeps enforcing its own ramp. The second case flashes the screen between the two
    /// ramps for as long as both run, and restoring faster only makes it flash more.
    /// </summary>
    public sealed class RampConflictMonitor
    {
        internal const int OverwriteThreshold = 3;
        internal static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

        public const string DisplayCalLoader = "DisplayCAL Profile Loader";

        private static readonly (string ProcessName, string DisplayName)[] KnownRivals =
        {
            ("DisplayCAL-apply-profiles", DisplayCalLoader),
            ("flux", "f.lux"),
        };

        private readonly Queue<DateTime> _overwrites = new();
        private bool _reported;

        /// <summary>
        /// Records one overwrite. Returns true once per session, when overwrites are frequent
        /// enough to mean another program is competing for the ramp.
        /// </summary>
        public bool RecordOverwrite(DateTime utcNow)
        {
            if (_reported) return false;

            _overwrites.Enqueue(utcNow);
            while (utcNow - _overwrites.Peek() > Window) _overwrites.Dequeue();

            _reported = _overwrites.Count >= OverwriteThreshold;
            return _reported;
        }

        /// <summary>Friendly name of a running program known to write gamma ramps, or null.</summary>
        public static string? FindRival(IEnumerable<string> processNames)
        {
            var running = new HashSet<string>(processNames, StringComparer.OrdinalIgnoreCase);
            return KnownRivals.FirstOrDefault(r => running.Contains(r.ProcessName)).DisplayName;
        }
    }
}
