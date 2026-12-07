// V5 editor for the Named Voices section (epic t_20e2567c). These view models
// wrap ONE voice from Config.Voices so the operator can view its tracks as a
// readable timeline and edit it — add/remove tracks, add/remove steps, and edit
// every primitive field (type/mag/dur_ms/period_ms/axis/dir_x/dir_y/phase).
//
// Edits WRITE THROUGH to Config.Voices[id] immediately (the shared live state)
// — saving is persistence only, exactly like every other edit on the Configure
// tab. Because the engine already receives Config.Voices via ConfigMapper.ToRuntime
// (V3 closed the production-seeding gap), a Config swap pushes the edited voice
// to the running engine with NO rebuild: the config is the only source of truth
// for a composed voice. This is the epic's hard-constraint §0.3 ("Config with no
// rebuild").

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using EdMoza.Harness.Models;

namespace EdMoza.AvaloniaUI.ViewModels
{
    /// <summary>
    /// Editable view-model for ONE named voice. Owns the tracks/steps collection
    /// bound by the editor panel; every mutation rebuilds the immutable
    /// <see cref="Voice"/> from the current editor state and writes it back to
    /// <c>owner.Config.Voices[Id]</c>, so the live config always reflects what the
    /// operator sees (config no-rebuild).
    /// </summary>
    public class VoiceEditorViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        private readonly ConfigureViewModel _owner;
        private readonly string _id;
        private string _name;

        public VoiceEditorViewModel(ConfigureViewModel owner, string id, Voice voice)
        {
            _owner = owner;
            _id = id;
            _name = voice?.Name ?? id;
            RebuildFrom(voice);
        }

        /// <summary>Canonical voice id (the Config.Voices key — not editable).</summary>
        public string Id => _id;

        /// <summary>Display name; edits write through to Config.Voices[id].Name.</summary>
        public string Name
        {
            get => _name;
            set
            {
                if (string.Equals(_name, value, StringComparison.Ordinal)) return;
                _name = string.IsNullOrWhiteSpace(value) ? _id : value.Trim();
                Persist();
            }
        }

        /// <summary>Name for read-only display; falls back to the id.</summary>
        public string ReadableNameOrId => string.IsNullOrWhiteSpace(_name) ? _id : _name;

        /// <summary>The voice's tracks, each an editable sequence of steps.</summary>
        public ObservableCollection<VoiceTrackEditorViewModel> Tracks { get; } = new();

        /// <summary>The readable timeline (V5 requirement): e.g. "square 0.25/60ms →
        /// pause 500ms → triangle 0.08/2400ms". Refreshed after every edit.</summary>
        public string ReadableTimeline
            => EdMoza.Sdk.Write.NamedVoiceCommands.RenderTimeline(BuildVoice());

        // ---- track / step mutation ------------------------------------------

        /// <summary>Append a new blank parallel track (one default step).</summary>
        public void AddTrack()
        {
            var track = new VoiceTrackEditorViewModel(this, Tracks.Count,
                new[] { new VoiceStepEditorViewModel(this, Tracks.Count,
                    new VoiceStep("sine", 0.5, 300)) });
            Tracks.Add(track);
            Persist();
        }

        /// <summary>Remove a track (may leave a voice with zero tracks).</summary>
        public void RemoveTrack(VoiceTrackEditorViewModel track)
        {
            if (!Tracks.Contains(track)) return;
            Tracks.Remove(track);
            RenumberTracks();
            Persist();
        }

        /// <summary>Re-number track labels after a removal.</summary>
        private void RenumberTracks()
        {
            for (int i = 0; i < Tracks.Count; i++)
                Tracks[i].Index = i;
        }

        /// <summary>
        /// Rebuild the editor state from the currently-persisted voice (called when
        /// the Config is swapped — Save reload, profile load — so the editor shows
        /// what the config now holds and does not hold a stale snapshot).
        /// </summary>
        public void RebuildFrom(Voice? voice)
        {
            Tracks.Clear();
            voice ??= Current();
            _name = voice?.Name ?? _id;
            if (voice?.Tracks is not null)
            {
                for (int t = 0; t < voice.Tracks.Count; t++)
                {
                    var track = voice.Tracks[t];
                    var steps = (track.Seq is null
                        ? Enumerable.Empty<VoiceStep>()
                        : track.Seq)
                        .Select(s => new VoiceStepEditorViewModel(this, t, s))
                        .ToArray();
                    Tracks.Add(new VoiceTrackEditorViewModel(this, t, steps));
                }
            }
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(ReadableNameOrId));
            OnPropertyChanged(nameof(ReadableTimeline));
        }

        /// <summary>The voice currently persisted for this id (owner's live config).</summary>
        private Voice Current()
            => _owner.Config.Voices.TryGetValue(_id, out var v) ? v
                : new Voice(_id, "auto", Array.Empty<VoiceTrack>());

        /// <summary>
        /// Commit an edit made anywhere in the editor tree (a step field change or a
        /// track/step add/remove) by rebuilding the Voice from current state and
        /// writing it back to Config.Voices[id]. <paramref name="trackIndex"/> is
        /// ignored by the editor (persistence is whole-voice), kept for clarity of
        /// the call sites.
        /// </summary>
        public void CommitStepChanged(int trackIndex = 0) => Persist();

        /// <summary>
        /// Rebuild the immutable Voice from the current editor state and write it
        /// back to Config.Voices[id]; then refresh the editor's own derived fields
        /// and the corresponding list row (composition/timing/name stay in sync).
        /// </summary>
        public void Persist()
        {
            _owner.Config.Voices[_id] = BuildVoice();
            _owner.RefreshVoiceRow(_id);
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(ReadableNameOrId));
            OnPropertyChanged(nameof(ReadableTimeline));
        }

        /// <summary>Assemble the immutable Voice record from the current editor tree.</summary>
        private Voice BuildVoice()
        {
            var tracks = Tracks.Select(t => new VoiceTrack(
                t.Steps.Select(s => new VoiceStep(
                    s.TypeName ?? "sine",
                    s.Mag,
                    s.DurMs,
                    s.PeriodMs,
                    string.IsNullOrWhiteSpace(s.AxisName) ? "y" : s.AxisName.Trim().ToLowerInvariant(),
                    s.DirX,
                    s.DirY,
                    s.Phase)).ToList() as IReadOnlyList<VoiceStep>))
                .ToList() as IReadOnlyList<VoiceTrack>;
            return new Voice(_name, "auto", tracks);
        }
    }

    /// <summary>One editable parallel track: a sequence of editable steps.</summary>
    public class VoiceTrackEditorViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        private readonly VoiceEditorViewModel _editor;
        private int _index;

        public VoiceTrackEditorViewModel(VoiceEditorViewModel editor, int index, IEnumerable<VoiceStepEditorViewModel> steps)
        {
            _editor = editor;
            _index = index;
            foreach (var s in steps)
            {
                s.AttachTrack(this);
                Steps.Add(s);
            }
        }

        /// <summary>Zero-based track position; drives the "Track N" label.</summary>
        public int Index { get => _index; set { _index = value; OnPropertyChanged(); OnPropertyChanged(nameof(Label)); } }

        /// <summary>Human track label ("Track 1", "Track 2", …).</summary>
        public string Label => $"Track {_index + 1}";

        /// <summary>Editable steps of this track (played in sequence).</summary>
        public ObservableCollection<VoiceStepEditorViewModel> Steps { get; } = new();

        /// <summary>Append a new default step at the end of this track.</summary>
        public void AddStep()
        {
            var step = new VoiceStepEditorViewModel(_editor, _index, new VoiceStep("sine", 0.5, 300));
            step.AttachTrack(this);
            Steps.Add(step);
            _editor.CommitStepChanged(_index);
        }

        /// <summary>Remove a step from this track.</summary>
        public void RemoveStep(VoiceStepEditorViewModel step)
        {
            if (Steps.Remove(step))
                _editor.CommitStepChanged(_index);
        }
    }

    /// <summary>One editable timed primitive step in a track.</summary>
    public class VoiceStepEditorViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        private readonly VoiceEditorViewModel _editor;
        private readonly int _trackIndex;
        private VoiceTrackEditorViewModel? _track;
        private string _type;
        private double _mag;
        private int _durMs;
        private int _periodMs;
        private string _axis;
        private int _dirX;
        private int _dirY;
        private int _phase;

        public VoiceStepEditorViewModel(VoiceEditorViewModel editor, int trackIndex, VoiceStep step)
        {
            _editor = editor;
            _trackIndex = trackIndex;
            _track = null;
            _type = step?.Type ?? "sine";
            _mag = step?.Mag ?? 0.5;
            _durMs = step?.DurMs ?? 300;
            _periodMs = step?.PeriodMs ?? EdMoza.Harness.Models.WaveformPeriod.DefaultPeriodMs;
            _axis = string.IsNullOrWhiteSpace(step?.Axis) ? "y" : step.Axis.Trim().ToLowerInvariant();
            _dirX = step?.DirX ?? 0;
            _dirY = step?.DirY ?? 0;
            _phase = step?.Phase ?? 0;
        }

        // Every primitive is a TwoWay-bound editable field; a change persists
        // immediately (through the owner chain to Config.Voices[id]).

        public string TypeName
        {
            get => _type;
            set { _type = string.IsNullOrWhiteSpace(value) ? "sine" : value.Trim(); OnPropertyChanged(); Commit(); }
        }

        public double Mag { get => _mag; set { _mag = value; OnPropertyChanged(); Commit(); } }
        public int DurMs { get => _durMs; set { _durMs = value; OnPropertyChanged(); Commit(); } }
        public int PeriodMs { get => _periodMs; set { _periodMs = value; OnPropertyChanged(); Commit(); } }

        public string AxisName
        {
            get => _axis;
            set { _axis = string.IsNullOrWhiteSpace(value) ? "y" : value.Trim().ToLowerInvariant(); OnPropertyChanged(); Commit(); }
        }

        public int DirX { get => _dirX; set { _dirX = value; OnPropertyChanged(); Commit(); } }
        public int DirY { get => _dirY; set { _dirY = value; OnPropertyChanged(); Commit(); } }
        public int Phase { get => _phase; set { _phase = value; OnPropertyChanged(); Commit(); } }

        private void Commit() => _editor.CommitStepChanged(_trackIndex);

        /// <summary>The track this step belongs to (set by the track's ctor and
        /// AddStep); lets a Remove-Step control in code-behind find its track.</summary>
        public VoiceTrackEditorViewModel? Track => _track;

        /// <summary>Set by the owning track (ctor / AddStep) so a Remove-Step
        /// control in code-behind can find its track's RemoveStep(step).</summary>
        internal void AttachTrack(VoiceTrackEditorViewModel track)
        {
            _track = track;
        }
    }
}