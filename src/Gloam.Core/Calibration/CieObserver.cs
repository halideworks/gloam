using System;

namespace Gloam.Core.Calibration
{
    /// <summary>
    /// CIE standard observer that the meter reports XYZ in and that targets are computed in.
    /// Every member is one ArgyllCMS 3.5.0 accepts for spotread's <c>-Q</c> option.
    /// </summary>
    public enum CieObserver
    {
        Cie1931_2 = 0,
        Cie1964_10,
        Cie2015_2,
        Cie2015_10,
        StilesBurch1955_2,
        ShawFairchild1997_2,
        JuddVos1978_2,
    }

    public static class CieObservers
    {
        public static string ArgyllName(this CieObserver observer) => observer switch
        {
            CieObserver.Cie1931_2 => "1931_2",
            CieObserver.Cie1964_10 => "1964_10",
            CieObserver.Cie2015_2 => "2015_2",
            CieObserver.Cie2015_10 => "2015_10",
            CieObserver.StilesBurch1955_2 => "1955_2",
            CieObserver.ShawFairchild1997_2 => "shaw",
            CieObserver.JuddVos1978_2 => "1978_2",
            _ => throw new ArgumentOutOfRangeException(nameof(observer), observer, null),
        };

        public static string DisplayName(this CieObserver observer) => observer switch
        {
            CieObserver.Cie1931_2 => "CIE 1931 2°",
            CieObserver.Cie1964_10 => "CIE 1964 10°",
            CieObserver.Cie2015_2 => "CIE 2015 2°",
            CieObserver.Cie2015_10 => "CIE 2015 10°",
            CieObserver.StilesBurch1955_2 => "Stiles & Burch 1955 2°",
            CieObserver.ShawFairchild1997_2 => "Shaw & Fairchild 1997 2°",
            CieObserver.JuddVos1978_2 => "Judd & Vos 1978 2°",
            _ => throw new ArgumentOutOfRangeException(nameof(observer), observer, null),
        };

        /// <summary>
        /// Chromaticity of CIE illuminant D65 as this observer sees it.
        /// CIE 1931 returns the standards constant (0.3127, 0.3290) so the default path is
        /// unchanged. The other values were computed with ArgyllCMS 3.5.0
        /// <c>spec2cie -i D65 -o &lt;observer&gt;</c> on a perfect reflector; the same
        /// command gives (0.31273, 0.32902) for 1931. CieObserverTests re-derives them
        /// when Argyll is installed.
        /// </summary>
        public static Chromaticity D65(this CieObserver observer) => observer switch
        {
            CieObserver.Cie1931_2 => Chromaticity.D65,
            CieObserver.Cie1964_10 => new Chromaticity(0.31382, 0.33100),
            CieObserver.Cie2015_2 => new Chromaticity(0.31345, 0.33080),
            CieObserver.Cie2015_10 => new Chromaticity(0.31379, 0.33127),
            CieObserver.StilesBurch1955_2 => new Chromaticity(0.31155, 0.32874),
            CieObserver.ShawFairchild1997_2 => new Chromaticity(0.30761, 0.32670),
            CieObserver.JuddVos1978_2 => new Chromaticity(0.31603, 0.33508),
            _ => throw new ArgumentOutOfRangeException(nameof(observer), observer, null),
        };

        /// <summary>Reads a stored enum name; missing or unknown values mean CIE 1931.</summary>
        public static CieObserver Parse(string? name) =>
            Enum.TryParse(name, out CieObserver observer) && Enum.IsDefined(observer)
                ? observer
                : CieObserver.Cie1931_2;

        /// <summary>Target name for display; non-1931 targets also name their observer.</summary>
        public static string LabelWithObserver(this CalibrationTarget target) =>
            target.Observer == CieObserver.Cie1931_2
                ? target.Name
                : $"{target.Name}, {target.Observer.DisplayName()} observer";
    }
}
