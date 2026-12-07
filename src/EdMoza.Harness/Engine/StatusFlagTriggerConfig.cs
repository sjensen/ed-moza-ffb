// t_b3e5a391: the STATUS FLAG TRIGGER surface — the runtime twin of the
// Configure UI's "Status Flag triggers" section. Each configured flag names an
// edge direction (Set / Cleared / Both) and the EffectSpec voice to emit on that
// edge. The EffectEngine consumes these inside HandleFlagTransition: an edge on a
// configured flag emits the bound voice (honoring the MOZA-overlap suppression
// gate like every other our-voice).

using EdMoza.Harness.Models;

namespace EdMoza.Harness.Engine;

/// <summary>Which Status.json flag transition edge a configured trigger fires on.
/// <see cref="Set"/> = the flag turning ON, <see cref="Cleared"/> = turning OFF,
/// <see cref="Both"/> = either. Mirrors the engine's existing flag-transition
/// handling (ON/OFF), so a user can bind a flag rising, falling, or both.</summary>
public enum StatusFlagEdge
{
    /// <summary>Fire when the flag transitions OFF → ON (rising).</summary>
    Set,
    /// <summary>Fire when the flag transitions ON → OFF (falling).</summary>
    Cleared,
    /// <summary>Fire on either edge (Set or Cleared).</summary>
    Both,
}

/// <summary>One configured Status flag trigger: the flag to watch, the voice to emit on its
/// configured edge. Built by ConfigMapper from the UI's Status-Flag-Triggers
/// section and pushed into the engine via <see cref="EffectEngine.SetStatusFlagTriggers"/>.
/// </summary>
/// <param name="FlagName">The canonical Status flag name (must be registered in
/// <see cref="FlagBits"/> so StatusMonitor diffs it).</param>
/// <param name="Spec">The voice to emit — the same EffectSpec shape journal actions use.</param>
/// <param name="Edge">Which transition edge fires the voice.</param>
/// <param name="Enabled">Whether the trigger is live. edmoza-gui-v3: a DISABLED legacy
/// entry must never occupy <see cref="EffectEngine"/>'s owned-flag set, or it would
/// preempt a tuned dedicated voice (OverheatWarning / GlideMode). The engine skips
/// any !Enabled entry in SetStatusFlagTriggers (durable — no reliance on the caller
/// filtering).</param>
public sealed record StatusFlagTriggerSpec(
    string FlagName,
    EffectSpec Spec,
    StatusFlagEdge Edge,
    bool Enabled = true);