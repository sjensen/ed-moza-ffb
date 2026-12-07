// Data model for a community pointer chain imported as data (XML/JSON), so an
// ED game update is a data-only fix (re-import new offsets) — no code change or
// rebuild. Chains are version-tagged against the game build they were measured on.

using System.Collections.Generic;

namespace EdMoza.Memory.Offsets;

/// <summary>One resolved motion field: a process base plus an ordered chain of
/// offsets. Semantics (community-unified): deref a 64-bit pointer at every
/// offset except the last, add the last offset, read a little-endian float32.</summary>
public sealed class OffsetField
{
    /// <summary>Canonical field name ("Speed", "Surge", ...). May carry an SRV_ prefix.</summary>
    public string Name { get; }

    /// <summary>Process/module base the chain anchors to (game process base when live).</summary>
    public long Base { get; }

    /// <summary>Ordered chain including the first deref offset from the base.</summary>
    public long[] Offsets { get; }

    public OffsetField(string name, long[] offsets, long baseAddress = 0)
    {
        Name = name;
        Offsets = offsets ?? System.Array.Empty<long>();
        Base = baseAddress;
    }

    /// <summary>Number of derefs to perform (all but the last offset).</summary>
    public int DrefCount => Offsets.Length > 0 ? Offsets.Length - 1 : 0;

    public override string ToString() => Name + (Offsets.Length > 0 ? "[" + Offsets.Length + "]" : "[]");
}

/// <summary>A named set of fields imported from one offset table, version-tagged.
/// <see cref="Source"/> records the community format it came from so the fix-import
/// path is traceable; <see cref="GameVersion"/> is the ED build the offsets measured.</summary>
public sealed class OffsetTable
{
    public string Source { get; }
    public string GameVersion { get; }
    public string Section { get; }
    public IReadOnlyList<OffsetField> Fields { get; }

    public OffsetTable(string source, string gameVersion, string section, System.Collections.Generic.List<OffsetField> fields)
    {
        Source = source;
        GameVersion = gameVersion;
        Section = section;
        Fields = fields;
    }

    /// <summary>Return a copy of this table whose fields anchor to <paramref
    /// name="baseAddress"/>. Live process reads must anchor each chain at the resolved
    /// module base (e.g. EliteDangerous64.exe base), because the bundled XML stores the
    /// FIRST offset relative to that base (Base is otherwise 0 in the XML — a genuinely
    /// dead absolute address). Immutable inputs are cloned so the catalog's tables stay
    /// untouched and callers share nothing mutable.</summary>
    public OffsetTable WithBase(long baseAddress)
    {
        var clone = new System.Collections.Generic.List<OffsetField>(Fields.Count);
        foreach (var f in Fields)
            clone.Add(f.Name is null
                ? f
                : new OffsetField(f.Name, f.Offsets, baseAddress));
        return new OffsetTable(Source, GameVersion, Section, clone);
    }

    public OffsetField? Find(string canonicalName)
    {
        foreach (var f in Fields) if (string.Equals(f.Name, canonicalName, System.StringComparison.OrdinalIgnoreCase)) return f;
        return null;
    }

    /// <summary>Derive this table's mode-aware motion-channel deltas for the signature
    /// scanner / candidate tracker (t_4538c22b, single-sourced from Program.cs). Each
    /// delta = (channel final offset - Speed final offset): every channel shares the
    /// chain prefix and differs only in the final float slot inside the struct, so the
    /// scanner must use the game mode's actual layout (Odyssey Speed 0x650 -> Surge
    /// +0x2A0 etc., vs Horizons Speed 0x150 -> {0x270,0x268,0x26C,0x288,0x290,0x28C}).</summary>
    /// <returns>The six deltas in Surge, Sway, Heave, Pitch, Roll, Yaw order, or null
    /// when Speed or any delta channel is absent (cannot derive an honest layout).</returns>
    public long[]? ChannelDeltasForMotion()
    {
        var speed = Find("Speed");
        if (speed is null || speed.Offsets.Length == 0) return null;
        long speedFinal = speed.Offsets[speed.Offsets.Length - 1];
        var names = new[] { "Surge", "Sway", "Heave", "Pitch", "Roll", "Yaw" };
        var deltas = new long[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var f = Find(names[i]);
            if (f is null || f.Offsets.Length == 0) return null;
            deltas[i] = f.Offsets[f.Offsets.Length - 1] - speedFinal;
        }
        return deltas;
    }
}