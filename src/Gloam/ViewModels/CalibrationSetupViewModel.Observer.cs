using System;
using System.Collections.Generic;
using System.Linq;
using Gloam.Core.Calibration;

namespace Gloam.ViewModels
{
    /// <summary>One entry in the observer drop-down; the combo box shows <see cref="ToString"/>.</summary>
    public sealed record ObserverChoice(CieObserver Observer)
    {
        public override string ToString() => Observer.DisplayName();
    }

    public partial class CalibrationSetupViewModel
    {
        public IReadOnlyList<ObserverChoice> Observers { get; } =
            Enum.GetValues<CieObserver>().Select(o => new ObserverChoice(o)).ToList();

        private ObserverChoice _selectedObserverChoice = new(CieObserver.Cie1931_2);
        public ObserverChoice SelectedObserverChoice
        {
            get => _selectedObserverChoice;
            set
            {
                if (value != null && SetProperty(ref _selectedObserverChoice, value))
                    RefreshPreflight();
            }
        }

        private CieObserver SelectedObserver => _selectedObserverChoice.Observer;

        private IEnumerable<(string Severity, string Message)> ObserverPreflightMessages()
        {
            var message = ObserverPreflightMessage(
                SelectedObserver, SelectedCorrection?.Path, ColorimeterService?.ConnectedInstrumentIsSpectrometer == true);
            return message is { } m ? new[] { m } : Array.Empty<(string, string)>();
        }

        /// <summary>
        /// Null for CIE 1931. An ERROR here mentions "correction", which
        /// <see cref="CriticalStartError"/> treats as blocking.
        /// </summary>
        internal static (string Severity, string Message)? ObserverPreflightMessage(
            CieObserver observer, string? correctionPath, bool spectrometer)
        {
            if (observer == CieObserver.Cie1931_2)
                return null;
            bool hasCcss = correctionPath?.EndsWith(".ccss", StringComparison.OrdinalIgnoreCase) == true;
            if (!spectrometer && !hasCcss)
                return ("ERROR",
                    $"The {observer.DisplayName()} observer needs a .ccss spectral correction for this colorimeter. " +
                    "A .ccmx or the built-in correction gives CIE 1931 values only.");
            var d65 = observer.D65();
            return ("INFO",
                $"Measuring, targeting and reporting in the {observer.DisplayName()} observer. " +
                $"D65 white in this observer is xy {d65.X:F4}, {d65.Y:F4}.");
        }
    }
}
