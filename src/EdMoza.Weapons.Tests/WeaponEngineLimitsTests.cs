namespace EdMoza.Weapons.Tests;

/// <summary>
/// W3 engine limits, BOUNDARY-PINNED (t_6da02fdb). The judge audit t_8dd1cec9 showed every limit
/// was exercised somewhere but none was pinned: MaxConcurrentContinuous 3 -> 1 and 3 -> 2 kept the
/// whole suite green, ContinuousTimeoutMs 600 -> 60000 kept it green, DedupeMs 8 -> 7 / 8 -> 9 kept
/// it green and StartsPerSecond 40 -> 39 kept it green. That made the shipped numbers unfalsifiable:
/// a reader could not tell "measured and enforced" from "hard-coded and unused".
///
/// Each test below fails when its constant moves BY ONE (in either direction where that is
/// meaningful), which is what makes the number a claim instead of a comment. The values
/// (8 ms / 40 starts/s / 3 concurrent / 600 ms release) are deliberate and stay; only their
/// coverage was missing.
/// </summary>
public class WeaponEngineLimitsTests
{
    // ---- fixtures ---------------------------------------------------------------------------

    private static Cue Impulse(uint id) => new()
    {
        EventId = id,
        Family = "pulse",
        Size = "medium",
        Voice = "weapon_pulse_medium",
        Kind = "post",
        Magnitude = 0.5,
        Continuous = false,
        TimeoutMs = 0,
        Evidence = "limits-test",
    };

    /// <summary>A continuous cue with NO timeout_ms, so the 600 ms engine default applies.</summary>
    private static Cue Held(uint id, string voice = "weapon_beam_large") => new()
    {
        EventId = id,
        Family = "beam",
        Size = "large",
        Voice = voice,
        Kind = "start",
        Magnitude = 0.4,
        Continuous = true,
        TimeoutMs = 0,          // 0 => WeaponEngine.Options.ContinuousTimeoutMs
        Evidence = "limits-test",
    };

    private static CueMap Map(params Cue[] cues) => new() { Cues = cues.ToList(), Ignored = new() };

    private static TapEvent Post(long tick, uint id, ulong obj)
        => new(0, tick, 0, obj, id, TapEvent.KindPost, 1, 0f, 0f, true);

    private static TapEvent Start(long tick, uint id, ulong obj)
        => new(0, tick, 0, obj, id, TapEvent.KindStart, 1, 0f, 0f, true);

    // ---- concurrent continuous voices: 3 ------------------------------------------------------

    [Fact]
    public void FiveContinuousStartsOnOneTick_FiresExactlyThree_AndRateCapsTwo()
    {
        // MaxConcurrentContinuous = 3. Five held voices begin on the SAME tick, so the split is
        // decided by the active count alone, never by timing. Mutating the constant to 1 or 2 gives
        // 1/4 or 2/3 and fails; mutating it to 4 or 5 gives 4/1 or 5/0 and fails. The number is
        // enforced in BOTH directions.
        var map = Map(Held(201, "weapon_beam_large"), Held(202, "weapon_beam_medium"),
                      Held(203, "weapon_beam_small"), Held(204, "weapon_beam_large"),
                      Held(205, "weapon_beam_medium"));
        var engine = new WeaponEngine(map);

        var dispositions = new List<string>();
        for (ulong obj = 1; obj <= 5; obj++)
            dispositions.AddRange(engine.Process(Start(1000, 201, obj)).Select(h => h.Disposition));

        Assert.Equal(3, engine.Fired);
        Assert.Equal(2, engine.RateCapped);
        Assert.Equal(3, dispositions.Count(d => d == "fired"));
        Assert.Equal(2, dispositions.Count(d => d == "rate_capped"));
    }

    [Fact]
    public void ContinuousCap_FreesSlotsWhenAVoiceIsReleased_AndOnlyThen()
    {
        // The cap is a LIVE cap, not a lifetime budget: a voice the operator let go frees its slot.
        // A cap implemented as a total-starts counter, or as a one-way refusal, fails here.
        var map = Map(Held(201), Held(202), Held(203));
        var engine = new WeaponEngine(map);

        for (ulong obj = 1; obj <= 3; obj++) engine.Process(Start(1000, 201, obj));
        Assert.Equal(3, engine.Fired);

        // A 4th while all three are still held is capped.
        engine.Process(Start(1100, 201, 4));
        Assert.Equal(3, engine.Fired);
        Assert.Equal(1, engine.RateCapped);

        // 601 ms of silence releases all three (documented default window).
        var released = engine.ReleaseExpired(1601);
        Assert.Equal(3, released.Count);
        Assert.Equal(3, engine.Released);

        // ...and the slot is free again.
        engine.Process(Start(1700, 201, 4));
        Assert.Equal(4, engine.Fired);
        Assert.Equal(1, engine.RateCapped);
    }

    // ---- continuous release default: 600 ms ---------------------------------------------------

    [Fact]
    public void DefaultReleaseWindow_Is600ms_NotAt600_ReleasedAt601()
    {
        // The cue carries no timeout_ms, so WeaponEngine.Options.ContinuousTimeoutMs (600) decides.
        // A held beam re-posts every ~500 ms, so the window must clear one refresh interval and no
        // more. ContinuousTimeoutMs 600 -> 500 would release while the beam is still held (it fails
        // here at 600); 600 -> 60000 leaves a beam running for a minute after the trigger came up
        // (it also fails here).
        var map = Map(Held(201));
        var engine = new WeaponEngine(map);

        var fired = engine.Process(Start(1000, 201, 1));
        Assert.Equal("fired", Assert.Single(fired).Disposition);

        // Exactly 600 ms of silence: still held (the window is inclusive), no release yet.
        Assert.Empty(engine.ReleaseExpired(1600));
        Assert.Equal(0, engine.Released);

        // One millisecond past the window: the voice is let go.
        var released = engine.ReleaseExpired(1601);
        Assert.Equal("released", Assert.Single(released).Disposition);
        Assert.Equal(1, engine.Released);
    }

    [Fact]
    public void RefreshedContinuousVoice_RestartsItsReleaseClock()
    {
        // The window is measured from the LAST refresh, not from the first start: a beam held for
        // two seconds (refreshing every 500 ms) must not be released mid-hold. Without this, a 600 ms
        // window would still pass the single-shot test above while cutting real beams at 600 ms.
        var map = Map(Held(201));
        var engine = new WeaponEngine(map);

        // The held beam re-posts as kind=1 (post) every ~500 ms - the tape's own refresh shape.
        // A lone kind=2 on an already-running voice is the RELEASE signature, not a refresh.
        engine.Process(Start(1000, 201, 1));
        engine.Process(Post(1500, 201, 1));
        engine.Process(Post(2000, 201, 1));
        Assert.Equal(1, engine.Fired);
        Assert.Equal(2, engine.Refreshed);

        // 2400 is 400 ms past the last refresh: still held.
        Assert.Empty(engine.ReleaseExpired(2400));
        // 2601 is 601 ms past the last refresh: released.
        Assert.Single(engine.ReleaseExpired(2601));
    }

    // ---- dedupe window: 8 ms -----------------------------------------------------------------

    [Fact]
    public void DedupeWindow_Is8ms_DedupedAt7_FiredAt8()
    {
        // Same event id, same emitter, two posts. 7 ms apart is inside the window (one shot);
        // 8 ms apart is the boundary and must fire (the window is `< DedupeMs`).
        // DedupeMs 8 -> 7 stops deduping at 7 ms; 8 -> 9 dedupes at 8 ms. Both fail here.
        var map = Map(Impulse(101));
        var engine = new WeaponEngine(map);

        Assert.Equal("fired", Assert.Single(engine.Process(Post(1000, 101, 1))).Disposition);

        var at7 = engine.Process(Post(1007, 101, 1));
        Assert.Equal("deduped", Assert.Single(at7).Disposition);
        Assert.Equal(1, engine.Deduped);

        // Exactly 8 ms after the FIRE at 1000: on the boundary, so it fires (the window is
        // `< DedupeMs`). This is the half that catches 8 -> 9, exactly as the 7 ms shot above
        // catches 8 -> 7. One test, both directions.
        var at8 = engine.Process(Post(1008, 101, 1));
        Assert.Equal("fired", Assert.Single(at8).Disposition);
        Assert.Equal(2, engine.Fired);
        Assert.Equal(1, engine.Deduped);
    }

    [Fact]
    public void Dedupe_IsKeyedOnEventAndEmitter_TwoMountsFireTwice()
    {
        // Two mounts firing the same weapon are two shots: the window must not collapse them. This
        // is the other half of the dedupe contract - a mutation that keys on the event id alone
        // (ignoring the emitter) would make the twin-mount Anaconda fire once instead of twice.
        var map = Map(Impulse(101));
        var engine = new WeaponEngine(map);

        engine.Process(Post(1000, 101, obj: 1));
        engine.Process(Post(1000, 101, obj: 2));

        Assert.Equal(2, engine.Fired);
        Assert.Equal(0, engine.Deduped);
    }

    // ---- starts per second: 40 ---------------------------------------------------------------

    [Fact]
    public void StartsPerSecond_Is40_45DistinctStartsGive40Fired5Capped_ThenWindowRolls()
    {
        // 45 distinct starts on one tick (a full Anaconda salvo is >20/s; the tap is not trusted to
        // be well behaved). StartsPerSecond 40 -> 39 gives 39/6; 40 -> 20 gives 20/25. Both fail.
        var map = Map(Impulse(101));
        var engine = new WeaponEngine(map);

        for (ulong obj = 1; obj <= 45; obj++) engine.Process(Post(1000, 101, obj));

        Assert.Equal(40, engine.Fired);
        Assert.Equal(5, engine.RateCapped);

        // The bucket is a rolling 1000 ms window: one start at +1001 ms is outside it and fires,
        // and it does NOT reset the count of the ones still inside the window.
        var later = engine.Process(Post(2001, 101, obj: 99));
        Assert.Equal("fired", Assert.Single(later).Disposition);
        Assert.Equal(41, engine.Fired);
        Assert.Equal(5, engine.RateCapped);
    }

    [Fact]
    public void StartsPerSecond_DoesNotCapASequentialCadenceUnder40PerSecond()
    {
        // The cap must not bite on real fire: 39 starts spread at 25 ms cadence in one second is a
        // legal salvo and every one of them must fire.
        var map = Map(Impulse(101));
        var engine = new WeaponEngine(map);

        for (int i = 0; i < 39; i++) engine.Process(Post(1000 + i * 25, 101, (ulong)(i + 1)));

        Assert.Equal(39, engine.Fired);
        Assert.Equal(0, engine.RateCapped);
    }
}
