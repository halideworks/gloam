using System.Collections.Generic;
using System.Text.Json;
using Gloam.Core.Calibration;
using Xunit;

namespace Gloam.Tests
{
    public sealed class CalibrationTargetObserverTests
    {
        private const CieObserver Shaw = CieObserver.ShawFairchild1997_2;

        [Fact]
        public void StandardTargets_DefaultToCie1931() =>
            Assert.Equal(CieObserver.Cie1931_2, StandardTargets.SrgbGamma22.Observer);

        [Fact]
        public void ForObserver_Cie1931_ReturnsSameTarget()
        {
            var target = StandardTargets.SrgbGamma22;
            Assert.Same(target, target.ForObserver(CieObserver.Cie1931_2));
        }

        [Fact]
        public void ForObserver_D65Target_MovesWhiteToObserverD65AndKeepsPrimaries()
        {
            var source = StandardTargets.SrgbGamma22;
            var shaw = source.ForObserver(Shaw);

            Assert.Equal(Shaw, shaw.Observer);
            Assert.Equal(Shaw.D65(), shaw.WhitePoint);
            Assert.Equal(source.RedPrimary, shaw.RedPrimary);
            Assert.Equal(source.GreenPrimary, shaw.GreenPrimary);
            Assert.Equal(source.BluePrimary, shaw.BluePrimary);
        }

        [Fact]
        public void ForObserver_NonD65Target_KeepsItsWhite()
        {
            var d50 = new Chromaticity(0.3457, 0.3585);
            var shaw = StandardTargets.SrgbGamma22.WithWhitePoint(d50).ForObserver(Shaw);
            Assert.Equal(d50, shaw.WhitePoint);
        }

        [Fact]
        public void ForIccCharacterization_ReturnsCie1931D65()
        {
            var icc = StandardTargets.SrgbGamma22.ForObserver(Shaw).ForIccCharacterization();
            Assert.Equal(CieObserver.Cie1931_2, icc.Observer);
            Assert.Equal(Chromaticity.D65, icc.WhitePoint);
        }

        [Fact]
        public void Json_RoundTripKeepsObserver_AndMissingObserverReadsAsCie1931()
        {
            var shaw = StandardTargets.SrgbGamma22.ForObserver(Shaw);
            var json = JsonSerializer.Serialize(shaw);
            Assert.Equal(Shaw, JsonSerializer.Deserialize<CalibrationTarget>(json)!.Observer);

            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(StandardTargets.SrgbGamma22));
            var withoutObserver = new Dictionary<string, JsonElement>();
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Name != nameof(CalibrationTarget.Observer)) withoutObserver[p.Name] = p.Value;
            var old = JsonSerializer.Deserialize<CalibrationTarget>(JsonSerializer.Serialize(withoutObserver))!;
            Assert.Equal(CieObserver.Cie1931_2, old.Observer);
        }

        /// <summary>
        /// Patches carry a TargetLab worked out with the 1931 D65 white. A Shaw report must
        /// ignore it, or a perfect Shaw reproduction would show a non-zero ΔE.
        /// </summary>
        [Fact]
        public void Report_PerfectShawGreyRamp_HasZeroDeltaE()
        {
            var target = StandardTargets.SrgbGamma22.ForObserver(Shaw);
            var measurements = new List<MeasurementResult>();
            for (int i = 1; i < 16; i++)
            {
                double lvl = i / 15.0, lin = target.ApplyEotf(lvl);
                var txyz = target.LinearRgbToXyz(new LinearRgb(lin, lin, lin));
                var patch = new ColorPatch
                {
                    Name = $"Gray {i}", DisplayRgb = new LinearRgb(lvl, lvl, lvl), Category = PatchCategory.Grayscale,
                    Index = i, TargetXyz = txyz, TargetLab = ColorMath.XyzToLab(txyz),
                };
                measurements.Add(new MeasurementResult { Patch = patch, Xyz = new CieXyz(txyz.X * 120, txyz.Y * 120, txyz.Z * 120) });
            }

            var report = new CalibrationReport
            {
                MonitorDevicePath = @"MONITOR\TEST\0001", MonitorName = "Test", Target = target,
                ColorimeterModel = "Test Meter", Measurements = measurements,
                MeasuredCharacteristics = new DisplayCharacteristics
                {
                    MeasuredRed = target.RedPrimary, MeasuredGreen = target.GreenPrimary, MeasuredBlue = target.BluePrimary,
                    MeasuredWhite = target.WhitePoint, Observer = Shaw,
                },
            };

            Assert.True(report.OverallDeltaE.Average < 1e-6, $"ΔE {report.OverallDeltaE.Average}");
            Assert.Equal(ColorMath.ChromaticityToCct(target.WhitePoint, Shaw), report.MeasuredCharacteristics.MeasuredCct);
        }
    }
}
