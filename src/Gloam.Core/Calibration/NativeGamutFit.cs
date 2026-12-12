using System;

namespace Gloam.Core.Calibration
{
    /// <summary>
    /// Keeps the primaries of an HDR target in a non-1931 observer inside the panel's own
    /// gamut. In HDR, Gloam's display channels are Windows' sRGB rendering, which the monitor
    /// builds from its subpixels. Windows passes negative channel values through, so a channel
    /// may go below zero as long as no subpixel has to. The EDID primaries give the subpixel
    /// mix behind each sRGB channel; that mix is physical, so it holds in any observer.
    /// </summary>
    internal static class NativeGamutFit
    {
        public static bool Applies(CalibrationTarget target, EdidColorInfo? edid) =>
            edid != null && target.IsHdr && target.Observer != CieObserver.Cie1931_2 && !target.WhitePointOnly;

        /// <summary>
        /// The target with each unreachable primary moved in a straight line toward the
        /// panel's pure subpixel, just far enough that no subpixel needs negative drive.
        /// Moving toward the pure subpixel rather than toward white keeps the colour
        /// saturated: an out-of-gamut blue becomes the panel's own deepest blue, slightly
        /// off-hue, not washed out. The white point is unchanged.
        /// </summary>
        public static CalibrationTarget Fit(DisplayCharacterization characterization, CalibrationTarget target, EdidColorInfo? edid)
        {
            if (!Applies(target, edid))
                return target;

            var toSubpixels = ChannelToSubpixel(edid!);
            var pure = PureSubpixels(characterization, toSubpixels);
            var fitted = new[] { target.RedPrimary, target.GreenPrimary, target.BluePrimary };
            for (int j = 0; j < 3; j++)
            {
                // A column's sign pattern depends only on its own primary, so each primary is
                // fitted alone. The pure subpixel itself needs no negative drive (f = 0).
                const double floor = -1e-6;
                double MinFor(double f)
                {
                    var p = new Chromaticity(
                        pure[j].X + f * (fitted[j].X - pure[j].X),
                        pure[j].Y + f * (fitted[j].Y - pure[j].Y));
                    var candidate = With(target, fitted, j, p);
                    var subpixels = ColorMath.MultiplyMatrices(
                        toSubpixels, Mhc2ProfileBuilder.BuildGamutMatrix(characterization, candidate));
                    return ColumnMin(subpixels, j);
                }

                if (MinFor(1.0) >= floor)
                    continue;
                double lo = 0.0, hi = 1.0;
                for (int i = 0; i < 40; i++)
                {
                    double mid = (lo + hi) / 2;
                    if (MinFor(mid) >= floor) lo = mid; else hi = mid;
                }
                fitted[j] = new Chromaticity(
                    pure[j].X + lo * (fitted[j].X - pure[j].X),
                    pure[j].Y + lo * (fitted[j].Y - pure[j].Y));
            }
            return target.WithPrimaries(fitted[0], fitted[1], fitted[2]);
        }

        /// <summary>
        /// The most negative drive the reachability check should see: subpixel drive when the
        /// fit applies, otherwise the channel drive it was given.
        /// </summary>
        public static double MinDrive(double[,] matrix, CalibrationTarget target, EdidColorInfo? edid, double channelMinDrive)
        {
            if (!Applies(target, edid))
                return channelMinDrive;
            var subpixels = ColorMath.MultiplyMatrices(ChannelToSubpixel(edid!), matrix);
            return Math.Min(ColumnMin(subpixels, 0), Math.Min(ColumnMin(subpixels, 1), ColumnMin(subpixels, 2)));
        }

        /// <summary>
        /// Each pure subpixel's chromaticity in the measurement's observer: the Windows
        /// channel mix that drives only that subpixel (from the EDID), through the measured
        /// channels. On the G80SH this predicts pure blue at Shaw xy 0.1357, 0.0729; measured
        /// 0.1350, 0.0717.
        /// </summary>
        internal static Chromaticity[] PureSubpixels(DisplayCharacterization characterization, double[,] toSubpixels)
        {
            var toChannels = ColorMath.Invert3x3(toSubpixels);
            var pure = new Chromaticity[3];
            for (int j = 0; j < 3; j++)
            {
                var c = new[] { toChannels[0, j], toChannels[1, j], toChannels[2, j] };
                var m = characterization.RgbToXyzMatrix;
                double x = m[0, 0] * c[0] + m[0, 1] * c[1] + m[0, 2] * c[2];
                double y = m[1, 0] * c[0] + m[1, 1] * c[1] + m[1, 2] * c[2];
                double z = m[2, 0] * c[0] + m[2, 1] * c[1] + m[2, 2] * c[2];
                pure[j] = new Chromaticity(x / (x + y + z), y / (x + y + z));
            }
            return pure;
        }

        /// <summary>Windows' sRGB channel values to the panel's subpixel drives, from the EDID (CIE 1931).</summary>
        internal static double[,] ChannelToSubpixel(EdidColorInfo edid) => ColorMath.MultiplyMatrices(
            ColorMath.Invert3x3(ColorMath.CalculateRgbToXyzMatrix(
                new Chromaticity(edid.RedX, edid.RedY), new Chromaticity(edid.GreenX, edid.GreenY),
                new Chromaticity(edid.BlueX, edid.BlueY), new Chromaticity(edid.WhiteX, edid.WhiteY))),
            ColorMath.CalculateRgbToXyzMatrix(
                Chromaticity.Rec709Red, Chromaticity.Rec709Green, Chromaticity.Rec709Blue, Chromaticity.D65));

        private static CalibrationTarget With(CalibrationTarget target, Chromaticity[] primaries, int j, Chromaticity p) =>
            target.WithPrimaries(j == 0 ? p : primaries[0], j == 1 ? p : primaries[1], j == 2 ? p : primaries[2]);

        private static double ColumnMin(double[,] m, int column) =>
            Math.Min(m[0, column], Math.Min(m[1, column], m[2, column]));
    }
}
