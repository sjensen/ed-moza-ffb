namespace EdMoza.Weapons.Tests;

/// <summary>
/// W7 (t_e313bf76): the single-line parser the live tail feeds. It must accept exactly the
/// lines the offline tools accept, because the live runtime's parity with the CLI depends on
/// both sharing one parser.
/// </summary>
public class ReplayTryParseTests
{
    [Fact]
    public void V2Line_ParsesAllFields()
    {
        Assert.True(Replay.TryParseLine(
            "ev seq=42 tick=12345 id=3203014093 obj=7 kind=2 sem=5 d=12.5 az=-30.25 fl=1",
            out var ev));

        Assert.Equal(42UL, ev.Seq);
        Assert.Equal(12345L, ev.TickMs);
        Assert.Equal(3203014093u, ev.EventId); // uint: must exceed int.MaxValue
        Assert.Equal(7UL, ev.GameObject);
        Assert.Equal(TapEvent.KindStart, ev.Kind);
        Assert.True(ev.IsContinuous);
        Assert.Equal(12.5f, ev.DistanceM);
        Assert.Equal(-30.25f, ev.AzimuthDeg);
        Assert.True(ev.LocalVerified);
    }

    [Fact]
    public void V1Line_ParsesWithDefaults()
    {
        Assert.True(Replay.TryParseLine("ev seq=1 tick=1000 id=101 obj=3", out var ev));

        Assert.Equal(1UL, ev.Seq);
        Assert.Equal(1000L, ev.TickMs);
        Assert.Equal(101u, ev.EventId);
        Assert.Equal(3UL, ev.GameObject);
        Assert.Equal(TapEvent.KindPost, ev.Kind); // v1 defaulted to post
        Assert.False(ev.IsContinuous);
        Assert.Equal(1u, ev.Flags);
        Assert.Equal(0f, ev.DistanceM);
    }

    [Theory]
    [InlineData("")]
    [InlineData("tap ring v2 magic=EMTP capacity=4096 session=12345")]
    [InlineData("ev seq=abc tick=1 id=1 obj=1")]
    [InlineData("not an event at all")]
    public void NonEventLines_ReturnFalse(string line)
    {
        Assert.False(Replay.TryParseLine(line, out _));
    }

    [Fact]
    public void MalformedOptionalField_DegradesLikeTheOfflineParser()
    {
        // A bad optional field (kind=x) leaves the optional groups unmatched; the line still
        // parses on the required prefix with v1 defaults - exactly what the CLI `Read` does.
        // The live tail must not be stricter than the offline tools, or parity breaks.
        Assert.True(Replay.TryParseLine("ev seq=1 tick=1 id=1 obj=1 kind=x", out var ev));
        Assert.Equal(TapEvent.KindPost, ev.Kind);
        Assert.Equal(1u, ev.Flags);
    }

    [Fact]
    public void PartialTrailingLine_ReturnsFalse_UntilCompleted()
    {
        // The live tail sees half a line before the writer finishes it; the parser must not
        // fabricate an event from the fragment.
        Assert.False(Replay.TryParseLine("ev seq=9 tick=99 id=10", out _));
        Assert.True(Replay.TryParseLine("ev seq=9 tick=99 id=10 obj=2", out var ev));
        Assert.Equal(10u, ev.EventId);
    }
}
