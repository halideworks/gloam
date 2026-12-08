using System;
using System.Text;
using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Gloam.Core.Calibration
{
    /// <summary>
    /// The Planckian locus as seen by a non-1931 observer. Gloam carries only the CIE 1931
    /// colour-matching functions, and Argyll's tables are AGPL, so the locus comes from running
    /// Argyll's spec2cie on blackbody spectra generated here. Built once per observer per run.
    /// </summary>
    internal static class ObserverPlanckianLocus
    {
        public sealed record Locus(double[] T, double[] U, double[] V);

        private const int StartNm = 380, EndNm = 780, StepNm = 5;
        private const double PlanckC2 = 1.4388e-2;

        private static readonly ConcurrentDictionary<CieObserver, Lazy<Locus?>> Cache = new();

        public static Locus? Get(CieObserver observer) =>
            Cache.GetOrAdd(observer, o => new Lazy<Locus?>(() => Build(o))).Value;

        /// <summary>1000 K to 25000 K in 1 % steps, the same grid as the built-in 1931 locus.</summary>
        internal static double[] Temperatures()
        {
            var ts = new List<double>();
            for (double t = 1000.0; ; t *= 1.01)
            {
                ts.Add(t);
                if (t >= 25000.0) break;
            }
            return ts.ToArray();
        }

        private static Locus? Build(CieObserver observer)
        {
            try
            {
                var ts = Temperatures();
                string? output = RunSpec2cie(BlackbodyTi3(ts), "-o", observer.ArgyllName());
                if (output == null)
                {
                    Log.Error($"ObserverPlanckianLocus: spec2cie not found; CCT in {observer.DisplayName()} unavailable");
                    return null;
                }
                var xyz = ParseXyz(output);
                if (xyz.Count != ts.Length)
                    throw new InvalidOperationException($"spec2cie returned {xyz.Count} rows for {ts.Length} spectra");
                return ToLocus(ts, xyz);
            }
            catch (Exception ex)
            {
                Log.Error($"ObserverPlanckianLocus: {observer.DisplayName()} locus failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Runs spec2cie with the given options on a CGATS file and returns its output file,
        /// or null when Argyll is not installed.
        /// </summary>
        internal static string? RunSpec2cie(string inputCgats, params string[] options)
        {
            string? spec2cie = ArgyllPathFinder.FindArgyllToolPath("spec2cie.exe");
            if (spec2cie == null)
                return null;

            string dir = Path.Combine(Path.GetTempPath(), "gloam-spec2cie-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                string input = Path.Combine(dir, "in.ti3");
                string output = Path.Combine(dir, "out.ti3");
                File.WriteAllText(input, inputCgats);

                var psi = new ProcessStartInfo(spec2cie)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = dir,
                };
                foreach (var a in options.Append(input).Append(output))
                    psi.ArgumentList.Add(a);
                using (var p = Process.Start(psi)!)
                {
                    var stdout = p.StandardOutput.ReadToEndAsync();
                    string err = p.StandardError.ReadToEnd();
                    stdout.Wait();
                    if (!p.WaitForExit(30000) || p.ExitCode != 0)
                        throw new InvalidOperationException($"spec2cie failed: {err.Trim()}");
                }
                return File.ReadAllText(output);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        internal static Locus ToLocus(double[] ts, IReadOnlyList<(double X, double Y, double Z)> xyz)
        {
            var u = new double[ts.Length];
            var v = new double[ts.Length];
            for (int i = 0; i < ts.Length; i++)
            {
                var (x, y, z) = xyz[i];
                double denom = x + 15.0 * y + 3.0 * z;
                u[i] = 4.0 * x / denom;
                v[i] = 6.0 * y / denom;
            }
            return new Locus(ts, u, v);
        }

        /// <summary>
        /// An Argyll CGATS display file holding one blackbody spectrum per temperature.
        /// Each spectrum is scaled to 100 at 560 nm so spec2cie's fixed-point XYZ output keeps
        /// enough digits in Z at 1000 K.
        /// </summary>
        internal static string BlackbodyTi3(IReadOnlyList<double> temperatures)
        {
            int bands = (EndNm - StartNm) / StepNm + 1;
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("CTI3\n\nDESCRIPTOR \"Gloam blackbody spectra\"\nORIGINATOR \"Gloam\"\n");
            sb.Append("DEVICE_CLASS \"DISPLAY\"\nCOLOR_REP \"RGB_XYZ\"\nINSTRUMENT_TYPE_SPECTRAL \"YES\"\n");
            sb.Append("NORMALIZED_TO_Y_100 \"NO\"\n");
            sb.Append(inv, $"SPECTRAL_BANDS \"{bands}\"\nSPECTRAL_START_NM \"{StartNm}.000000\"\n");
            sb.Append(inv, $"SPECTRAL_END_NM \"{EndNm}.000000\"\nSPECTRAL_NORM \"1.000000\"\n\n");
            sb.Append(inv, $"NUMBER_OF_FIELDS {7 + bands}\nBEGIN_DATA_FORMAT\nSAMPLE_ID RGB_R RGB_G RGB_B XYZ_X XYZ_Y XYZ_Z");
            for (int k = 0; k < bands; k++)
                sb.Append(inv, $" SPEC_{StartNm + StepNm * k}");
            sb.Append(inv, $"\nEND_DATA_FORMAT\n\nNUMBER_OF_SETS {temperatures.Count}\nBEGIN_DATA\n");
            for (int i = 0; i < temperatures.Count; i++)
            {
                double t = temperatures[i];
                double scale = 100.0 / Planck(560, t);
                sb.Append(inv, $"{i + 1} 0 0 0 0 0 0");
                for (int k = 0; k < bands; k++)
                    sb.Append(' ').Append((Planck(StartNm + StepNm * k, t) * scale).ToString("0.00000000e+00", inv));
                sb.Append('\n');
            }
            sb.Append("END_DATA\n");
            return sb.ToString();
        }

        private static double Planck(double nm, double t)
        {
            double m = nm * 1e-9;
            return 1.0 / (Math.Pow(m, 5.0) * (Math.Exp(PlanckC2 / (m * t)) - 1.0));
        }

        /// <summary>XYZ of each data row of an Argyll CGATS file, in file order.</summary>
        internal static List<(double X, double Y, double Z)> ParseXyz(string cgats)
        {
            var lines = cgats.Replace("\r", "").Split('\n');
            int fmt = Array.IndexOf(lines, "BEGIN_DATA_FORMAT");
            int begin = Array.IndexOf(lines, "BEGIN_DATA");
            if (fmt < 0 || begin < 0)
                throw new FormatException("No data block in spec2cie output");
            int ix = Array.IndexOf(lines[fmt + 1].Split(' ', StringSplitOptions.RemoveEmptyEntries), "XYZ_X");
            if (ix < 0)
                throw new FormatException("No XYZ_X field in spec2cie output");

            var rows = new List<(double, double, double)>();
            foreach (var line in lines.Skip(begin + 1).TakeWhile(l => l != "END_DATA"))
            {
                var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                rows.Add((double.Parse(f[ix], CultureInfo.InvariantCulture),
                    double.Parse(f[ix + 1], CultureInfo.InvariantCulture),
                    double.Parse(f[ix + 2], CultureInfo.InvariantCulture)));
            }
            return rows;
        }
    }
}
