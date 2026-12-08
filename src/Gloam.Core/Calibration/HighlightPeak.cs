using System;
using System.Collections.Generic;
using System.Linq;

namespace Gloam.Core.Calibration
{
    /// <summary>One small-patch reading: the brightness requested on the wire and what the panel showed.</summary>
    public sealed record HighlightPeakReading(double RequestedNits, double MeasuredNits);

    /// <summary>
    /// How bright the panel gets for a small highlight, measured with a small patch on black.
    /// OLED brightness limiting depends on how much of the screen is lit, so this peak is
    /// higher than the main ladder's, and higher or lower than the peak Windows reports. It
    /// replaces the reported peak as the tone-map ceiling and as the peak the profile reports
    /// to apps, and it tells the profile which request reaches that peak.
    /// </summary>
    public sealed record HighlightPeak(IReadOnlyList<HighlightPeakReading> Readings, int PatchPixels, double WindowPercent)
    {
        /// <summary>Requested levels for the search: overlapping the ladder top, then up to the PQ maximum.</summary>
        public static readonly IReadOnlyList<double> SearchLevels =
            new[] { 200.0, 300, 400, 500, 600, 700, 800, 1000, 1250, 1500, 2000, 3000, 4000, 10000 };

        public double PeakNits => Readings.Max(r => r.MeasuredNits);

        /// <summary>
        /// The wire signal that shows <paramref name="nits"/> on a small highlight. Below the
        /// first reading the request is taken as exact. At or above the peak it is the lowest
        /// request that reached the peak, so nothing is asked of the panel that it cannot add.
        /// </summary>
        public double RequestSignalFor(double nits)
        {
            var points = Readings
                .OrderBy(r => r.RequestedNits)
                .Select(r => (P: TransferFunctions.PqInverseEotf(r.RequestedNits), Nits: r.MeasuredNits))
                .ToList();
            for (int i = 1; i < points.Count; i++)
                if (points[i].Nits < points[i - 1].Nits)
                    points[i] = (points[i].P, points[i - 1].Nits);
            if (nits <= points[0].Nits)
                return TransferFunctions.PqInverseEotf(Math.Max(nits, 0.0));
            return HdrMhc2LutBuilder.InverseResponse(points, Math.Min(nits, points[^1].Nits));
        }
    }
}
