using System;
using System.Collections.Generic;
using System.IO;

namespace Gloam.Core.Calibration
{
    /// <summary>The observer part of spotread's command line.</summary>
    internal static class SpotreadObserverArguments
    {
        /// <summary>
        /// Adds <c>-Q &lt;observer&gt;</c> for any observer other than CIE 1931, which is
        /// spotread's default; leaving the flag out keeps the 1931 command line unchanged.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// A colorimeter without a .ccss. spotread applies -Q only to spectral data (a
        /// spectrometer's spectra or a colorimeter's .ccss samples); with a .ccmx or the
        /// built-in correction it would report CIE 1931 values that Gloam would then treat
        /// as the chosen observer.
        /// </exception>
        public static List<string> Append(
            List<string> args, CieObserver observer, bool spectralMode, string? correctionFilePath)
        {
            if (observer == CieObserver.Cie1931_2)
                return args;

            bool hasCcss = !string.IsNullOrEmpty(correctionFilePath)
                && string.Equals(Path.GetExtension(correctionFilePath), ".ccss", StringComparison.OrdinalIgnoreCase)
                && File.Exists(correctionFilePath);
            if (!spectralMode && !hasCcss)
                throw new InvalidOperationException(
                    $"The {observer.DisplayName()} observer needs a .ccss spectral correction for this colorimeter. " +
                    "A .ccmx or the built-in correction gives CIE 1931 values only. " +
                    "Choose a .ccss for this display, or set the observer back to CIE 1931 2°.");

            args.Add("-Q");
            args.Add(observer.ArgyllName());
            return args;
        }
    }
}
