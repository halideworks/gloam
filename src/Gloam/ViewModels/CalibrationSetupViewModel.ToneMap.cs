using System.Collections.Generic;
using System.Linq;
using Gloam.Core;
using Gloam.Core.Calibration;

namespace Gloam.ViewModels
{
    /// <summary>One entry in a setup drop-down; the combo box shows <see cref="Label"/>.</summary>
    public sealed record SetupChoice<T>(string Label, T Value)
    {
        public override string ToString() => Label;
    }

    public partial class CalibrationSetupViewModel
    {
        public IReadOnlyList<SetupChoice<double>> HdrScales { get; } = new[]
        {
            new SetupChoice<double>("100% (PQ standard)", 1.0),
            new SetupChoice<double>("75%", 0.75),
            new SetupChoice<double>("50%", 0.5),
        };

        public IReadOnlyList<SetupChoice<double?>> HdrRollOffs { get; } = new[]
        {
            new SetupChoice<double?>("Off (clip at the panel's peak)", null),
            new SetupChoice<double?>("For 1000-nit content", 1000.0),
            new SetupChoice<double?>("For 4000-nit content", 4000.0),
        };

        private SetupChoice<double>? _selectedHdrScale;
        public SetupChoice<double> SelectedHdrScale
        {
            get => _selectedHdrScale ?? HdrScales[0];
            set { if (value != null) SetProperty(ref _selectedHdrScale, value); }
        }

        private SetupChoice<double?>? _selectedHdrRollOff;
        public SetupChoice<double?> SelectedHdrRollOff
        {
            get => _selectedHdrRollOff ?? HdrRollOffs[0];
            set { if (value != null) SetProperty(ref _selectedHdrRollOff, value); }
        }

        /// <summary>Null at 100% with no roll-off, which keeps exact PQ tracking.</summary>
        private HdrToneMap? SelectedToneMap => ToneMapFrom(SelectedHdrScale.Value, SelectedHdrRollOff.Value);

        internal static HdrToneMap? ToneMapFrom(double? scale, double? sourcePeakNits) =>
            (scale ?? 1.0) == 1.0 && sourcePeakNits == null ? null : new HdrToneMap(scale ?? 1.0, sourcePeakNits);

        private CalibrationTarget WithSelectedToneMap(CalibrationTarget target) =>
            target.IsHdr ? target.WithToneMap(SelectedToneMap) : target;

        private void LoadToneMapPrefs(MonitorProfileData? prefs)
        {
            SelectedHdrScale = HdrScales.FirstOrDefault(c => c.Value == prefs?.CalibHdrScale) ?? HdrScales[0];
            SelectedHdrRollOff = HdrRollOffs.FirstOrDefault(c => c.Value == prefs?.CalibHdrSourcePeak) ?? HdrRollOffs[0];
        }
    }
}
