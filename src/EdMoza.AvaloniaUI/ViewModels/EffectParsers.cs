namespace EdMoza.AvaloniaUI.ViewModels
{
    /// <summary>
    /// Single source of truth for mapping between the SDD-8 effect enums and the
    /// string tokens the UI combos / JSON use. Both the per-row table editor
    /// (EffectItemViewModel) and the Add/Edit effect dialog (EffectDraft) map
    /// through here so a type/axis always round-trips identically.
    /// </summary>
    public static class EffectParsers
    {
        /// <summary>String token → EffectType. Unknown tokens fall back to constant
        /// rather than throwing, matching the historic defensive behavior.</summary>
        public static EffectType TypeFromName(string name)
        {
            if (name == "constant") return EffectType.constant;
            if (name == "ramp") return EffectType.ramp;
            if (name == "square") return EffectType.square;
            if (name == "sine") return EffectType.sine;
            if (name == "triangle") return EffectType.triangle;
            if (name == "sawtoothUp") return EffectType.sawtoothUp;
            if (name == "sawtoothDown") return EffectType.sawtoothDown;
            if (name == "spring") return EffectType.spring;
            if (name == "damper") return EffectType.damper;
            if (name == "inertia") return EffectType.inertia;
            if (name == "friction") return EffectType.friction;
            return EffectType.constant;
        }

        /// <summary>EffectType → canonical token (the C# enum name, e.g. sawtoothUp).</summary>
        public static string NameOfType(EffectType type) => type.ToString();

        /// <summary>String token → EffectAxis.</summary>
        public static EffectAxis AxisFromName(string name)
        {
            if (name == "x") return EffectAxis.x;
            if (name == "y") return EffectAxis.y;
            if (name == "both") return EffectAxis.both;
            return EffectAxis.x;
        }

        /// <summary>EffectAxis → canonical token.</summary>
        public static string NameOfAxis(EffectAxis axis) => axis.ToString();
    }
}