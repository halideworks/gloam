using System;
using Gloam.Core;
using Xunit;

namespace Gloam.Tests
{
    public class RampConflictMonitorTests
    {
        private static readonly DateTime Start = new(2026, 12, 22, 17, 18, 13, DateTimeKind.Utc);

        [Fact]
        public void RepeatedOverwrites_ReportOnce()
        {
            // The first overwrites from the log of the DisplayCAL conflict this was added for.
            var monitor = new RampConflictMonitor();

            Assert.False(monitor.RecordOverwrite(Start));
            Assert.False(monitor.RecordOverwrite(Start.AddSeconds(20)));
            Assert.True(monitor.RecordOverwrite(Start.AddSeconds(90)));
            Assert.False(monitor.RecordOverwrite(Start.AddSeconds(100)));
        }

        [Fact]
        public void OccasionalGameResets_AreNotAConflict()
        {
            var monitor = new RampConflictMonitor();

            for (int i = 0; i < 10; i++)
                Assert.False(monitor.RecordOverwrite(Start.AddMinutes(3 * i)));
        }

        [Theory]
        [InlineData("displaycal-APPLY-profiles", "DisplayCAL Profile Loader")]
        [InlineData("flux", "f.lux")]
        [InlineData("DisplayCAL", null)]
        public void FindRival_NamesKnownRampWriters(string process, string? expected)
        {
            Assert.Equal(expected, RampConflictMonitor.FindRival(new[] { "explorer", process }));
        }
    }
}
