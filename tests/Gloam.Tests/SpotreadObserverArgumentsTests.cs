using System;
using System.IO;
using Gloam.Core.Calibration;
using Xunit;

namespace Gloam.Tests
{
    public sealed class SpotreadObserverArgumentsTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Cie1931_CommandLineUnchanged(bool spectral)
        {
            var before = SpotreadSession.BuildSpotreadArguments(1, DisplayType.LcdLed, spectral, correctionFilePath: null);
            var after = SpotreadSession.BuildSpotreadArguments(1, DisplayType.LcdLed, spectral, correctionFilePath: null,
                observer: CieObserver.Cie1931_2);

            Assert.Equal(before, after);
            Assert.DoesNotContain("-Q", after);
        }

        [Fact]
        public void Shaw_WithCcss_AddsQShaw()
        {
            string ccss = Path.Combine(Path.GetTempPath(), $"gloam-test-{Guid.NewGuid():N}.ccss");
            File.WriteAllText(ccss, CgatsValidatorTests.ValidCcss);
            try
            {
                var args = SpotreadSession.BuildSpotreadArguments(1, DisplayType.LcdLed, spectralMode: false, ccss,
                    observer: CieObserver.ShawFairchild1997_2);

                int q = args.IndexOf("-Q");
                Assert.True(q >= 0);
                Assert.Equal("shaw", args[q + 1]);
            }
            finally
            {
                File.Delete(ccss);
            }
        }

        [Fact]
        public void Shaw_Spectrometer_AddsQWithoutCorrection()
        {
            var args = SpotreadSession.BuildSpotreadArguments(1, DisplayType.LcdLed, spectralMode: true, correctionFilePath: null,
                observer: CieObserver.ShawFairchild1997_2);

            Assert.Equal("shaw", args[args.IndexOf("-Q") + 1]);
        }

        [Theory]
        [InlineData(null)]
        [InlineData(@"C:\no\such\panel.ccss")]
        [InlineData(@"C:\corrections\panel.ccmx")]
        public void Shaw_ColorimeterWithoutUsableCcss_Refused(string? correction)
        {
            var ex = Assert.Throws<InvalidOperationException>(() =>
                SpotreadSession.BuildSpotreadArguments(1, DisplayType.LcdLed, spectralMode: false, correction,
                    observer: CieObserver.ShawFairchild1997_2));
            Assert.Contains(".ccss", ex.Message);
        }
    }
}
