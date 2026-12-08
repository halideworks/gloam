namespace Gloam.Core
{
    public partial class MonitorProfileData
    {
        /// <summary>
        /// Last-used CIE observer in calibration setup (CieObserver enum name). Missing means
        /// CIE 1931, which is also what profiles saved before this setting read back as.
        /// </summary>
        public string? CalibObserver { get; set; }
    }
}
