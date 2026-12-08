using Gloam.Core;
using Gloam.Core.Calibration;

namespace Gloam
{
    public partial class CalibrationReportWindow
    {
        /// <summary>
        /// The brightness the calibration aims to show for a requested PQ level: the request
        /// itself, or its tone-mapped value when the target scales or rolls off HDR.
        /// </summary>
        private double ExpectedNits(ApplyContext ctx, double requestedNits) =>
            EffectiveTarget(ctx).ToneMap is { } map ? map.Map(requestedNits, ToneMapPeakNits(ctx)) : requestedNits;

        // The ceiling the installed curve used (the measured highlight peak; without one, the
        // panel's reported peak or the ladder top when that is higher), so checks and curve agree.
        private double ToneMapPeakNits(ApplyContext ctx) => ctx.Highlight?.PeakNits ??
            System.Math.Max(ctx.Monitor.HdrPeakNits, _installedHdrLuts?.MeasuredPeakNits ?? 0.0);

        /// <summary>
        /// A coloured HDR stimulus with its reference brightness tone-mapped. The colour is
        /// scaled uniformly, which is exact for a brightness scale and approximate under the
        /// roll-off, where the per-channel curve also shifts saturated highlights.
        /// </summary>
        private ColoredHdrStimulus ExpectedStimulus(ApplyContext ctx, ColoredHdrStimulus stimulus)
        {
            double expected = ExpectedNits(ctx, stimulus.RungNits);
            if (expected == stimulus.RungNits)
                return stimulus;
            double k = expected / stimulus.RungNits;
            var r = stimulus.ReferenceXyz;
            return stimulus with { RungNits = expected, ReferenceXyz = new CieXyz(r.X * k, r.Y * k, r.Z * k) };
        }
    }
}
