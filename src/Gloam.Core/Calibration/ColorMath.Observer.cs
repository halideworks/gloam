using System;

namespace Gloam.Core.Calibration
{
    public static partial class ColorMath
    {
        /// <summary>
        /// CCT in the given observer: the blackbody temperature whose chromaticity, seen by
        /// that observer, is nearest in CIE 1960 (u,v). CIE 1931 gives the same answer as
        /// <see cref="ChromaticityToCct(Chromaticity)"/>. NaN when the observer's locus
        /// cannot be built (Argyll's spec2cie missing).
        /// </summary>
        public static double ChromaticityToCct(Chromaticity xy, CieObserver observer) =>
            observer == CieObserver.Cie1931_2 ? ChromaticityToCct(xy) : ObserverCctDuv(xy, observer).Cct;

        /// <summary>Signed Duv against the given observer's Planckian locus; see the CCT overload.</summary>
        public static double CalculateDuv(Chromaticity xy, CieObserver observer) =>
            observer == CieObserver.Cie1931_2 ? CalculateDuv(xy) : ObserverCctDuv(xy, observer).Duv;

        private static (double Cct, double Duv) ObserverCctDuv(Chromaticity xy, CieObserver observer) =>
            ObserverPlanckianLocus.Get(observer) is { } locus ? CctDuvOnLocus(xy, locus) : (double.NaN, double.NaN);

        internal static (double Cct, double Duv) CctDuvOnLocus(Chromaticity xy, ObserverPlanckianLocus.Locus locus)
        {
            // Same fallback as the 1931 path for implausible input, so callers see no new cases.
            var (u, v) = ToUcs1960(xy);
            if (!double.IsFinite(u) || !double.IsFinite(v))
                return (6500.0, 0.0);

            return OhnoSolve(u, v, locus.T, locus.U, locus.V, locus.T[0], locus.T[^1],
                cct => InterpolateUv(locus, cct));
        }

        private static (double U, double V) InterpolateUv(ObserverPlanckianLocus.Locus locus, double cct)
        {
            int hi = Array.BinarySearch(locus.T, cct);
            if (hi >= 0) return (locus.U[hi], locus.V[hi]);
            hi = Math.Clamp(~hi, 1, locus.T.Length - 1);
            int lo = hi - 1;
            double f = Math.Log(cct / locus.T[lo]) / Math.Log(locus.T[hi] / locus.T[lo]);
            return (locus.U[lo] + f * (locus.U[hi] - locus.U[lo]), locus.V[lo] + f * (locus.V[hi] - locus.V[lo]));
        }

        /// <summary>
        /// Ohno (2014) CCT/Duv against a tabulated locus (T ascending, CIE 1960 u,v).
        /// footUv gives the locus point at a CCT, used for the sign of Duv.
        /// </summary>
        private static (double Cct, double Duv) OhnoSolve(
            double u, double v, double[] T, double[] U, double[] V,
            double minKelvin, double maxKelvin, Func<double, (double U, double V)> footUv)
        {
            int n = T.Length;

            // 1) Nearest table point in (u,v).
            int m = 0;
            double bestSq = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                double du = u - U[i], dv = v - V[i];
                double sq = du * du + dv * dv;
                if (sq < bestSq) { bestSq = sq; m = i; }
            }
            m = Math.Clamp(m, 1, n - 2);

            double d1 = Hypot(u - U[m - 1], v - V[m - 1]);
            double d2 = Hypot(u - U[m],     v - V[m]);
            double d3 = Hypot(u - U[m + 1], v - V[m + 1]);
            double t1 = T[m - 1], t2 = T[m], t3 = T[m + 1];

            // 2) Triangular solution (Ohno 2014, eqs. for the chord between m-1 and m+1).
            double l = Hypot(U[m + 1] - U[m - 1], V[m + 1] - V[m - 1]);
            double cctTri = t2;
            double duvTri = 0.0;
            if (l > 1e-15)
            {
                double xproj = (d1 * d1 - d3 * d3 + l * l) / (2.0 * l);
                cctTri = t1 + (t3 - t1) * (xproj / l);
                duvTri = Math.Sqrt(Math.Max(0.0, d1 * d1 - xproj * xproj));
            }

            // 3) Parabolic refinement (better for larger |Duv|).
            double cctPar = cctTri, duvPar = duvTri;
            double denom = (t3 - t2) * (t1 - t3) * (t2 - t1);
            if (Math.Abs(denom) > 1e-30)
            {
                double a = (t1 * (d3 - d2) + t2 * (d1 - d3) + t3 * (d2 - d1)) / denom;
                double b = -(t1 * t1 * (d3 - d2) + t2 * t2 * (d1 - d3) + t3 * t3 * (d2 - d1)) / denom;
                double c = -(d1 * (t3 - t2) * t2 * t3 + d2 * (t1 - t3) * t1 * t3 + d3 * (t2 - t1) * t1 * t2) / denom;
                if (Math.Abs(a) > 1e-30)
                {
                    cctPar = -b / (2.0 * a);
                    duvPar = a * cctPar * cctPar + b * cctPar + c;
                }
            }

            // Ohno: triangular is accurate near the locus; switch to parabolic when Duv is large.
            double cct = duvTri < 0.002 ? cctTri : cctPar;
            double duvMag = duvTri < 0.002 ? duvTri : Math.Abs(duvPar);

            if (!double.IsFinite(cct)) cct = t2;
            cct = Math.Clamp(cct, minKelvin, maxKelvin);

            // 4) Sign: positive above the locus (green). Use the locus tangent at the foot point
            //    and the offset from that foot, matching the CIE 1960 "green is positive" convention.
            var (fu, fv) = footUv(cct);
            double tangentU = U[m + 1] - U[m - 1];
            double tangentV = V[m + 1] - V[m - 1];
            double cross = tangentU * (v - fv) - tangentV * (u - fu);
            double duv = cross <= 0.0 ? duvMag : -duvMag;

            return (cct, duv);
        }
    }
}
