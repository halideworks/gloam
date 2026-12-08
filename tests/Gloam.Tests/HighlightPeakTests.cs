using System;
using System.Linq;
using Xunit;
using Gloam.Core;
using Gloam.Core.Calibration;

namespace Gloam.Tests
{
    public sealed class HighlightPeakTests
    {
        // A small patch tracks 92% of the request and clips at 950 nits; reached first at 1250 requested.
        private static readonly HighlightPeak Peak = new(
            HighlightPeak.SearchLevels.Select(r => new HighlightPeakReading(r, Math.Min(r * 0.92, 950.0))).ToList(),
            160, 0.3);

        private static double Signal(double nits) => TransferFunctions.PqInverseEotf(nits);

        [Fact]
        public void PeakNits_IsBrightestReading() => Assert.Equal(950.0, Peak.PeakNits, 9);

        [Fact]
        public void RequestSignalFor_IsExactBelowReadings_InvertsWithin_AndStopsAtFirstPeakRequest()
        {
            Assert.Equal(Signal(100.0), Peak.RequestSignalFor(100.0), 12);
            Assert.Equal(Signal(500.0), Peak.RequestSignalFor(460.0), 9);
            Assert.Equal(Signal(1250.0), Peak.RequestSignalFor(950.0), 9);
            Assert.Equal(Signal(1250.0), Peak.RequestSignalFor(5000.0), 9);
        }

        /// <summary>
        /// The ladder (10% patch) clips at 424 nits. Above it, the profile must follow the
        /// small-patch response up to the measured peak, not "request = output".
        /// </summary>
        [Fact]
        public void Build_AboveLadder_FollowsHighlightResponse()
        {
            var ladder = HdrMhc2LutBuilderTests.SimulateWireLadder(p => Math.Min(TransferFunctions.PqEotf(p), 424.0));
            var lut = HdrMhc2LutBuilder.Build(ladder, 240, highlight: Peak).LutR;

            int i = (int)Math.Round(Signal(800.0) * 1023);
            Assert.Equal(Peak.RequestSignalFor(TransferFunctions.PqEotf(i / 1023.0)), lut[i], 9);
            Assert.Equal(Signal(1250.0), lut[^1], 9);
        }

        [Fact]
        public void Build_ToneMapCeiling_IsMeasuredPeak()
        {
            var ladder = HdrMhc2LutBuilderTests.SimulateWireLadder(p => Math.Min(TransferFunctions.PqEotf(p), 424.0));
            var lut = HdrMhc2LutBuilder.Build(ladder, 240, toneMap: new HdrToneMap(0.5, 4000.0), panelPeakNits: 508.0, highlight: Peak).LutR;
            Assert.Equal(Signal(1250.0), lut[^1], 3);
        }
    }
}
