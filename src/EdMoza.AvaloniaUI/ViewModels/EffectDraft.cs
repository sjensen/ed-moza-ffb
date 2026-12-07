using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace EdMoza.AvaloniaUI.ViewModels
{
    /// <summary>
    /// Backing model for the Add/Edit-Effect dialog. Editable primitives (name,
    /// type, magnitude, duration, axis, direction, envelope) that the dialog
    /// collects from the operator and turns into a sealed SDD-8 <see cref="Effect"/>
    /// on OK. The NAME is mandatory and is what lets the operator match an effect
    /// to an observed diagnostics signal (e.g. "SrvTurret:On"); nothing is pushed
    /// into the config until <see cref="Validate"/> passes.
    /// </summary>
    public class EffectDraft : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private string _name = "";
        public string Name
        {
            get => _name;
            set { _name = value; OnPropertyChanged(); }
        }

        private bool _enabled = true;
        public bool Enabled
        {
            get => _enabled;
            set { _enabled = value; OnPropertyChanged(); }
        }

        private string _typeName = "sine";
        public string TypeName
        {
            get => _typeName;
            set { _typeName = value; OnPropertyChanged(); }
        }

        private double _mag = 0.5;
        public double Mag
        {
            get => _mag;
            set { _mag = value; OnPropertyChanged(); }
        }

        private int _durationMs = 300;
        public int DurationMs
        {
            get => _durationMs;
            set { _durationMs = value; OnPropertyChanged(); }
        }

        private string _axisName = "both";
        public string AxisName
        {
            get => _axisName;
            set { _axisName = value; OnPropertyChanged(); }
        }

        private int _directionX = 0;
        public int DirectionX
        {
            get => _directionX;
            set { _directionX = value; OnPropertyChanged(); }
        }

        private int _directionY = 0;
        public int DirectionY
        {
            get => _directionY;
            set { _directionY = value; OnPropertyChanged(); }
        }

        private double _attackLevel = 0.0;
        public double AttackLevel
        {
            get => _attackLevel;
            set { _attackLevel = value; OnPropertyChanged(); }
        }

        private double _fadeLevel = 0.0;
        public double FadeLevel
        {
            get => _fadeLevel;
            set { _fadeLevel = value; OnPropertyChanged(); }
        }

        private int _attackMs = 0;
        public int AttackMs
        {
            get => _attackMs;
            set { _attackMs = value; OnPropertyChanged(); }
        }

        private int _fadeMs = 0;
        public int FadeMs
        {
            get => _fadeMs;
            set { _fadeMs = value; OnPropertyChanged(); }
        }

        /// <summary>Validation message (empty when valid), shown in the dialog.</summary>
        private string _dialogError = "";
        public string DialogError
        {
            get => _dialogError;
            set { _dialogError = value; OnPropertyChanged(); }
        }

        /// <summary>
        /// Validates the collected fields using the same SDD T3 rules the config
        /// save path enforces plus every numeric range the dialog edits (mag [0,1],
        /// duration &amp; envelope ms [0,65535], direction [-100,100]) and, when
        /// <paramref name="existingIds"/> is supplied, that the Action/id is UNIQUE
        /// (two rows must never map to the same journal event). Returns false and
        /// fills <paramref name="error"/> with a concrete reason. The no-extra-args
        /// form (no existing set) checks mandatory + ranges only, so callers that
        /// pre-date uniqueness keep working.
        /// </summary>
        public bool Validate(
            out string error,
            IReadOnlyCollection<string>? existingIds = null,
            string? selfId = null,
            StringComparison comparison = StringComparison.OrdinalIgnoreCase)
        {
            if (string.IsNullOrWhiteSpace(Name))
            {
                error = "Name the effect — use the journal/action event name so it can be mapped (e.g. SrvTurret:On).";
                return false;
            }

            var trimmedName = Name.Trim();
            // Action uniqueness: a name already used by another configured row would make
            // two effects map to the same journal event, so it is blocked in-dialog (and on
            // inline rename) to keep the config's id→effect map one-to-one. The editing
            // row's OWN id is exempt via selfId.
            if (existingIds is not null)
            {
                foreach (var existing in existingIds)
                {
                    if (existing is not null
                        && !string.Equals(existing, selfId, comparison)
                        && string.Equals(existing.Trim(), trimmedName, comparison))
                    {
                        error = $"'{trimmedName}' is already configured — the Action/event name must be unique.";
                        return false;
                    }
                }
            }

            if (Mag < 0.0 || Mag > 1.0)
            {
                error = $"Magnitude must be between 0.0 and 1.0 (got {Mag:G3}).";
                return false;
            }
            if (DurationMs < 0 || DurationMs > 65535)
            {
                error = $"Duration must be between 0 and 65535 ms (got {DurationMs}).";
                return false;
            }
            if (AttackLevel < 0.0 || AttackLevel > 1.0)
            {
                error = $"Attack level must be between 0.0 and 1.0 (got {AttackLevel:G3}).";
                return false;
            }
            if (FadeLevel < 0.0 || FadeLevel > 1.0)
            {
                error = $"Fade level must be between 0.0 and 1.0 (got {FadeLevel:G3}).";
                return false;
            }
            if (DirectionX < -100 || DirectionX > 100)
            {
                error = $"Direction X must be between -100 and 100 (got {DirectionX}).";
                return false;
            }
            if (DirectionY < -100 || DirectionY > 100)
            {
                error = $"Direction Y must be between -100 and 100 (got {DirectionY}).";
                return false;
            }
            if (AttackMs < 0 || AttackMs > 65535)
            {
                error = $"Attack (ms) must be between 0 and 65535 (got {AttackMs}).";
                return false;
            }
            if (FadeMs < 0 || FadeMs > 65535)
            {
                error = $"Fade (ms) must be between 0 and 65535 (got {FadeMs}).";
                return false;
            }
            if (!EffectParsers.NameOfType(EffectParsers.TypeFromName(TypeName)).Equals(TypeName, comparison))
            {
                error = $"Unrecognized effect type '{TypeName}'.";
                return false;
            }
            if (!EffectParsers.NameOfAxis(EffectParsers.AxisFromName(AxisName)).Equals(AxisName, comparison))
            {
                error = $"Unrecognized axis '{AxisName}'.";
                return false;
            }
            error = "";
            return true;
        }

        /// <summary>Builds the frozen SDD-8 Effect the dialog emits on OK.</summary>
        public Effect ToEffect() => new Effect(
            Name.Trim(),
            Enabled,
            EffectParsers.TypeFromName(TypeName),
            Mag,
            DurationMs,
            EffectParsers.AxisFromName(AxisName),
            new[] { DirectionX, DirectionY },
            new EffectEnvelope(AttackLevel, FadeLevel, AttackMs, FadeMs));

        /// <summary>Pre-fills a draft from an existing effect (for the Edit path).</summary>
        public static EffectDraft FromEffect(Effect e) => new EffectDraft
        {
            Name = e.Id,
            Enabled = e.Enabled,
            TypeName = EffectParsers.NameOfType(e.Type),
            Mag = e.Mag,
            DurationMs = e.DurationMs,
            AxisName = EffectParsers.NameOfAxis(e.Axis),
            DirectionX = e.Direction.Length > 0 ? e.Direction[0] : 0,
            DirectionY = e.Direction.Length > 1 ? e.Direction[1] : 0,
            AttackLevel = e.Envelope.attackLevel,
            FadeLevel = e.Envelope.fadeLevel,
            AttackMs = e.Envelope.attackMs,
            FadeMs = e.Envelope.fadeMs,
        };
    }
}