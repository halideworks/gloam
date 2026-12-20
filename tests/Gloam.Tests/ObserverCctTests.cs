using System;
using System.Linq;
using Gloam.Core.Calibration;
using Xunit;

namespace Gloam.Tests
{
    public sealed class ObserverCctTests
    {
        private static readonly Chromaticity[] Whites =
        {
            new(0.3127, 0.3290), new(0.44757, 0.40745), new(0.30, 0.32), new(0.35, 0.33), new(0.28, 0.29),
        };

        [Fact]
        public void Cie1931Overloads_MatchExistingFunctions()
        {
            foreach (var xy in Whites)
            {
                Assert.Equal(ColorMath.ChromaticityToCct(xy), ColorMath.ChromaticityToCct(xy, CieObserver.Cie1931_2));
                Assert.Equal(ColorMath.CalculateDuv(xy), ColorMath.CalculateDuv(xy, CieObserver.Cie1931_2));
            }
        }

        /// <summary>
        /// The tabulated-locus path, fed the built-in 1931 locus, must reproduce the built-in
        /// 1931 CCT and Duv. This checks the observer path without needing Argyll.
        /// </summary>
        [Fact]
        public void LocusPath_WithBuiltIn1931Locus_MatchesBuiltIn()
        {
            var ts = ObserverPlanckianLocus.Temperatures().Where(t => t >= 1667.0).ToArray();
            var xyz = ts.Select(t => ColorMath.CctToChromaticity(t).ToXyz(1.0)).Select(c => (c.X, c.Y, c.Z)).ToList();
            var locus = ObserverPlanckianLocus.ToLocus(ts, xyz);

            foreach (var xy in Whites)
            {
                var (cct, duv) = ColorMath.CctDuvOnLocus(xy, locus);
                Assert.Equal(ColorMath.ChromaticityToCct(xy), cct, 1.0);
                Assert.Equal(ColorMath.CalculateDuv(xy), duv, 2e-5);
            }
        }

        [Fact]
        public void ParseXyz_ReadsXyzColumnsByName()
        {
            const string cgats = "CTI3\nBEGIN_DATA_FORMAT\nSAMPLE_ID RGB_R RGB_G RGB_B XYZ_X XYZ_Y XYZ_Z\nEND_DATA_FORMAT\n" +
                                 "BEGIN_DATA\n1 0 0 0 1.5 2.5 3.5\n2 0 0 0 4 5 6\nEND_DATA\n";
            Assert.Equal(new[] { (1.5, 2.5, 3.5), (4.0, 5.0, 6.0) }, ObserverPlanckianLocus.ParseXyz(cgats));
        }

        [Fact]
        public void BlackbodyTi3_HasOneRowPerTemperature()
        {
            var text = ObserverPlanckianLocus.BlackbodyTi3(new[] { 2000.0, 6500.0 });
            var rows = text.Split('\n').SkipWhile(l => l != "BEGIN_DATA").Skip(1).TakeWhile(l => l != "END_DATA").ToList();
            Assert.Equal(2, rows.Count);
            Assert.All(rows, r => Assert.Equal(7 + 81, r.Split(' ').Length));
        }

        /// <summary>Argyll's 1931 locus must agree with Gloam's own. Passes without checking when Gloam finds no Argyll.</summary>
        [Fact]
        public void Spec2cie1931Locus_MatchesBuiltIn_WhenArgyllInstalled()
        {
            if (ArgyllPathFinder.FindArgyllToolPath("spec2cie.exe") == null)
                return;
            var locus = ObserverPlanckianLocus.Get(CieObserver.Cie1931_2);
            Assert.NotNull(locus);
            for (int i = 0; i < locus.T.Length; i += 20)
            {
                if (locus.T[i] < 1667.0) continue;
                var c = ColorMath.CctToChromaticity(locus.T[i]);
                double d = -2.0 * c.X + 12.0 * c.Y + 3.0;
                Assert.Equal(4.0 * c.X / d, locus.U[i], 1e-4);
                Assert.Equal(6.0 * c.Y / d, locus.V[i], 1e-4);
            }
        }

        [Fact]
        public void ShawD65_HasDaylightCct_WhenArgyllInstalled()
        {
            if (ArgyllPathFinder.FindArgyllToolPath("spec2cie.exe") == null)
                return;
            var locus = ObserverPlanckianLocus.Get(CieObserver.ShawFairchild1997_2);
            Assert.NotNull(locus);
            var (cct, duv) = ColorMath.CctDuvOnLocus(CieObserver.ShawFairchild1997_2.D65(), locus);
            Assert.InRange(cct, 6000.0, 7000.0);
            Assert.InRange(duv, -0.01, 0.01);
        }
    }
}
