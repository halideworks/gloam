namespace Gloam.Core
{
    public partial class MonitorProfileData
    {
        /// <summary>
        /// Last-used CIE observer in calibration setup (CieObserver enum name). Missing means
        /// CIE 1931, which is also what profiles saved before this setting read back as.
        /// </summary>
        public string? CalibObserver { get; set; }

        /// <summary>Last-used HDR brightness scale (1.0 or missing = PQ standard).</summary>
        public double? CalibHdrScale { get; set; }

        /// <summary>Last-used HDR roll-off content peak in nits; missing = no roll-off.</summary>
        public double? CalibHdrSourcePeak { get; set; }
    }
}
