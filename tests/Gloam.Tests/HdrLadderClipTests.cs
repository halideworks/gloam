using System;
using System.Linq;
using Xunit;
using Gloam.Core.Calibration;
using Gloam.Core;

namespace Gloam.Tests
{
    public sealed class HdrLadderClipTests
    {
        // A small patch tracks 89% of the request and clips at 890 nits from a 1000-nit request.
        // Above that, the readings creep up by meter noise, so the brightest is at 4000.
        private static double Panel(double requested) =>
            Math.Min(requested * 0.89, 890.0) + (requested > 1000 ? Math.Log10(requested / 1000) : 0);

        private static readonly MeasurementResult[] ToClip = HdrWirePatchSet.Build(508, toClip: true)
            .Select(p => new MeasurementResult
            {
                Patch = p,
                Xyz = new CieXyz(Panel(p.Nits!.Value) * 0.95, Panel(p.Nits.Value), Panel(p.Nits.Value) * 1.08),
            }).ToArray();

        [Fact]
        public void LadderToClip_IgnoresReportedPeak_AndRunsTo4000()
        {
            var nits = HdrWirePatchSet.Build(508, toClip: true).Select(p => p.Nits!.Value).ToList();
            Assert.Equal(4000.0, nits[^1]);
            Assert.Equal(nits.OrderBy(n => n), nits);
            Assert.Equal(450.0, HdrWirePatchSet.Build(508).Max(p => p.Nits!.Value));
        }

        [Fact]
        public void Build_PastClip_StopsAtLowestRequestWithin2PercentOfPeak()
        {
            var result = HdrMhc2LutBuilder.Build(ToClip, 240);
            Assert.True(result.ReachedClip);
            Assert.Equal(890.0, result.MeasuredPeakNits, 6);
            Assert.Equal(TransferFunctions.PqInverseEotf(1000.0), result.LutR[^1], 9);
            Assert.Equal(890.0, result.ToneMapCeiling(1500.0), 6);
        }

        /// <summary>
        /// The bug this replaced: joining a large-patch ladder to small-patch readings sent
        /// 290-340 nits of content to one output level, which banded highlights.
        /// </summary>
        [Fact]
        public void Build_PastClip_RisesEverywhereBelowThePeak()
        {
            var lut = HdrMhc2LutBuilder.Build(ToClip, 240).LutR;
            for (int i = 1; i < lut.Length; i++)
            {
                double content = TransferFunctions.PqEotf(i / 1023.0);
                if (content is > 1.0 and < 880.0)
                    Assert.True(lut[i] > lut[i - 1], $"flat at {content:F0} nits");
            }
        }

        [Fact]
        public void Build_LadderBelowClip_KeepsReportedPeakAsCeiling()
        {
            var ladder = HdrMhc2LutBuilderTests.SimulateWireLadder(p => TransferFunctions.PqEotf(p) * 0.9);
            var result = HdrMhc2LutBuilder.Build(ladder, 240);
            Assert.False(result.ReachedClip);
            Assert.Equal(1500.0, result.ToneMapCeiling(1500.0));
        }
    }
}
