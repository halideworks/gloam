using System;
using Gloam.Core;
using Gloam.Core.Calibration;
using Gloam.ViewModels;
using Xunit;

namespace Gloam.Tests
{
    public sealed class HdrToneMapTests
    {
        private const double PanelPeak = 508.0;

        [Fact]
        public void FullScale_NoRollOff_TracksPq_AndClipsAtPeak()
        {
            var map = new HdrToneMap(1.0, null);
            Assert.Equal(200.0, map.Map(200.0, PanelPeak), 9);
            Assert.Equal(PanelPeak, map.Map(1000.0, PanelPeak), 9);
        }

        [Fact]
        public void HalfScale_Halves_And_FitsThousandNitContent()
        {
            var map = new HdrToneMap(0.5, null);
            Assert.Equal(120.0, map.Map(240.0, PanelPeak), 9);
            Assert.Equal(500.0, map.Map(1000.0, PanelPeak), 9);
        }

        /// <summary>
        /// The profile header advertises this to apps. Too low, and an app tone-maps 4000-nit
        /// content down to it before the profile scales it again.
        /// </summary>
        [Fact]
        public void ContentPeak_IsSourcePeak_OrPanelPeakOverScale()
        {
            Assert.Equal(1016.0, new HdrToneMap(0.5, null).ContentPeakNits(PanelPeak), 9);
            Assert.Equal(4000.0, new HdrToneMap(0.5, 4000.0).ContentPeakNits(PanelPeak), 9);
            Assert.Equal(1016.0, new HdrToneMap(0.5, 800.0).ContentPeakNits(PanelPeak), 9);
            Assert.Equal(PanelPeak, new HdrToneMap(1.0, null).ContentPeakNits(PanelPeak), 9);
        }

        [Fact]
        public void RollOff_KeepsBelowKnee_LandsSourcePeakOnPanelPeak_AndRises()
        {
            var map = new HdrToneMap(1.0, 1000.0);
            Assert.Equal(300.0, map.Map(300.0, PanelPeak), 6);    // BT.2390 knee is about 370 nits here
            Assert.True(map.Map(450.0, PanelPeak) < 450.0);
            Assert.Equal(PanelPeak, map.Map(1000.0, PanelPeak), 1);
            double previous = 0;
            for (double n = 1; n <= 1000; n += 1)
            {
                double v = map.Map(n, PanelPeak);
                Assert.True(v >= previous - 1e-9, $"not monotonic at {n} nits");
                previous = v;
            }
        }

        [Fact]
        public void HalfScale_WithRollOff_LandsScaledSourcePeakOnPanelPeak()
        {
            var map = new HdrToneMap(0.5, 4000.0);
            Assert.Equal(PanelPeak, map.Map(4000.0, PanelPeak), 1);
            Assert.Equal(50.0, map.Map(100.0, PanelPeak), 6);
        }

        [Fact]
        public void LutBuilder_HalfScale_DrivesPanelToHalfTheRequest()
        {
            // A panel that follows PQ exactly up to 508 nits and clips there.
            var ladder = HdrMhc2LutBuilderTests.SimulateWireLadder(p => Math.Min(TransferFunctions.PqEotf(p), PanelPeak));
            var result = HdrMhc2LutBuilder.Build(ladder, 240, toneMap: new HdrToneMap(0.5, null));

            foreach (double content in new[] { 40.0, 200.0, 800.0 })
            {
                int i = (int)Math.Round(TransferFunctions.PqInverseEotf(content) * (result.LutR.Length - 1));
                // Same tolerance as the builder's own tests: interpolation between ladder points.
                Assert.Equal(TransferFunctions.PqInverseEotf(content / 2), result.LutR[i], 0.015);
            }
        }

        [Fact]
        public void ToneMap_HandsHighlightsToThePanel_AboveTheMeasuredLadder()
        {
            // The ladder reads no higher than 424 nits (as on the G80SH); the panel reports 508.
            var ladder = HdrMhc2LutBuilderTests.SimulateWireLadder(p => Math.Min(TransferFunctions.PqEotf(p), 424.0));
            var result = HdrMhc2LutBuilder.Build(ladder, 240, toneMap: new HdrToneMap(0.5, null), panelPeakNits: PanelPeak);

            foreach (double content in new[] { 2000.0, 4000.0 })
            {
                int i = (int)Math.Round(TransferFunctions.PqInverseEotf(content) * (result.LutR.Length - 1));
                Assert.Equal(TransferFunctions.PqInverseEotf(PanelPeak), result.LutR[i], 0.005);
            }
        }

        [Fact]
        public void Shadows_BelowTheSecondLadderPoint_AreNotCrushed()
        {
            var ladder = HdrMhc2LutBuilderTests.SimulateWireLadder(TransferFunctions.PqEotf);
            var result = HdrMhc2LutBuilder.Build(ladder, 240);
            foreach (double aim in new[] { 0.25, 0.5, 1.0 })
            {
                int i = (int)Math.Round(TransferFunctions.PqInverseEotf(aim) * (result.LutR.Length - 1));
                // Interpolating in linear nits sent 0.5 nits to a signal shown at 0.055 nits.
                Assert.InRange(TransferFunctions.PqEotf(result.LutR[i]), aim * 0.85, aim * 1.15);
            }
        }

        [Fact]
        public void NoToneMap_LutIsUnchanged()
        {
            var ladder = HdrMhc2LutBuilderTests.SimulateWireLadder(p => Math.Min(TransferFunctions.PqEotf(p), PanelPeak));
            Assert.Equal(HdrMhc2LutBuilder.Build(ladder, 240).LutR, HdrMhc2LutBuilder.Build(ladder, 240, toneMap: null).LutR);
        }

        [Fact]
        public void SetupDefaults_MeanNoToneMap_AndTargetKeepsIt()
        {
            Assert.Null(CalibrationSetupViewModel.ToneMapFrom(1.0, null));
            Assert.Null(CalibrationSetupViewModel.ToneMapFrom(null, null));
            var map = CalibrationSetupViewModel.ToneMapFrom(0.5, 1000.0);
            var target = StandardTargets.Rec709Pq.WithToneMap(map).ForObserver(CieObserver.ShawFairchild1997_2).WithWhitePoint(Chromaticity.D65);
            Assert.Equal(map, target.ToneMap);
            Assert.Null(StandardTargets.Rec709Pq.ToneMap);
        }
    }
}
