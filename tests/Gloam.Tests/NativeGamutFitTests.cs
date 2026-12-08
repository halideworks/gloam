using Gloam.Core;
using Gloam.Core.Calibration;
using Xunit;

namespace Gloam.Tests
{
    /// <summary>Uses the Odyssey G80SH's EDID primaries and its 2026-12-07 21:33 Shaw measurements.</summary>
    public sealed class NativeGamutFitTests
    {
        private static readonly EdidColorInfo G80shEdid = new()
        {
            RedX = 0.689, RedY = 0.303, GreenX = 0.250, GreenY = 0.716,
            BlueX = 0.146, BlueY = 0.059, WhiteX = 0.3127, WhiteY = 0.3290,
        };

        private static DisplayCharacterization ShawRun()
        {
            var r = new Chromaticity(0.6326, 0.3444);
            var g = new Chromaticity(0.3135, 0.5768);
            var b = new Chromaticity(0.1397, 0.0740);
            var w = new Chromaticity(0.3136, 0.3302);
            return new DisplayCharacterization
            {
                RedPrimary = r, GreenPrimary = g, BluePrimary = b, WhitePoint = w, PeakLuminance = 240,
                RgbToXyzMatrix = ColorMath.CalculateRgbToXyzMatrix(r, g, b, w),
            };
        }

        private static CalibrationTarget ShawTarget() =>
            StandardTargets.Rec709Pq.ForObserver(CieObserver.ShawFairchild1997_2);

        [Fact]
        public void Cie1931Target_IsUnchanged()
        {
            var target = StandardTargets.Rec709Pq;
            Assert.Same(target, NativeGamutFit.Fit(ShawRun(), target, G80shEdid));
        }

        [Fact]
        public void WithoutEdid_IsUnchanged_AndChannelDriveIsJudged()
        {
            var target = ShawTarget();
            Assert.Same(target, NativeGamutFit.Fit(ShawRun(), target, null));
            Assert.Equal(-0.07, NativeGamutFit.MinDrive(new double[3, 3], target, null, -0.07));
        }

        [Fact]
        public void ShawRun_MovesOnlyBlue_ToThePurePanelBlue()
        {
            var target = ShawTarget();
            var fitted = NativeGamutFit.Fit(ShawRun(), target, G80shEdid);

            Assert.Equal(target.RedPrimary, fitted.RedPrimary);
            Assert.Equal(target.GreenPrimary, fitted.GreenPrimary);
            Assert.Equal(target.WhitePoint, fitted.WhitePoint);
            // Pure blue measured with a BT.2020 blue signal: Shaw xy 0.1350, 0.0717. Windows'
            // sRGB blue measured 0.1388, 0.0736, so the fit must land beyond it.
            Assert.Equal(0.1350, fitted.BluePrimary.X, 0.002);
            Assert.Equal(0.0717, fitted.BluePrimary.Y, 0.002);
        }

        [Fact]
        public void ShawRun_FittedMatrix_NeedsNoNegativeSubpixel_AndPassesTheCheck()
        {
            var ch = ShawRun();
            var fitted = NativeGamutFit.Fit(ch, ShawTarget(), G80shEdid);
            var matrix = Mhc2ProfileBuilder.BuildGamutMatrix(ch, fitted);

            Assert.True(NativeGamutFit.MinDrive(matrix, fitted, G80shEdid, double.NaN) >= -0.003);
            var plan = CalibrationProfileInstaller.BuildGamutMatrixPlan(ch, ShawTarget(), nativeGamut: G80shEdid);
            Assert.Equal(fitted.BluePrimary, plan.MatrixTarget.BluePrimary);
        }

        [Fact]
        public void ShawRun_WithoutFit_StillRefusedByChannelLimit()
        {
            var ex = Assert.Throws<System.InvalidOperationException>(() =>
                CalibrationProfileInstaller.BuildGamutMatrixPlan(ShawRun(), ShawTarget()));
            Assert.Contains("needs primaries", ex.Message);
        }
    }
}
