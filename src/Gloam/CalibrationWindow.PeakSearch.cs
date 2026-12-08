using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Gloam.Core;
using Gloam.Core.Calibration;
using Brushes = System.Windows.Media.Brushes;

namespace Gloam
{
    /// <summary>
    /// The highlight-peak step of an HDR calibration. The user shrinks a patch to the smallest
    /// size the meter still reads fully, watching a live reading, then Gloam steps the requested
    /// brightness up to the PQ maximum and records what the panel shows. The result replaces
    /// the Windows-reported peak in the profile.
    /// </summary>
    public partial class CalibrationWindow
    {
        // Low enough that the brightness limiter does not act on small patches, so the live
        // reading only falls when the meter starts to see the black around the patch.
        private const double PeakLiveNits = 200.0;

        private HighlightPeak? _highlightPeak;
        private TaskCompletionSource<bool>? _peakChoice;

        // Clicks on the panel must not reach the measuring screen's patch-drag handler.
        private void PeakPanel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

        /// <summary>Runs the step and returns the measured peak, or null when skipped or it failed.</summary>
        private async Task<HighlightPeak?> RunPeakStepAsync()
        {
            if (_colorimeterService is not { } meter || !TryGetTargetMonitorPixelBounds(out RECT screen, out _))
                return null;

            ColorPatchBorder.Background = Brushes.Black;
            UpdateLayout();
            var corner = ColorPatchBorder.PointToScreen(new Point(0, 0));
            var centre = ColorPatchBorder.PointToScreen(
                new Point(ColorPatchBorder.ActualWidth / 2, ColorPatchBorder.ActualHeight / 2));
            double screenArea = (double)(screen.Right - screen.Left) * (screen.Bottom - screen.Top);
            string SizeText(int s) => $"{s} px, {100.0 * s * s / screenArea:F1}% of the screen";

            // Start at a 1% window; the user shrinks it from there.
            PeakSizeSlider.Maximum = Math.Max(48, Math.Round((centre.X - corner.X) * 2));
            PeakSizeSlider.Value = Math.Min(PeakSizeSlider.Maximum, Math.Round(Math.Sqrt(0.01 * screenArea) / 4) * 4);
            PeakSizeText.Text = SizeText((int)PeakSizeSlider.Value);
            void OnSize(object s, RoutedPropertyChangedEventArgs<double> e) => PeakSizeText.Text = SizeText((int)e.NewValue);
            void OnGo(object s, RoutedEventArgs e) => _peakChoice?.TrySetResult(true);
            void OnSkip(object s, RoutedEventArgs e) => _peakChoice?.TrySetResult(false);
            void OnClosed(object? s, EventArgs e) => _peakChoice?.TrySetCanceled();

            PeakHelpText.Text =
                "Gloam measures how bright small highlights get, instead of trusting the figure Windows reports. " +
                $"The patch shows {PeakLiveNits:F0} nits. Shrink it with the slider until the reading starts to fall, " +
                "then widen it a step or two so the meter sees only the patch. Then click Measure peak (about a minute).";
            PeakReadingText.Text = "";
            PeakStatusText.Text = $"Windows reports a peak of {_targetMonitor?.HdrPeakNits:F0} nits.";
            PeakGoButton.Content = "Measure peak";
            PeakSkipButton.Visibility = Visibility.Visible;
            PeakSizeSlider.ValueChanged += OnSize;
            PeakGoButton.Click += OnGo;
            PeakSkipButton.Click += OnSkip;
            Closed += OnClosed;
            PeakPanel.Visibility = Visibility.Visible;

            HdrPatchRenderer? renderer = null;
            int side = 0;
            void Show(double nits)
            {
                int wanted = (int)PeakSizeSlider.Value;
                if (renderer == null || wanted != side)
                {
                    renderer?.Dispose();
                    side = wanted;
                    renderer = new HdrPatchRenderer(
                        (int)Math.Round(centre.X) - side / 2, (int)Math.Round(centre.Y) - side / 2, side, side);
                }
                renderer.PresentNits(nits, nits, nits);
            }

            try
            {
                await meter.BeginMeasurementSessionAsync(hdrMode: true);

                // A reading is never cancelled part-way; a click takes effect after it.
                _peakChoice = new TaskCompletionSource<bool>();
                var livePatch = PeakPatch(PeakLiveNits);
                while (!_peakChoice.Task.IsCompleted)
                {
                    Show(PeakLiveNits);
                    await Task.Delay(300);
                    var m = await meter.MeasureAsync(livePatch, hdrMode: true);
                    PeakReadingText.Text = m.IsValid ? $"{m.Xyz.Y:F1} nits" : "no reading";
                }
                if (!await _peakChoice.Task)
                {
                    Log.Info("CalibrationWindow: highlight peak step skipped; the profile uses the Windows-reported peak.");
                    return null;
                }

                PeakSizeSlider.IsEnabled = PeakGoButton.IsEnabled = PeakSkipButton.IsEnabled = false;
                var readings = new List<HighlightPeakReading>();
                foreach (double level in HighlightPeak.SearchLevels)
                {
                    // Black between steps so the brightness limiter does not build up.
                    Show(0);
                    await Task.Delay(1000);
                    Show(level);
                    await Task.Delay(800);
                    var m = await meter.MeasureAsync(PeakPatch(level), hdrMode: true);
                    if (m.IsValid)
                        readings.Add(new HighlightPeakReading(level, m.Xyz.Y));
                    PeakStatusText.Text = $"Requested {level:F0} nits: " + (m.IsValid ? $"{m.Xyz.Y:F0} nits" : "no reading");
                    PeakReadingText.Text = readings.Count > 0 ? $"{readings.Max(r => r.MeasuredNits):F0} nits so far" : "";
                }
                Show(0);

                if (readings.Count < 3)
                {
                    Log.Error($"CalibrationWindow: highlight peak step got {readings.Count} valid readings; using the Windows-reported peak.");
                    return null;
                }
                var peak = new HighlightPeak(readings, side, 100.0 * side * side / screenArea);
                Log.Info($"CalibrationWindow: highlight peak {peak.PeakNits:F0} nits at {SizeText(side)} " +
                         $"(Windows reports {_targetMonitor?.HdrPeakNits:F0}); readings " +
                         string.Join(", ", readings.Select(r => $"{r.RequestedNits:F0}->{r.MeasuredNits:F1}")));

                PeakReadingText.Text = $"{peak.PeakNits:F0} nits";
                PeakStatusText.Text = $"Small-highlight peak at {SizeText(side)}. Windows reports " +
                                      $"{_targetMonitor?.HdrPeakNits:F0} nits; the profile will use the measured peak.";
                PeakSkipButton.Visibility = Visibility.Collapsed;
                PeakGoButton.Content = "Continue";
                PeakGoButton.IsEnabled = true;
                _peakChoice = new TaskCompletionSource<bool>();
                await _peakChoice.Task;
                return peak;
            }
            catch (Exception ex) when (ex is not TaskCanceledException)
            {
                Log.Error($"CalibrationWindow: highlight peak step failed ({ex.Message}); using the Windows-reported peak.");
                return null;
            }
            finally
            {
                renderer?.Dispose();
                PeakSizeSlider.ValueChanged -= OnSize;
                PeakGoButton.Click -= OnGo;
                PeakSkipButton.Click -= OnSkip;
                Closed -= OnClosed;
                PeakSizeSlider.IsEnabled = PeakGoButton.IsEnabled = PeakSkipButton.IsEnabled = true;
                PeakPanel.Visibility = Visibility.Collapsed;
                _peakChoice = null;
            }
        }

        private static ColorPatch PeakPatch(double nits) => new()
        {
            Name = $"Highlight peak {nits:F0} nits",
            DisplayRgb = new LinearRgb(0.5, 0.5, 0.5),
            Nits = nits,
            Category = PatchCategory.General,
        };
    }
}
