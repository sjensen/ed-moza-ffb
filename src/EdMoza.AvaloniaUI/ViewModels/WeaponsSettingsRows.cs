using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace EdMoza.AvaloniaUI.ViewModels
{
    /// <summary>
    /// One row of the HARD POINTS section: a fitted hardpoint exactly as the runtime's live
    /// <see cref="EdMoza.Weapons.JournalFit"/> reported it (slot, module item, cue family, mount
    /// size). Nothing here is inferred by the panel.
    /// </summary>
    public sealed record HardpointRow(string Slot, string Item, string Family, string Size);

    /// <summary>
    /// One row of the PER-WEAPON SETTINGS table: a <c>family x size</c> entry of the live
    /// voice profile table. <see cref="Voice"/> is the cue-map voice id that family+size plays
    /// (read-only: the cue map owns it), and <see cref="Level"/> is the profile's gain, editable
    /// in 0.05 steps. Setting Level routes through the owning view model, which applies the new
    /// table hot and persists it; the row never writes anything itself.
    ///
    /// The table is keyed family x size, so two hardpoints of the same family+size share one
    /// Level. That is deliberate (the voice is a physical property of the mount) and the panel
    /// says so in its help line.
    /// </summary>
    public sealed class VoiceSettingRow : INotifyPropertyChanged
    {
        private readonly Action<string, string, double> _apply;
        private double _level;

        public VoiceSettingRow(
            string family, string size, string? voice, double level,
            Action<string, string, double> apply)
        {
            Family = family;
            Size = size;
            Voice = string.IsNullOrWhiteSpace(voice) ? "(no cue)" : voice!;
            _level = level;
            _apply = apply;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        /// <summary>The family as the table and cue map name it (e.g. "cannon_feed").</summary>
        public string Family { get; }

        /// <summary>The table key's size ("*" is the family wildcard row).</summary>
        public string Size { get; }

        /// <summary>Operator-facing size label; the wildcard row reads "any size".</summary>
        public string SizeDisplay => Size == EdMoza.Weapons.VoiceProfile.AnySize ? "any size" : Size;

        /// <summary>The cue-map voice id this family+size plays. Read-only by design.</summary>
        public string Voice { get; }

        /// <summary>
        /// The profile gain (literal force 0..1). Writing it raises the owner's apply path, which
        /// updates the in-memory table, applies it hot and saves it to the table file.
        /// </summary>
        public double Level
        {
            get => _level;
            set
            {
                var clamped = Math.Clamp(value, 0.0, 1.0);
                if (Math.Abs(_level - clamped) < 1e-9) return;
                _level = clamped;
                OnPropertyChanged();
                _apply(Family, Size, clamped);
            }
        }
    }
}
