using System;

namespace Gloam.Core.Calibration
{
    /// <summary>
    /// What an HDR calibration should show for each requested brightness, when that should
    /// differ from the PQ standard. <paramref name="Scale"/> multiplies every brightness (0.5
    /// shows 1000-nit content at 500 nits). When <paramref name="SourcePeakNits"/> is set and the
    /// scaled content peak is above the panel's peak, brightness above a knee is compressed
    /// with the BT.2390 roll-off so the content peak lands on the panel peak instead of
    /// clipping. A target without a tone map tracks PQ exactly, as before.
    /// </summary>
    public sealed record HdrToneMap(double Scale, double? SourcePeakNits)
    {
        public Func<double, double> Curve(double panelPeakNits) => nits => Map(nits, panelPeakNits);

        /// <summary>
        /// The brightest content this map still tells apart: the roll-off's source peak, or the
        /// content that scales to the panel peak. The profile header must advertise this, because
        /// Windows reports the header peak to apps, and an app that tone-maps to the panel peak
        /// first would have its output scaled down a second time.
        /// </summary>
        public double ContentPeakNits(double panelPeakNits) => Math.Max(SourcePeakNits ?? 0.0, panelPeakNits / Scale);

        public double Map(double contentNits, double panelPeakNits)
        {
            double scaled = Math.Max(contentNits, 0.0) * Scale;
            if (!(panelPeakNits > 0))
                return scaled;
            if (SourcePeakNits is not { } source || source * Scale <= panelPeakNits)
                return Math.Min(scaled, panelPeakNits);
            return Bt2390(scaled, source * Scale, panelPeakNits);
        }

        /// <summary>
        /// BT.2390 EETF in normalised PQ: unchanged below the knee KS = 1.5·maxLum − 0.5, a
        /// Hermite spline from there to the source peak, which maps to the target peak. The
        /// black-level lift is left out: the panel's black is effectively 0.
        /// </summary>
        private static double Bt2390(double nits, double sourcePeakNits, double targetPeakNits)
        {
            double sourcePq = TransferFunctions.PqInverseEotf(sourcePeakNits);
            double e1 = Math.Min(TransferFunctions.PqInverseEotf(nits) / sourcePq, 1.0);
            double maxLum = TransferFunctions.PqInverseEotf(targetPeakNits) / sourcePq;
            double ks = 1.5 * maxLum - 0.5;
            if (e1 < ks)
                return nits;
            double t = (e1 - ks) / (1.0 - ks), t2 = t * t, t3 = t2 * t;
            double e2 = (2 * t3 - 3 * t2 + 1) * ks + (t3 - 2 * t2 + t) * (1.0 - ks) + (-2 * t3 + 3 * t2) * maxLum;
            return TransferFunctions.PqEotf(e2 * sourcePq);
        }
    }
}
