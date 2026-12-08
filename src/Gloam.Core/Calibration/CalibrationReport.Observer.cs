namespace Gloam.Core.Calibration
{
    public partial class CalibrationReport
    {
        // Lab white is D65 in the target's observer. For CIE 1931 this is exactly
        // ColorMath.D65White, so 1931 reports are unchanged.
        private CieLab ToLab(CieXyz xyz) => ColorMath.XyzToLab(xyz, Target.Observer.D65().ToXyz(1.0));

        private double CctOf(Chromaticity xy) => ColorMath.ChromaticityToCct(xy, Target.Observer);

        private double DuvOf(Chromaticity xy) => ColorMath.CalculateDuv(xy, Target.Observer);
    }

    public partial class DisplayCharacteristics
    {
        /// <summary>Observer the measured chromaticities are in; missing in older JSON means CIE 1931.</summary>
        public CieObserver Observer { get; init; }
    }
}
