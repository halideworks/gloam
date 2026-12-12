namespace Gloam.Core.Calibration
{
    public partial class ColorimeterService
    {
        /// <summary>
        /// The observer spotread reports XYZ in (its -Q option). Like the correction file,
        /// it applies to sessions opened after it is set.
        /// </summary>
        public CieObserver Observer { get; private set; } = CieObserver.Cie1931_2;

        public void SetObserver(CieObserver observer)
        {
            Observer = observer;
            Log($"Observer set to: {observer.DisplayName()}");
        }
    }
}
