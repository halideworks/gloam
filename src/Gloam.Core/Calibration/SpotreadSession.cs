using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Gloam.Core.Calibration
{
    /// <summary>
    /// A single emission spectrum as reported by a spectrometer: <see cref="Values"/>
    /// evenly spaced from <see cref="StartNm"/> to <see cref="EndNm"/> inclusive.
    /// </summary>
    public sealed record SpectralSample(double StartNm, double EndNm, IReadOnlyList<double> Values)
    {
        public int Bands => Values.Count;

        /// <summary>Wavelength of band <paramref name="index"/> in nm.</summary>
        public double WavelengthAt(int index) =>
            Bands <= 1 ? StartNm : StartNm + index * (EndNm - StartNm) / (Bands - 1);
    }

    /// <summary>One spectrometer reading: the integrated XYZ plus the raw spectrum.</summary>
    public sealed record SpectralReading(CieXyz Xyz, SpectralSample Spectrum);

    /// <summary>
    /// A long-running spotread.exe session used to drive a whole calibration from a single
    /// process. This replaces the old per-patch <c>spotread -O</c> pattern which spawned a
    /// fresh process for every measurement — that pattern was fragile (USB re-enumeration
    /// between patches, silent exit-zero on connect failure, no way to distinguish
    /// "couldn't connect" from "measurement returned nothing") and produced the "gets to
    /// the patches then doesn't read" symptom observed on i1 Display Plus hardware.
    ///
    /// DisplayCAL uses the same pattern this class implements: start spotread in
    /// interactive mode with ARGYLL_NOT_INTERACTIVE=1, wait for the ready prompt, then
    /// send a single character + newline per measurement and parse the XYZ line from
    /// stdout.
    /// </summary>
    internal sealed class SpotreadSession : IAsyncDisposable
    {
        private static readonly char[] SpectralValueSeparators = { ',', ' ', '\t' };

        // "Result is XYZ: X Y Z, D50 Lab: ..." — we also accept bare "XYZ:" lines some
        // builds emit in non-interactive mode.
        private static readonly Regex XyzPattern = new(
            @"XYZ:\s*([+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?)\s+([+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?)\s+([+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // "Diagnostic: Failed to locate display type matching 'o'" (spotread.c usage() call
        // after inst_get_disptype_index fails). The selector is quoted as printed.
        private static readonly Regex DisplayTypeRejectedPattern = new(
            @"Failed to locate display type matching '([^']+)'",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Spectral header emitted by spotread -s with a spectrometer, e.g.
        //   "Spectrum from 380.000000 to 730.000000 nm in 36 steps"
        // Wording/precision varies across Argyll versions: the trailing noun after the count
        // is "steps" on some builds, "bands"/"samples" on others, and absent entirely on a
        // few. We therefore key on the integer count and make the trailing word OPTIONAL —
        // being too strict here means the spectrum never collects, the read times out, and
        // the whole session is poisoned. The band-count sanity checks in HandleSpectralLine
        // (3..10000, end > start) still guard against a garbage match. The values themselves
        // follow on the same line (after the header) and/or on subsequent lines, comma or
        // whitespace separated, possibly wrapped.
        private static readonly Regex SpectrumHeaderPattern = new(
            @"Spectrum\s+from\s+([+-]?\d+\.?\d*)\s+to\s+([+-]?\d+\.?\d*)\s+nm\s+in\s+(\d+)(?:\s+(?:steps|bands|samples))?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Fragments that indicate spotread is ready to accept the next measurement trigger.
        // Exact wording varies across Argyll versions, so we match fragments not whole lines.
        private static readonly string[] ReadyFragments =
        {
            "any other key to take",
            "to take a reading",
            "to commence",
            "hit esc or q",
            "place instrument",
            "instrument is ready"
        };

        // Fragments that mark a line as a CALIBRATION prompt rather than a measurement-ready
        // prompt. A spectrometer (i1 Pro / ColorMunki) runs a white/dark reference
        // calibration before emissive reads, and its calibration prompt — e.g. "Place
        // instrument on its reference tile, and press any key to start calibration" —
        // contains "place instrument", which is also a measurement-ready fragment. In
        // spectral mode we must NOT treat such a line as measurement-ready, or we would fire
        // a read trigger in the middle of calibration. Colorimeters skip calibration (-N),
        // so this only matters when spectralMode is set.
        private static readonly string[] CalibrationPromptFragments =
        {
            "calibrat",           // "start calibration", "calibrate", "calibration position"
            "reference tile",     // i1 Pro white reference tile
            "reference position",
            "on its reference",
            "onto its reference",
            "white reference"
        };

        private static bool IsCalibrationPrompt(string lowerLine)
        {
            foreach (var fragment in CalibrationPromptFragments)
            {
                if (lowerLine.Contains(fragment))
                    return true;
            }
            return false;
        }

        // Fragments that indicate a hard failure — no point waiting for measurement to arrive.
        // These phrasings are specific enough to match anywhere in a line.
        private static readonly string[] FatalFragments =
        {
            "failed to open",
            "not connected",
            "instrument did not",
            "unable to initialise",
            "no instrument found",
            "couldn't find an instrument"
        };

        // The instrument answered but physically refuses to read the screen (i1 DisplayPro
        // with the ambient-light diffuser rotated over the sensor, probe in ambient
        // orientation, …). spotread prints this IMMEDIATELY on the read attempt — before
        // this classification the run silently waited out the 30 s measurement timeout
        // three times and failed with no explanation, hiding an instantly user-correctable
        // problem (2026-07-09 field failure).
        private static readonly string[] ProbePositionFragments =
        {
            "sensor being in the wrong position",
            "ambient filter should be removed",
            "sensor should be facing the display",
        };

        // Generic error tokens are only fatal when they START the message. Matching
        // "error: "/"error-" anywhere in the line (as this class used to) aborts runs on
        // harmless instrument-info output that merely mentions the word (e.g. correction
        // descriptions or verbose status lines containing "... error compensation ...").
        // Argyll prefixes its real failures as either "Error - ..." / "error: ..." at the
        // start of the line, or "spotread: Error - ..."; both shapes are handled here.
        private static readonly string[] FatalLinePrefixes =
        {
            "error: ",
            "error - ",
            "error-"
        };

        private static bool IsFatalErrorLine(string lowerLine)
        {
            string t = lowerLine.TrimStart();
            const string toolPrefix = "spotread:";
            if (t.StartsWith(toolPrefix, StringComparison.Ordinal))
                t = t.Substring(toolPrefix.Length).TrimStart();

            foreach (var prefix in FatalLinePrefixes)
            {
                if (t.StartsWith(prefix, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        // When spotread hit ERROR_SHARING_VIOLATION (err 32) opening the HID handle, it
        // means another process has the device open. V2.3.1 reports this clearly; V3.3.0
        // silently swallows the error and exits 0. See the `OpenedHidOk` marker below for
        // how we detect the V3.3.0 variant.
        private static readonly string[] SharingViolationFragments =
        {
            "err 32",
            "error 32",
            "lasterror 32",
            "sharing violation"
        };

        // Markers that mean "spotread has started trying to connect to the instrument."
        // If any of these appear and the process later exits 0 without a ready prompt,
        // the HID open silently failed — almost always a sharing violation.
        //
        // "connecting to the instrument" is printed with plain -v, which is what we use.
        // "about to open HID port" only shows with -D 9 full debug; kept as a fallback
        // in case we ever turn debug up.
        private static readonly string[] HidOpenAttemptMarkers =
        {
            "connecting to the instrument",
            "about to open hid port"
        };

        private readonly Process? _process;
        private readonly TaskCompletionSource<bool> _readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _stateLock = new();
        private readonly StringBuilder _recentLog = new();
        private TaskCompletionSource<CieXyz>? _pendingMeasurement;

        // Spectral measurement state (spectral mode only). A spectral reading completes
        // when BOTH the XYZ line and the announced number of spectral values have arrived;
        // Argyll versions differ on whether the spectrum precedes or follows the XYZ line,
        // so arrival order is not assumed. Guarded by _stateLock.
        private TaskCompletionSource<SpectralReading>? _pendingSpectral;
        private CieXyz? _spectralXyz;
        private double _spectralStartNm;
        private double _spectralEndNm;
        private int _spectralExpectedCount;
        private System.Collections.Generic.List<double>? _spectralValues;

        private volatile string? _fatalError;
        private volatile bool _disposed;

        // Set when spotread rejects our -y selector ("Failed to locate display type matching
        // 'o'"). spotread then prints its usage, including the connected instrument's own -y
        // table, and exits. Everything after the diagnostic is kept in _usageCapture so the
        // table can be parsed and the session restarted with a selector the instrument lists.
        private volatile bool _displayTypeRejected;
        private readonly StringBuilder _usageCapture = new();
        private const int MaxUsageCaptureChars = 32_000;
        private volatile bool _attemptedHidOpen;
        private volatile bool _sharingViolationSeen;
        private volatile bool _poisoned;

        // True when this session drives a spectrometer (spotread -s). Set once before the
        // process starts, then read on the output-reader thread. Gates the calibration-prompt
        // ready guard (a spectrometer's calibration prompt must not be read as "ready").
        private volatile bool _spectralMode;
        private readonly Action<string> _log;

        // Process interaction seams. Production wires these to the real spotread process;
        // the internal test constructor substitutes fakes so the trigger/timeout/poison
        // protocol can be exercised without spawning an executable.
        private readonly Func<string, Task> _writeInput;
        private readonly Func<bool> _hasExited;
        private readonly Action _killProcess;

        // Per-measurement timeout. Internal-settable so tests don't wait 30 real seconds.
        internal TimeSpan MeasureTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// True once a per-measurement timeout has occurred. A timed-out trigger is still
        /// queued inside spotread: when its XYZ line eventually arrives it would complete
        /// the NEXT measurement's wait, silently attributing a stale reading to the wrong
        /// patch (off-by-one for the rest of the run). A poisoned session refuses further
        /// measurements; the owner must kill it and start a fresh session.
        /// </summary>
        public bool IsPoisoned => _poisoned;

        private SpotreadSession(Process process, Action<string> log)
        {
            _process = process;
            _log = log;
            _writeInput = async text =>
            {
                await process.StandardInput.WriteAsync(text);
                await process.StandardInput.FlushAsync();
            };
            _hasExited = () => process.HasExited;
            _killProcess = () =>
            {
                try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            };
            process.OutputDataReceived += (_, e) => OnLine(e.Data, isError: false);
            process.ErrorDataReceived  += (_, e) => OnLine(e.Data, isError: true);
            process.Exited += OnExited;
        }

        /// <summary>
        /// Test-only constructor: runs the session protocol against fake process hooks.
        /// Output lines are injected via <see cref="SimulateOutputLine"/>.
        /// </summary>
        internal SpotreadSession(Func<string, Task> writeInput, Action killProcess, Action<string> log)
        {
            _process = null;
            _log = log;
            _writeInput = writeInput;
            _hasExited = () => false;
            _killProcess = killProcess;
        }

        /// <summary>Test-only: feeds a line as if spotread had printed it.</summary>
        internal void SimulateOutputLine(string line, bool isError = false) => OnLine(line, isError);

        /// <summary>Test-only: the fatal error recorded from output parsing, if any.</summary>
        internal string? FatalErrorForTest => _fatalError;

        /// <summary>
        /// Whether this session drives a spectrometer. Production sets it in
        /// <see cref="StartAsync"/>; tests set it on a fake-harness session to exercise the
        /// spectral-mode calibration-prompt ready guard.
        /// </summary>
        internal bool SpectralMode
        {
            get => _spectralMode;
            set => _spectralMode = value;
        }

        /// <summary>Test-only: true once the startup ready prompt has been observed.</summary>
        internal bool ReadyForTest => _readyTcs.Task.IsCompletedSuccessfully;

        /// <summary>
        /// Spawns a spotread.exe in interactive mode and waits for the ready prompt.
        /// Throws if spotread can't talk to the instrument, with a diagnostic that
        /// includes the last few lines of spotread output (not just "no color data").
        /// </summary>
        public static async Task<SpotreadSession> StartAsync(
            string spotreadPath,
            int instrumentIndex,
            DisplayType displayType,
            bool hdrMode,
            Action<string> log,
            CancellationToken cancellationToken,
            string? correctionFilePath = null,
            bool spectralMode = false,
            IReadOnlyList<SpotreadDisplayTypeEntry>? displayTypeTable = null,
            string? instrumentDescriptor = null, CieObserver observer = CieObserver.Cie1931_2)
        {
            // NOTE (flag hygiene): spotread's -H flag is HIGH-RESOLUTION SPECTRAL mode and
            // only applies to spectrometers (i1 Pro etc.) — it is NOT an "HDR mode". This
            // session used to pass -H when hdrMode was true; on colorimeters (i1 Display
            // Plus and friends) that is at best ignored and at worst rejected. HDR vs SDR
            // needs no spotread flag at all: the instrument reports absolute cd/m² either
            // way. The hdrMode parameter is retained because the SDR and HDR measurement
            // phases still deliberately run in SEPARATE sessions (ColorimeterService keys
            // its persistent session on it), so the instrument re-initializes across the
            // OS display-mode flip.
            _ = hdrMode;

            var args = BuildSpotreadArguments(instrumentIndex, displayType, spectralMode, correctionFilePath,
                displayTypeTable, out string? selectorReason, observer);
            if (selectorReason != null)
                log($"spotread -y selector for {displayType}: {selectorReason}");

            try
            {
                return await StartProcessAsync(spotreadPath, args, spectralMode, displayTypeTable, log, cancellationToken);
            }
            catch (DisplayTypeRejectedException rejected)
            {
                // The table spotread printed while rejecting the selector comes from the
                // instrument it actually opened, so it outranks the one captured at detection
                // (which may be empty, stale, or from another instrument). Retry once with it.
                var table = SpotreadDisplayTypeTable.ForInstrument(rejected.Table, instrumentDescriptor);
                var retryArgs = BuildSpotreadArguments(instrumentIndex, displayType, spectralMode, correctionFilePath,
                    table, out string? retryReason, observer);
                if (retryArgs.SequenceEqual(args))
                {
                    // Same selector again (a merged two-meter table the descriptor could not
                    // scope): drop every row that carries it and resolve once more.
                    string rejectedSelector = args[args.IndexOf("-y") + 1];
                    table = table.Where(e => !e.HasSelector(rejectedSelector)).ToList();
                    retryArgs = BuildSpotreadArguments(instrumentIndex, displayType, spectralMode, correctionFilePath,
                        table, out retryReason, observer);
                }
                if (table.Count == 0 || retryArgs.SequenceEqual(args))
                    throw;

                log($"spotread rejected the -y selector; retrying with {retryReason}. " +
                    $"Instrument -y table: {SpotreadDisplayTypeTable.Describe(table)}");
                return await StartProcessAsync(spotreadPath, retryArgs, spectralMode, table, log, cancellationToken);
            }
        }

        /// <summary>
        /// Thrown by <see cref="StartProcessAsync"/> when spotread exited because it did not
        /// accept the <c>-y</c> selector. Carries the <c>-y</c> table spotread printed on
        /// the way out (empty if the output was cut off). Derives from
        /// <see cref="InvalidOperationException"/> so existing callers need no new handling.
        /// </summary>
        internal sealed class DisplayTypeRejectedException : InvalidOperationException
        {
            public DisplayTypeRejectedException(string message, IReadOnlyList<SpotreadDisplayTypeEntry> table)
                : base(message)
            {
                Table = table;
            }

            public IReadOnlyList<SpotreadDisplayTypeEntry> Table { get; }
        }

        /// <summary>
        /// The <c>-y</c> table the session's selector was resolved against. After a retry this
        /// is the table spotread itself printed, which callers should keep for later sessions.
        /// </summary>
        public IReadOnlyList<SpotreadDisplayTypeEntry> EffectiveDisplayTypeTable { get; private set; }
            = Array.Empty<SpotreadDisplayTypeEntry>();

        private static async Task<SpotreadSession> StartProcessAsync(
            string spotreadPath,
            List<string> args,
            bool spectralMode,
            IReadOnlyList<SpotreadDisplayTypeEntry>? displayTypeTable,
            Action<string> log,
            CancellationToken cancellationToken)
        {
            var psi = new ProcessStartInfo(spotreadPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(spotreadPath)
            };
            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            // Puts spotread into line-at-a-time mode so WriteAsync(" \r\n") triggers a
            // measurement rather than being swallowed by its raw-key reader.
            psi.Environment["ARGYLL_NOT_INTERACTIVE"] = "1";

            // Kill any orphaned spotread from a previous run before starting. If the app was
            // closed mid-calibration, its spotread can outlive it and keep the colorimeter's
            // USB handle open, which makes the next calibration fail to connect. Only one
            // spotread should ever be talking to the probe at a time.
            KillStraySpotread(log);

            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var session = new SpotreadSession(process, log)
            {
                SpectralMode = spectralMode,
                EffectiveDisplayTypeTable = displayTypeTable ?? Array.Empty<SpotreadDisplayTypeEntry>()
            };
            // Disposed by the finally block unless the ready prompt arrives, which hands the
            // session to the caller.
            SpotreadSession? owned = session;

            log($"SpotreadSession starting: {spotreadPath} {string.Join(" ", args)}");
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            // Connection-phase timeout. On healthy hardware spotread takes 1–3s to open
            // the HID, initialize the i1D3 firmware, and emit the ready prompt.
            // 15s gives plenty of margin without making a stuck process feel like the
            // app has hung.
            using var startupCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            startupCts.CancelAfter(TimeSpan.FromSeconds(15));

            try
            {
                await session._readyTcs.Task.WaitAsync(startupCts.Token);
                log("SpotreadSession ready.");
                owned = null;
                return session;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // spotread's exit is observed before its last stderr lines are delivered, and
                // the -y rejection diagnostic and usage table are among them. Drain first,
                // then decide why it failed.
                if (process.HasExited || session._displayTypeRejected)
                    await session.DrainOutputAsync();
                if (session._displayTypeRejected)
                {
                    var table = session.UsageDisplayTypeTable;
                    throw new DisplayTypeRejectedException(session.BuildDisplayTypeRejectedMessage(table), table);
                }
                if (ex is OperationCanceledException)
                {
                    throw new InvalidOperationException(
                        "Colorimeter did not become ready within 15 seconds. " +
                        "Another application (DisplayCAL's profile loader, i1Profiler) may be " +
                        "holding the device, or the USB driver needs to be installed.\n\n" +
                        "Recent spotread output:\n" + session.SnapshotRecentLog());
                }
                throw;
            }
            finally
            {
                if (owned != null)
                    await owned.DisposeAsync();
            }
        }

        /// <summary>
        /// Waits (bounded) for the process to exit and its redirected output to reach EOF, so
        /// every usage line has passed through <see cref="OnLine"/>.
        /// </summary>
        private async Task DrainOutputAsync()
        {
            if (_process == null) return;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Still running or still writing after 3 s; parse whatever was captured.
            }
            catch (InvalidOperationException)
            {
                // Process already released.
            }
        }

        /// <summary>
        /// The <c>-y</c> table parsed from the usage text spotread printed after rejecting
        /// our selector. Empty until <see cref="DisplayTypeRejected"/> is set.
        /// </summary>
        internal IReadOnlyList<SpotreadDisplayTypeEntry> UsageDisplayTypeTable
        {
            get
            {
                string captured;
                lock (_stateLock) captured = _usageCapture.ToString();
                return SpotreadDisplayTypeTable.Parse(captured);
            }
        }

        /// <summary>True once spotread reported that it does not accept the -y selector.</summary>
        internal bool DisplayTypeRejected => _displayTypeRejected;

        private string BuildDisplayTypeRejectedMessage(IReadOnlyList<SpotreadDisplayTypeEntry> table)
        {
            string head = _fatalError ?? "spotread rejected the display type selector.";
            return table.Count > 0
                ? $"{head} Selectors this instrument accepts: {SpotreadDisplayTypeTable.Describe(table)}"
                : $"{head} spotread exited before listing the selectors this instrument accepts.";
        }

        /// <summary>
        /// Builds spotread's command-line arguments. Extracted so the colorimeter-vs-
        /// spectrometer flag differences can be unit-tested without spawning a process.
        ///
        /// -v (verbose): makes Argyll 3.x print the hid_open_port lines we use to tell a
        /// silent HID-open failure (V3.3.0 bug, exits 0 with no error) apart from a normal
        /// connect. Deliberately NO -O: that flag exits before emitting a usable prompt when
        /// stdin is redirected and stdout is piped.
        ///
        /// Two flags are COLORIMETER-ONLY and are omitted in spectral mode:
        ///  • -N skips the instrument's power-up calibration. A colorimeter (i1 Display Plus
        ///    etc.) has no lens-cap/dark calibration, so -N is safe and avoids a ~5s stall.
        ///    A SPECTROMETER (i1 Pro / ColorMunki) generally REQUIRES a white/dark reference
        ///    calibration before emissive reads; -N there can make spotread refuse, or emit
        ///    uncalibrated spectra that still parse — silently undermining accuracy. So in
        ///    spectral mode we let spotread run its own calibration.
        ///  • -y &lt;display type&gt; selects a colorimeter's per-technology correction. It is
        ///    meaningless for a spectrometer (which measures the emission spectrum directly)
        ///    and spotread may warn/reject it, so it is omitted in spectral mode.
        ///
        /// Spectral mode adds -s (print the raw emission spectrum after each reading) and -H
        /// (the instrument's high-resolution spectral mode, ~3.3 nm bins on an i1 Pro).
        /// </summary>
        internal static List<string> BuildSpotreadArguments(
            int instrumentIndex,
            DisplayType displayType,
            bool spectralMode,
            string? correctionFilePath,
            IReadOnlyList<SpotreadDisplayTypeEntry>? displayTypeTable = null, CieObserver observer = CieObserver.Cie1931_2)
            => BuildSpotreadArguments(instrumentIndex, displayType, spectralMode, correctionFilePath,
                displayTypeTable, out _, observer);

        /// <param name="displayTypeTable">
        /// The connected instrument's <c>-y</c> table as parsed from <c>spotread -?</c>, or
        /// null/empty when the instrument was not enumerated. The selector is resolved against
        /// it so spotread is never handed a letter the instrument does not list.
        /// </param>
        /// <param name="displayTypeReason">Why that selector was chosen (for the log); null in spectral mode.</param>
        internal static List<string> BuildSpotreadArguments(
            int instrumentIndex,
            DisplayType displayType,
            bool spectralMode,
            string? correctionFilePath,
            IReadOnlyList<SpotreadDisplayTypeEntry>? displayTypeTable,
            out string? displayTypeReason, CieObserver observer = CieObserver.Cie1931_2)
        {
            displayTypeReason = null;
            var args = new List<string> { "-v" };

            if (!spectralMode)
                args.Add("-N"); // colorimeter-only: skip power-up dark calibration

            args.Add("-c");
            args.Add(instrumentIndex.ToString(CultureInfo.InvariantCulture));
            args.Add("-e");

            if (!spectralMode)
            {
                // colorimeter-only: display-type correction (a spectrometer needs none)
                string selector = SpotreadDisplayTypeTable.Resolve(displayType, displayTypeTable, out string reason);
                displayTypeReason = $"-y {selector} ({reason})";
                args.Add("-y");
                args.Add(selector);
            }

            if (spectralMode)
            {
                args.Add("-s");
                args.Add("-H");
            }

            // Spectral correction sample (.ccss) or matrix (.ccmx): replaces the generic
            // display-type calibration with one matched to the actual panel spectrum.
            // Essential on narrow-primary panels (QD-OLED) where the generic corrections
            // misplace the white point by several ΔE.
            if (!string.IsNullOrEmpty(correctionFilePath) && File.Exists(correctionFilePath))
            {
                // Defense-in-depth: never pass a malformed correction file to spotread — it
                // could come from a hand-edited path or a stale/older DB entry. CcssDatabaseClient
                // validates on save, but a file that landed here any other way is still checked.
                if (!CgatsValidator.IsValidFile(correctionFilePath))
                    throw new InvalidOperationException(
                        $"The meter correction file is not a valid CGATS correction:\n{correctionFilePath}\n" +
                        "Re-download it from the corrections database, or clear it to use the built-in display-type correction.");
                args.Add("-X");
                args.Add(correctionFilePath);
            }

            return SpotreadObserverArguments.Append(args, observer, spectralMode, correctionFilePath);
        }

        /// <summary>
        /// Triggers a single measurement and returns the XYZ result.
        /// Call serially — only one measurement may be in flight per session.
        /// </summary>
        public async Task<CieXyz> MeasureAsync(CancellationToken cancellationToken)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SpotreadSession));
            if (_poisoned)
                throw new InvalidOperationException(
                    "spotread session was poisoned by a measurement timeout and must be restarted. " +
                    "The timed-out trigger is still queued inside spotread; reusing this session " +
                    "would attribute its late reading to the wrong patch.");
            if (_fatalError != null)
                throw new InvalidOperationException($"spotread session failed: {_fatalError}");
            if (_hasExited())
                throw new InvalidOperationException(
                    $"spotread exited unexpectedly (code {TryGetExitCode()}).\nRecent output:\n{SnapshotRecentLog()}");

            var tcs = new TaskCompletionSource<CieXyz>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_stateLock)
            {
                if (_pendingMeasurement != null || _pendingSpectral != null)
                    throw new InvalidOperationException("Another measurement is already in progress on this session.");
                _pendingMeasurement = tcs;
            }

            try
            {
                // Space + CRLF. Space = "take reading" under ARGYLL_NOT_INTERACTIVE.
                // CRLF (not just LF) — Windows-line-ending quirk in spotread's scripted mode.
                await _writeInput(" \r\n");

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(MeasureTimeout);
                return await tcs.Task.WaitAsync(cts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // CRITICAL: the trigger we just sent is still queued inside spotread. If we
                // simply retried on this session, its late XYZ line would complete the NEXT
                // measurement's wait — every subsequent reading would be off-by-one against
                // the displayed patch, silently. Poison the session and kill the process so
                // the owner is forced to start a fresh one before the next measurement.
                _poisoned = true;
                _log($"Measurement timed out after {MeasureTimeout.TotalSeconds:F0}s - poisoning session and killing spotread.");
                _killProcess();
                throw new TimeoutException(
                    $"Measurement timed out after {MeasureTimeout.TotalSeconds:F0}s. The spotread session will be " +
                    $"restarted before the next measurement. Recent spotread output:\n{SnapshotRecentLog()}");
            }
            finally
            {
                lock (_stateLock) _pendingMeasurement = null;
            }
        }

        /// <summary>
        /// Triggers a single spectral measurement (session must have been started in
        /// spectral mode with a spectrometer) and returns the XYZ plus the raw spectrum.
        /// Call serially — only one measurement may be in flight per session. Follows the
        /// same timeout-poison protocol as <see cref="MeasureAsync"/>.
        /// </summary>
        public async Task<SpectralReading> MeasureSpectralAsync(CancellationToken cancellationToken)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SpotreadSession));
            if (_poisoned)
                throw new InvalidOperationException(
                    "spotread session was poisoned by a measurement timeout and must be restarted. " +
                    "The timed-out trigger is still queued inside spotread; reusing this session " +
                    "would attribute its late reading to the wrong patch.");
            if (_fatalError != null)
                throw new InvalidOperationException($"spotread session failed: {_fatalError}");
            if (_hasExited())
                throw new InvalidOperationException(
                    $"spotread exited unexpectedly (code {TryGetExitCode()}).\nRecent output:\n{SnapshotRecentLog()}");

            var tcs = new TaskCompletionSource<SpectralReading>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_stateLock)
            {
                if (_pendingMeasurement != null || _pendingSpectral != null)
                    throw new InvalidOperationException("Another measurement is already in progress on this session.");
                _pendingSpectral = tcs;
                _spectralXyz = null;
                _spectralValues = null;
                _spectralExpectedCount = 0;
            }

            try
            {
                await _writeInput(" \r\n");

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(MeasureTimeout);
                return await tcs.Task.WaitAsync(cts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Same stale-reading hazard as MeasureAsync: the trigger is still queued
                // inside spotread, so this session may not be reused.
                _poisoned = true;
                _log($"Spectral measurement timed out after {MeasureTimeout.TotalSeconds:F0}s - poisoning session and killing spotread.");
                _killProcess();
                throw new TimeoutException(
                    $"Spectral measurement timed out after {MeasureTimeout.TotalSeconds:F0}s. The spotread session will be " +
                    $"restarted before the next measurement. Recent spotread output:\n{SnapshotRecentLog()}");
            }
            finally
            {
                lock (_stateLock)
                {
                    _pendingSpectral = null;
                    _spectralXyz = null;
                    _spectralValues = null;
                    _spectralExpectedCount = 0;
                }
            }
        }

        private int TryGetExitCode()
        {
            try { return _process?.ExitCode ?? -1; } catch { return -1; }
        }

        /// <summary>
        /// Terminates a lingering spotread.exe spawned by THIS app (e.g. orphaned by a crash
        /// or by the app being closed mid-calibration) so it releases the colorimeter before
        /// we connect.
        ///
        /// Scoped: only spotread processes whose executable resolves to our own downloaded
        /// Argyll bin directory are touched. A system-wide <c>GetProcessesByName("spotread")</c>
        /// would also kill another user's calibration tool or a system-installed Argyll on a
        /// shared/multi-session machine. If we cannot resolve a process's path (access denied,
        /// 32/64-bit cross-resolution), we err on the side of NOT killing it.
        /// </summary>
        private static void KillStraySpotread(Action<string> log)
        {
            try
            {
                // Normalize once (lowercase, trailing separator) for prefix comparison.
                string ourBinDir;
                try
                {
                    ourBinDir = Path.GetFullPath(ArgyllDownloader.LocalArgyllBinDir)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        .ToLowerInvariant();
                }
                catch
                {
                    // If we can't even resolve our own bin dir, don't kill anything — we'd be
                    // guessing. The HID sharing-violation path still surfaces a clear message.
                    return;
                }

                foreach (var p in Process.GetProcessesByName("spotread"))
                {
                    using (p)
                    {
                        string? exePath;
                        try { exePath = TryGetProcessImagePath(p); }
                        catch { continue; } // can't resolve -> leave it alone

                        if (string.IsNullOrEmpty(exePath)) continue;

                        string dir;
                        try { dir = Path.GetDirectoryName(exePath) ?? ""; }
                        catch { continue; }

                        dir = Path.GetFullPath(dir)
                            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                            .ToLowerInvariant();

                        if (!dir.Equals(ourBinDir, StringComparison.Ordinal))
                        {
                            // Not ours — a system/other-user spotread. Leave it alone.
                            continue;
                        }

                        try
                        {
                            log($"Killing stray spotread (PID {p.Id}) from our Argyll bin dir holding the colorimeter");
                            p.Kill(entireProcessTree: true);
                            p.WaitForExit(2000);
                        }
                        catch { /* already gone / access denied — best effort */ }
                    }
                }
                // Give Windows a moment to tear down the USB handle.
                System.Threading.Thread.Sleep(300);
            }
            catch { /* enumeration can fail on locked-down machines; non-fatal */ }
        }

        /// <summary>
        /// Resolves a process's main executable path. Uses the modern MainModule where
        /// available, which can throw on cross-bitness access; callers treat that as
        /// "unknown" and skip the process rather than kill it.
        /// </summary>
        private static string? TryGetProcessImagePath(Process p)
        {
            try { return p.MainModule?.FileName; }
            catch { return null; }
        }

        private void OnLine(string? line, bool isError)
        {
            if (string.IsNullOrEmpty(line)) return;

            _log((isError ? "stderr> " : "stdout> ") + line);
            lock (_stateLock)
            {
                _recentLog.Append(isError ? "[e] " : "[o] ").AppendLine(line);
                // Keep the recent-log window bounded so a very chatty spotread doesn't
                // let it grow without bound over a long calibration.
                if (_recentLog.Length > 4000) _recentLog.Remove(0, _recentLog.Length - 2000);

                // Everything spotread prints after rejecting the -y selector is its usage
                // text, which carries the instrument's real -y table. Keep it whole.
                if (_displayTypeRejected && _usageCapture.Length < MaxUsageCaptureChars)
                    _usageCapture.AppendLine(line);
            }

            // 0. spotread rejected our -y selector. It prints its usage next and exits; the
            //    exit handler fails the session with _fatalError, and StartAsync retries with
            //    a selector taken from the table in that usage text. Usage lines are only
            //    captured, never classified as prompts or errors.
            if (_displayTypeRejected)
                return;
            var rejected = DisplayTypeRejectedPattern.Match(line);
            if (rejected.Success)
            {
                _fatalError =
                    $"spotread does not accept display type selector '{rejected.Groups[1].Value}' " +
                    $"for this instrument ({line.Trim()}).";
                _displayTypeRejected = true;
                return;
            }

            // 1. Did a measurement just complete?
            var xyzMatch = XyzPattern.Match(line);
            if (xyzMatch.Success &&
                double.TryParse(xyzMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
                double.TryParse(xyzMatch.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double y) &&
                double.TryParse(xyzMatch.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
            {
                TaskCompletionSource<CieXyz>? pending;
                TaskCompletionSource<SpectralReading>? pendingSpectral;
                lock (_stateLock)
                {
                    pending = _pendingMeasurement;
                    pendingSpectral = _pendingSpectral;
                }

                // Spectral readings need both the XYZ line and the spectrum; stash the XYZ
                // and complete once the announced number of spectral values has arrived.
                if (pendingSpectral != null && !_poisoned)
                {
                    if (!TryAcceptMeasuredXyz(new CieXyz(x, y, z), out string? xyzError))
                    {
                        pendingSpectral.TrySetException(new InvalidOperationException(xyzError));
                        return;
                    }
                    lock (_stateLock) _spectralXyz = new CieXyz(x, y, z);
                    TryCompleteSpectral();
                    return;
                }

                // Defense-in-depth against stale-reading attribution: an XYZ line with no
                // measurement pending is a late arrival from a timed-out (or otherwise
                // abandoned) trigger. Consuming it later would pair a stale reading with
                // the wrong patch, so drop it loudly instead.
                if (pending == null || _poisoned)
                {
                    _log($"Ignoring stale spotread XYZ line (no measurement pending{(_poisoned ? ", session poisoned" : "")}): {line.Trim()}");
                    return;
                }

                if (!TryAcceptMeasuredXyz(new CieXyz(x, y, z), out string? error))
                {
                    pending.TrySetException(new InvalidOperationException(error));
                    return;
                }

                pending.TrySetResult(new CieXyz(x, y, z));
                return;
            }

            // 1b. Spectral output (spectral mode). Header announces the grid; values follow
            //     (same line after the header and/or wrapped over subsequent lines).
            if (HandleSpectralLine(line))
                return;

            string lower = line.ToLowerInvariant();

            // 2. Are we ready to accept the next measurement? In spectral mode a
            //    spectrometer's calibration prompt also contains "place instrument", so a
            //    calibration-context line must NOT be treated as measurement-ready — firing a
            //    read trigger mid-calibration would abort or corrupt the calibration.
            if (!_readyTcs.Task.IsCompleted && !(_spectralMode && IsCalibrationPrompt(lower)))
            {
                foreach (var fragment in ReadyFragments)
                {
                    if (lower.Contains(fragment))
                    {
                        _readyTcs.TrySetResult(true);
                        break;
                    }
                }
            }

            // 3. Did spotread attempt to open the HID port? Needed so we can detect
            //    the V3.3.0 silent-exit-after-HID-open bug in OnExited.
            foreach (var marker in HidOpenAttemptMarkers)
            {
                if (lower.Contains(marker))
                {
                    _attemptedHidOpen = true;
                    break;
                }
            }

            // 4. Sharing violation (someone else holds the device). V2.3.1 reports this
            //    line explicitly; V3.3.0 doesn't — OnExited handles the silent case.
            foreach (var fragment in SharingViolationFragments)
            {
                if (lower.Contains(fragment))
                {
                    _sharingViolationSeen = true;
                    break;
                }
            }

            // 5a. Probe mispositioned (ambient diffuser over the sensor, wrong orientation):
            //     fail the pending read NOW with an actionable message instead of letting it
            //     ride the 30 s timeout into a poisoned session — the user can fix this in
            //     two seconds if we actually tell them.
            foreach (var fragment in ProbePositionFragments)
            {
                if (lower.Contains(fragment))
                {
                    _fatalError =
                        "The instrument is not positioned to read the screen " +
                        $"({line.Trim().Trim('(', ')')}). Rotate the ambient-light diffuser off the " +
                        "sensor and place the probe flat against the panel, then start again.";
                    var positionEx = new InvalidOperationException(_fatalError);
                    _readyTcs.TrySetException(positionEx);
                    lock (_stateLock)
                    {
                        _pendingMeasurement?.TrySetException(positionEx);
                        _pendingSpectral?.TrySetException(positionEx);
                    }
                    return;
                }
            }

            // 5. Did something go wrong at the spotread level? Specific fragments match
            //    anywhere; generic "error"-token lines must be anchored to the start of
            //    the message (see FatalLinePrefixes) so instrument-info lines that merely
            //    contain the word don't abort a healthy run.
            bool fatal = IsFatalErrorLine(lower);
            if (!fatal)
            {
                foreach (var fragment in FatalFragments)
                {
                    if (lower.Contains(fragment))
                    {
                        fatal = true;
                        break;
                    }
                }
            }

            if (fatal)
            {
                _fatalError = _sharingViolationSeen
                    ? BuildSharingViolationMessage(line)
                    : line;
                var ex = new InvalidOperationException(
                    _sharingViolationSeen
                        ? _fatalError
                        : $"spotread reported: {line.Trim()}");
                _readyTcs.TrySetException(ex);
                lock (_stateLock)
                {
                    _pendingMeasurement?.TrySetException(ex);
                    _pendingSpectral?.TrySetException(ex);
                }
            }
        }

        /// <summary>
        /// Consumes spectral header/value lines. Returns true if the line was part of a
        /// spectrum (so no further classification should run on it).
        /// </summary>
        private bool HandleSpectralLine(string line)
        {
            var header = SpectrumHeaderPattern.Match(line);
            if (header.Success)
            {
                double endNm = 0;
                int count = 0;
                bool parsed =
                    double.TryParse(header.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double startNm) &&
                    double.TryParse(header.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out endNm) &&
                    int.TryParse(header.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out count);

                lock (_stateLock)
                {
                    if (_pendingSpectral == null || _poisoned)
                    {
                        _log($"Ignoring stale spotread spectrum line (no spectral measurement pending{(_poisoned ? ", session poisoned" : "")}): {line.Trim()}");
                        return true;
                    }

                    // Sanity-cap the announced band count: a corrupt header must not make
                    // the collector wait forever or allocate unboundedly.
                    if (!parsed || count < 3 || count > 10000 || !(endNm > startNm))
                    {
                        _pendingSpectral.TrySetException(new InvalidOperationException(
                            $"spotread emitted an unparseable spectrum header: {line.Trim()}"));
                        return true;
                    }

                    _spectralStartNm = startNm;
                    _spectralEndNm = endNm;
                    _spectralExpectedCount = count;
                    _spectralValues = new System.Collections.Generic.List<double>(count);
                }

                // Some builds put the first values on the header line itself.
                string remainder = line.Substring(header.Index + header.Length).TrimStart(':', ' ', '\t');
                if (remainder.Length > 0)
                    AppendSpectralValues(remainder);
                TryCompleteSpectral();
                return true;
            }

            // Value continuation lines: only while a spectrum is being collected, and only
            // if the whole line parses as numbers (comma and/or whitespace separated).
            bool collecting;
            lock (_stateLock)
            {
                collecting = _pendingSpectral != null &&
                             _spectralValues != null &&
                             _spectralValues.Count < _spectralExpectedCount;
            }
            if (!collecting) return false;

            if (!AppendSpectralValues(line)) return false;
            TryCompleteSpectral();
            return true;
        }

        /// <summary>
        /// Parses a line of comma/whitespace-separated spectral values and appends them to
        /// the in-progress collection. Returns false (and appends nothing) if any token is
        /// not a number — chatter lines mid-spectrum are ignored rather than corrupting it.
        /// </summary>
        private bool AppendSpectralValues(string line)
        {
            string[] tokens = line.Split(SpectralValueSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) return false;

            var parsed = new System.Collections.Generic.List<double>(tokens.Length);
            foreach (string token in tokens)
            {
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                    !double.IsFinite(value))
                {
                    return false;
                }
                parsed.Add(value);
            }

            lock (_stateLock)
            {
                if (_spectralValues == null) return false;
                _spectralValues.AddRange(parsed);
                if (_spectralValues.Count > _spectralExpectedCount)
                {
                    _pendingSpectral?.TrySetException(new InvalidOperationException(
                        $"spotread emitted more spectral values ({_spectralValues.Count}) than the header announced ({_spectralExpectedCount})."));
                }
            }
            return true;
        }

        /// <summary>Completes the pending spectral reading once XYZ and all values are in.</summary>
        private void TryCompleteSpectral()
        {
            TaskCompletionSource<SpectralReading>? pending;
            SpectralReading? reading = null;
            lock (_stateLock)
            {
                pending = _pendingSpectral;
                if (pending == null) return;
                if (_spectralXyz == null || _spectralValues == null ||
                    _spectralValues.Count != _spectralExpectedCount)
                {
                    return; // still waiting for the other half
                }

                reading = new SpectralReading(
                    _spectralXyz.Value,
                    new SpectralSample(_spectralStartNm, _spectralEndNm, _spectralValues.ToArray()));
            }
            pending.TrySetResult(reading!);
        }

        private static string BuildSharingViolationMessage(string rawLine)
        {
            var sb = new StringBuilder();
            sb.AppendLine("The colorimeter was found, but its HID handle couldn't be opened for");
            sb.AppendLine("measurement — Windows sharing violation (err 32). spotread can enumerate");
            sb.AppendLine("the device but something is holding it, or it's bound to a driver that");
            sb.AppendLine("doesn't allow the exclusive access spotread needs.\n");

            var suspects = FindSuspectProcessesOnCurrentMachine();
            if (suspects.Count > 0)
            {
                sb.AppendLine("Currently-running programs that may be holding the device:");
                foreach (var p in suspects)
                    sb.AppendLine($"  • {p}");
                sb.AppendLine("Close these first, then retry.\n");
            }
            else
            {
                sb.AppendLine("No obvious color-software holder is running, which usually means the");
                sb.AppendLine("device is bound to the wrong driver for spotread (see step 1), or a");
                sb.AppendLine("background process is holding the HID handle (see steps 2–4).\n");
            }

            sb.AppendLine("Fixes, most effective first:\n");

            sb.AppendLine("  1. BIND THE PROBE TO THE ARGYLLCMS USB DRIVER. This is what DisplayCAL");
            sb.AppendLine("     does, and it bypasses the HID sharing conflict entirely by giving");
            sb.AppendLine("     spotread exclusive libusb access. Run ArgyllCMS_install_USB.exe");
            sb.AppendLine("     (in the Argyll 'usb' folder), pick your colorimeter, and install the");
            sb.AppendLine("     driver. If calibration then works in DisplayCAL but not here, this is");
            sb.AppendLine("     almost certainly the cause — the probe is on the native Windows HID");
            sb.AppendLine("     driver, which is refusing the exclusive open.\n");

            sb.AppendLine("  2. UNPLUG the colorimeter USB cable for 10+ seconds, then plug it into a");
            sb.AppendLine("     different port. The long pause lets Windows fully tear down the device");
            sb.AppendLine("     stack and release a stuck handle.\n");

            sb.AppendLine("  3. Disable DisplayCAL's auto-relaunch tasks (if DisplayCAL is installed):");
            sb.AppendLine("     • Win+R -> taskschd.msc -> Task Scheduler Library");
            sb.AppendLine("     • Disable 'DisplayCAL Profile Loader Launcher' and its Daily Restart.");
            sb.AppendLine("     These respawn the profile loader, which can re-grab the device.\n");

            sb.AppendLine("  4. Only for i1 Display PLUS (not Pro): that model prefers the native HID");
            sb.AppendLine("     driver, so if the ArgyllCMS USB driver was bound to it, run");
            sb.AppendLine("     ArgyllCMS_uninstall_USB.exe instead. Reboot if a handle stays stuck.\n");

            sb.AppendLine("Underlying spotread line: " + rawLine.Trim());
            return sb.ToString();
        }

        /// <summary>
        /// Lists the processes on this machine whose names commonly show up as HID-device
        /// holders on colorimeter systems. Best-effort — no admin required, so we can't
        /// query actual handle tables, just report who's plausibly involved.
        /// </summary>
        private static System.Collections.Generic.List<string> FindSuspectProcessesOnCurrentMachine()
        {
            // Fragment-based match, case insensitive. Kept narrow to avoid false positives.
            string[] suspectFragments =
            {
                "displaycal", "i1profiler", "i1 profiler", "xrite", "x-rite",
                "colormunki", "basiccolor", "calman"
            };

            var found = new System.Collections.Generic.List<string>();
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    string name;
                    try { name = p.ProcessName; }
                    catch { continue; }

                    string lower = name.ToLowerInvariant();
                    foreach (var frag in suspectFragments)
                    {
                        if (lower.Contains(frag))
                        {
                            found.Add($"{name}.exe (PID {p.Id})");
                            break;
                        }
                    }
                }
            }
            catch { /* Process enumeration can fail on locked-down machines; don't crash the error report */ }
            return found;
        }

        private void OnExited(object? sender, EventArgs e)
        {
            // Unblock anyone waiting — they need to know the process is gone.
            int code = TryGetExitCode();

            // V3.3.0 silent-exit-after-HID-open bug: spotread attempted HID open, never
            // emitted a success OR failure message, and exited with 0. We can't tell from
            // the output alone — we only know something held the device. Surface the
            // likely cause instead of the cryptic "exited before producing a measurement".
            string msg;
            if (_fatalError != null)
            {
                msg = _fatalError;
            }
            else if (_sharingViolationSeen)
            {
                msg = BuildSharingViolationMessage("(spotread exited silently after sharing violation)");
            }
            else if (_attemptedHidOpen && code == 0 && !_readyTcs.Task.IsCompleted)
            {
                // V3.3.0 silent-fail after HID-open. Empirically this is always either a
                // sharing violation or a stale Windows HID handle. Same advice applies.
                msg = BuildSharingViolationMessage(
                    "(spotread V3.3.0 exited silently after HID open — error code suppressed by Argyll)");
            }
            else
            {
                msg = $"spotread exited (code {code}) before producing a measurement.\n" +
                      $"Last output:\n{SnapshotRecentLog()}";
            }

            var ex = new InvalidOperationException(msg);
            _readyTcs.TrySetException(ex);
            lock (_stateLock)
            {
                _pendingMeasurement?.TrySetException(ex);
                _pendingSpectral?.TrySetException(ex);
            }
        }

        private string SnapshotRecentLog()
        {
            lock (_stateLock) return _recentLog.ToString();
        }

        internal static bool TryAcceptMeasuredXyz(CieXyz xyz, out string? error)
        {
            if (!double.IsFinite(xyz.X) || !double.IsFinite(xyz.Y) || !double.IsFinite(xyz.Z))
            {
                error = $"spotread produced non-finite XYZ values ({xyz.X}, {xyz.Y}, {xyz.Z}).";
                return false;
            }

            const double tolerance = -1e-6;
            if (xyz.X < tolerance || xyz.Y < tolerance || xyz.Z < tolerance)
            {
                error = $"spotread produced non-physical negative XYZ values ({xyz.X}, {xyz.Y}, {xyz.Z}).";
                return false;
            }

            error = null;
            return true;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            if (_process == null) return; // test instance — nothing to tear down

            try
            {
                if (!_process.HasExited)
                {
                    // Polite exit: 'q' is spotread's quit command under ARGYLL_NOT_INTERACTIVE.
                    try
                    {
                        await _process.StandardInput.WriteAsync("q\r\n");
                        await _process.StandardInput.FlushAsync();
                        _process.StandardInput.Close();
                    }
                    catch { /* pipe may already be broken */ }

                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        await _process.WaitForExitAsync(cts.Token);
                    }
                    catch
                    {
                        // Didn't quit cleanly; force it.
                        try
                        {
                            _process.Kill(entireProcessTree: true);
                        }
                        catch (Exception ex)
                        {
                            Log.DebugRateLimited(
                                "spotread-process-termination",
                                $"Could not force the instrument process to exit: {ex.Message}",
                                TimeSpan.FromMinutes(10));
                        }
                    }
                }
            }
            finally
            {
                _process.Dispose();
            }
        }
    }
}
