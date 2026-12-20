using System;
using System.Linq;

namespace Gloam.Core.Calibration
{
    /// <summary>
    /// The observer part of a Gloam profile file name, written after the target segment
    /// ("Monitor - sRGB G2.2 shaw obs - 2026-12-07 1400.icm"). The name travels with the
    /// installed profile, so the trust check knows which observer the active calibration
    /// used. CIE 1931 adds nothing, so its names are unchanged and older names read as 1931.
    /// </summary>
    public static class ProfileNameObserver
    {
        public static string Token(CieObserver observer) =>
            observer == CieObserver.Cie1931_2 ? "" : $" {observer.ArgyllName()} obs";

        public static CieObserver FromProfileName(string profileName) =>
            NonDefault().FirstOrDefault(o => profileName.Contains(Token(o) + " - ", StringComparison.OrdinalIgnoreCase));

        /// <summary>The name with any observer token removed, for matching the target segment.</summary>
        public static string StripToken(string profileName) =>
            NonDefault().Aggregate(profileName, (n, o) => n.Replace(Token(o) + " - ", " - ", StringComparison.OrdinalIgnoreCase));

        private static CieObserver[] NonDefault() =>
            Enum.GetValues<CieObserver>().Where(o => o != CieObserver.Cie1931_2).ToArray();
    }
}
