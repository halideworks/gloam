using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Gloam.Core;
using Gloam.Core.Calibration;
using Brushes = System.Windows.Media.Brushes;

namespace Gloam
{
    /// <summary>
    /// The patch-size step of an HDR calibration. OLED brightness limiting depends on how much
    /// of the screen is lit, so the whole HDR run uses the smallest patch the meter still reads
    /// fully, on black. The user shrinks the patch while watching a live reading.
    /// </summary>
    public partial class CalibrationWindow
    {
        // Low enough that the brightness limiter does not act on small patches, so the live
        // reading only falls when the meter starts to see the black around the patch.
        private const double SizeLiveNits = 200.0;

        private TaskCompletionSource<bool>? _sizeChoice;

        // Clicks on the panel must not reach the measuring screen's patch-drag handler.
        private void PatchSizePanel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

        /// <summary>
        /// Runs the step. Returns true when the user chose a size, which the run then uses,
        /// or false when skipped or the step could not run.
        /// </summary>
        private async Task<bool> RunPatchSizeStepAsync()
        {
            // Light around the patch adds to the brightness limiter's load for every reading.
            MeasurementSurround.Background = ProgressStrip.Background = PatchSizePanel.Background = Brushes.Black;
            if (_colorimeterService is not { } meter || !TryGetTargetMonitorPixelBounds(out RECT screen, out _))
                return false;

            ColorPatchBorder.Background = Brushes.Black;
            UpdateLayout();
            double pxPerDip = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            var corner = ColorPatchBorder.PointToScreen(new Point(0, 0));
            var centre = ColorPatchBorder.PointToScreen(
                new Point(ColorPatchBorder.ActualWidth / 2, ColorPatchBorder.ActualHeight / 2));
            double screenArea = (double)(screen.Right - screen.Left) * (screen.Bottom - screen.Top);
            string SizeText(int s) => $"{s} px, {100.0 * s * s / screenArea:F1}% of the screen";

            // Start at a 1% window, or the current patch when that is smaller.
            SizeSlider.Maximum = Math.Max(48, Math.Round((centre.X - corner.X) * 2));
            SizeSlider.Value = Math.Min(SizeSlider.Maximum, Math.Round(Math.Sqrt(0.01 * screenArea) / 4) * 4);
            SizeValueText.Text = SizeText((int)SizeSlider.Value);
            void OnSize(object s, RoutedPropertyChangedEventArgs<double> e) => SizeValueText.Text = SizeText((int)e.NewValue);
            void OnGo(object s, RoutedEventArgs e) => _sizeChoice?.TrySetResult(true);
            void OnSkip(object s, RoutedEventArgs e) => _sizeChoice?.TrySetResult(false);
            void OnClosed(object? s, EventArgs e) => _sizeChoice?.TrySetCanceled();

            SizeHelpText.Text =
                "The monitor dims large bright areas, so the whole HDR run measures a small patch on black. " +
                $"The patch shows {SizeLiveNits:F0} nits. Shrink it with the slider until the reading starts to fall, " +
                "then widen it a step or two so the meter sees only the patch.";
            SizeReadingText.Text = "";
            SizeStatusText.Text = "Skip keeps the normal patch and stops the brightness steps near the peak Windows reports.";
            SizeGoButton.Content = "Use this size";
            SizeSlider.ValueChanged += OnSize;
            SizeGoButton.Click += OnGo;
            SizeSkipButton.Click += OnSkip;
            Closed += OnClosed;
            PatchSizePanel.Visibility = Visibility.Visible;

            HdrPatchRenderer? renderer = null;
            int side = 0;
            try
            {
                await meter.BeginMeasurementSessionAsync(hdrMode: true);

                // A reading is never cancelled part-way; a click takes effect after it.
                _sizeChoice = new TaskCompletionSource<bool>();
                var livePatch = new ColorPatch
                {
                    Name = $"Patch size {SizeLiveNits:F0} nits",
                    DisplayRgb = new LinearRgb(0.5, 0.5, 0.5),
                    Nits = SizeLiveNits,
                    Category = PatchCategory.General,
                };
                while (!_sizeChoice.Task.IsCompleted)
                {
                    int wanted = (int)SizeSlider.Value;
                    if (renderer == null || wanted != side)
                    {
                        renderer?.Dispose();
                        side = wanted;
                        renderer = new HdrPatchRenderer(
                            (int)Math.Round(centre.X) - side / 2, (int)Math.Round(centre.Y) - side / 2, side, side);
                    }
                    renderer.PresentNits(SizeLiveNits, SizeLiveNits, SizeLiveNits);
                    await Task.Delay(300);
                    var m = await meter.MeasureAsync(livePatch, hdrMode: true);
                    SizeReadingText.Text = m.IsValid ? $"{m.Xyz.Y:F1} nits" : "no reading";
                }
                if (!await _sizeChoice.Task)
                {
                    Log.Info("CalibrationWindow: patch-size step skipped; the HDR run uses the normal patch.");
                    return false;
                }

                _patchSize = (int)Math.Round(side / pxPerDip);
                UpdatePatchSize();
                UpdateLayout();
                Log.Info($"CalibrationWindow: HDR run uses a {SizeText(side)} patch (last reading {SizeReadingText.Text}).");
                return true;
            }
            catch (Exception ex) when (ex is not TaskCanceledException)
            {
                Log.Error($"CalibrationWindow: patch-size step failed ({ex.Message}); the HDR run uses the normal patch.");
                return false;
            }
            finally
            {
                renderer?.Dispose();
                SizeSlider.ValueChanged -= OnSize;
                SizeGoButton.Click -= OnGo;
                SizeSkipButton.Click -= OnSkip;
                Closed -= OnClosed;
                PatchSizePanel.Visibility = Visibility.Collapsed;
                _sizeChoice = null;
            }
        }
    }
}
