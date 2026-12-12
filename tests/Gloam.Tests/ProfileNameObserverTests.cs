using Gloam.Core.Calibration;
using Gloam.Services;
using Xunit;

namespace Gloam.Tests
{
    public sealed class ProfileNameObserverTests
    {
        private const string ShawName = "Test Display - sRGB G2.2 WPonly shaw obs - 2026-12-07 1400.icm";

        [Fact]
        public void Cie1931_AddsNothing() =>
            Assert.Equal("", ProfileNameObserver.Token(CieObserver.Cie1931_2));

        [Theory]
        [InlineData("Test Display - sRGB G2.2 - 2026-01-01 1200.icm")]
        [InlineData("Foreign profile.icm")]
        public void NamesWithoutToken_ReadAsCie1931(string name) =>
            Assert.Equal(CieObserver.Cie1931_2, ProfileNameObserver.FromProfileName(name));

        [Fact]
        public void EveryObserver_RoundTripsThroughAName()
        {
            foreach (var o in System.Enum.GetValues<CieObserver>())
                Assert.Equal(o, ProfileNameObserver.FromProfileName($"Test Display - Rec.2020 PQ{ProfileNameObserver.Token(o)} - 2026-12-07 1400.icm"));
        }

        [Fact]
        public void TargetFromProfileName_IgnoresTheObserverToken()
        {
            Assert.Same(StandardTargets.SrgbGamma22, CalibrationProfileInstaller.TargetFromProfileName(ShawName));
            Assert.Equal("Test Display - sRGB G2.2 WPonly - 2026-12-07 1400.icm", ProfileNameObserver.StripToken(ShawName));
        }

        [Fact]
        public void RefinedAndRepairedNames_KeepTheObserver()
        {
            var shaw = CieObserver.ShawFairchild1997_2;
            Assert.Equal(shaw, ProfileNameObserver.FromProfileName(HdrRefinementCoordinator.BuildRefinedProfileName(ShawName)));
            Assert.Equal(shaw, ProfileNameObserver.FromProfileName(AdvancedColorProfileMigrationService.BuildRepairedProfileName(ShawName)));
        }
    }
}
