using System;
using System.Linq;
using System.Text;
using Gloam.Core.Calibration;
using Gloam.ViewModels;
using Xunit;

namespace Gloam.Tests
{
    public sealed class CieObserverTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("NotAnObserver")]
        [InlineData("99")]
        public void Parse_MissingOrUnknown_IsCie1931(string? name) =>
            Assert.Equal(CieObserver.Cie1931_2, CieObservers.Parse(name));

        [Fact]
        public void Parse_RoundTripsEveryObserver()
        {
            foreach (var o in Enum.GetValues<CieObserver>())
                Assert.Equal(o, CieObservers.Parse(o.ToString()));
        }

        [Fact]
        public void ArgyllNames_MatchSpotreadQOptions()
        {
            var names = Enum.GetValues<CieObserver>().Select(o => o.ArgyllName());
            Assert.Equal(new[] { "1931_2", "1964_10", "2015_2", "2015_10", "1955_2", "shaw", "1978_2" }, names);
        }

        [Fact]
        public void D65_Cie1931_IsTheExistingConstant() =>
            Assert.Equal(Chromaticity.D65, CieObserver.Cie1931_2.D65());

        [Fact]
        public void LabelWithObserver_NamesOnlyNon1931Observers()
        {
            var target = StandardTargets.SrgbGamma22;
            Assert.Equal(target.Name, target.LabelWithObserver());
            Assert.Equal($"{target.Name}, Shaw & Fairchild 1997 2° observer",
                target.ForObserver(CieObserver.ShawFairchild1997_2).LabelWithObserver());
        }

        /// <summary>
        /// Re-derives the hard-coded D65 values: a perfect white reflector under CIE D65,
        /// integrated by Argyll's spec2cie in each observer. Passes without checking when
        /// Gloam finds no Argyll install.
        /// </summary>
        [Fact]
        public void D65_MatchesSpec2cie_WhenArgyllInstalled()
        {
            foreach (var o in Enum.GetValues<CieObserver>())
            {
                string? output = ObserverPlanckianLocus.RunSpec2cie(WhiteReflectorTi3(), "-n", "-i", "D65", "-o", o.ArgyllName());
                if (output == null)
                    return;
                var (x, y, z) = ObserverPlanckianLocus.ParseXyz(output).Single();
                var d65 = o.D65();
                Assert.Equal(d65.X, x / (x + y + z), 6e-5);
                Assert.Equal(d65.Y, y / (x + y + z), 6e-5);
            }
        }

        [Fact]
        public void Preflight_Cie1931_HasNoMessage() =>
            Assert.Null(CalibrationSetupViewModel.ObserverPreflightMessage(CieObserver.Cie1931_2, null, spectrometer: false));

        [Theory]
        [InlineData(null)]
        [InlineData(@"C:\corrections\panel.ccmx")]
        public void Preflight_ColorimeterWithoutCcss_IsBlockingError(string? correction)
        {
            var m = CalibrationSetupViewModel.ObserverPreflightMessage(CieObserver.ShawFairchild1997_2, correction, spectrometer: false);
            Assert.Equal("ERROR", m?.Severity);
            Assert.Contains("correction", m?.Message);
        }

        [Theory]
        [InlineData(@"C:\corrections\panel.ccss", false)]
        [InlineData(null, true)]
        public void Preflight_CcssOrSpectrometer_IsInfoWithD65(string? correction, bool spectrometer)
        {
            var m = CalibrationSetupViewModel.ObserverPreflightMessage(CieObserver.ShawFairchild1997_2, correction, spectrometer);
            Assert.Equal("INFO", m?.Severity);
            Assert.Contains("0.3076, 0.3267", m?.Message);
        }

        private static string WhiteReflectorTi3()
        {
            const int bands = 81;
            var sb = new StringBuilder();
            sb.Append("CTI3\n\nDESCRIPTOR \"white\"\nORIGINATOR \"Gloam tests\"\nDEVICE_CLASS \"OUTPUT\"\nCOLOR_REP \"RGB_XYZ\"\n");
            sb.Append($"SPECTRAL_BANDS \"{bands}\"\nSPECTRAL_START_NM \"380.000000\"\nSPECTRAL_END_NM \"780.000000\"\nSPECTRAL_NORM \"1.000000\"\n\n");
            sb.Append($"NUMBER_OF_FIELDS {7 + bands}\nBEGIN_DATA_FORMAT\nSAMPLE_ID RGB_R RGB_G RGB_B XYZ_X XYZ_Y XYZ_Z");
            for (int k = 0; k < bands; k++) sb.Append($" SPEC_{380 + 5 * k}");
            sb.Append("\nEND_DATA_FORMAT\n\nNUMBER_OF_SETS 1\nBEGIN_DATA\n1 0 0 0 0 0 0");
            for (int k = 0; k < bands; k++) sb.Append(" 1.0");
            sb.Append("\nEND_DATA\n");
            return sb.ToString();
        }
    }
}
