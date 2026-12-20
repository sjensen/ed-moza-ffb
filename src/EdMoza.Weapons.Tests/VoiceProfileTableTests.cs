using System.Text.Json;
using EdMoza.Weapons;

namespace EdMoza.Weapons.Tests;

/// <summary>
/// W16 (t_037b47fe): the family x size voice profile table. Tests the load/validate
/// surface and the resolution order the operator's per-weapon tuning depends on:
/// exact (family x size) -> wildcard (family x "*") -> compiled default.
/// </summary>
public class VoiceProfileTableTests
{
    private static readonly JsonSerializerOptions Json
        = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

    private static string JsonOf(string entries) => $"{{\"voices\":[{entries}]}}";

    private static VoiceProfileTable From(string json)
    {
        var table = VoiceProfileTable.FromConfig(json, Json);
        Assert.True(table.IsValid, "table should parse valid: " + table.Error);
        return table;
    }

    /// <summary>Resolve and assert non-null (the resolver returns null only for unknown families).</summary>
    private static VoiceProfile Resolve(VoiceProfileTable table, string family, string size)
    {
        var p = table.Resolve(family, size);
        Assert.NotNull(p);
        return p!;
    }

    [Fact]
    public void Load_AcceptsTheOperatorShapedEntry()
    {
        // The exact shape from the card: snake_case keys, camelCase durationMs/dirY, null tail.
        var table = From(JsonOf(
            """{"family":"cannon","size":"huge","gain":0.50,"shape":"constant","durationMs":95,"dirY":18000,"tail":null}"""));

        var p = Resolve(table, "cannon", "huge");
        Assert.Equal(0.50, p.Gain);
        Assert.Equal("constant", p.Shape);
        Assert.Equal(95, p.DurationMs);
        Assert.Equal(18000, p.DirY);
        Assert.Null(p.Tail);
    }

    [Fact]
    public void Resolve_ExactBeatsWildcard()
    {
        var table = From(JsonOf(
            """{"family":"cannon","size":"*","gain":0.70,"shape":"constant","durationMs":95,"dirY":18000,"tail":null}, """ +
            """{"family":"cannon","size":"huge","gain":0.50,"shape":"constant","durationMs":95,"dirY":18000,"tail":null}"""));

        Assert.Equal(0.50, Resolve(table, "cannon", "huge").Gain);  // exact wins
        Assert.Equal(0.70, Resolve(table, "cannon", "small").Gain); // wildcard serves the rest
    }

    [Fact]
    public void Resolve_WildcardSizeAppliesAcrossSizes()
    {
        var table = From(JsonOf(
            """{"family":"plasma","size":"*","gain":0.25,"shape":"constant","durationMs":350,"dirY":18000,"tail":null}"""));

        Assert.Equal(0.25, Resolve(table, "plasma", "large").Gain);
        Assert.Equal(0.25, Resolve(table, "plasma", "huge").Gain);
    }

    [Fact]
    public void Resolve_UnknownCombinationFallsBackToCompiledDefault()
    {
        // No exact, no wildcard for "frag": resolution must fall back to the compiled default
        // (today's Families dictionary), never invent a value.
        var table = From(JsonOf(
            """{"family":"cannon","size":"huge","gain":0.50,"shape":"constant","durationMs":95,"dirY":18000,"tail":null}"""));

        var p = Resolve(table, "frag", "large");
        Assert.Equal("frag", p.Family);
        Assert.Equal("constant", p.Shape);       // frag is a constant thump (operator, live test)
        Assert.True(p.Gain > 0);                 // a real recipe, not zero
    }

    [Fact]
    public void Resolve_UnknownFamilyHasNoDefault_ReturnsNull()
    {
        var table = From(JsonOf(
            """{"family":"cannon","size":"huge","gain":0.50,"shape":"constant","durationMs":95,"dirY":18000,"tail":null}"""));

        // "photon" has no compiled recipe anywhere => null, so the caller falls back without guessing.
        Assert.Null(table.Resolve("photon", "large"));
    }

    [Fact]
    public void Invalid_GainOverOne_RejectsTheWholeTable()
    {
        var table = VoiceProfileTable.FromConfig(JsonOf(
            """{"family":"cannon","size":"huge","gain":1.2,"shape":"constant","durationMs":95,"dirY":18000,"tail":null}"""), Json);
        Assert.False(table.IsValid);
        Assert.Contains("gain", table.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_NegativeGain_RejectsTheWholeTable()
    {
        var table = VoiceProfileTable.FromConfig(JsonOf(
            """{"family":"cannon","size":"huge","gain":-0.1,"shape":"constant","durationMs":95,"dirY":18000,"tail":null}"""), Json);
        Assert.False(table.IsValid);
        Assert.Contains("gain", table.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_BadShape_RejectsTheWholeTable()
    {
        // The card's invalid-table example: an unknown shape must fail the whole table
        // so a typo cannot silently change feel.
        var table = VoiceProfileTable.FromConfig(JsonOf(
            """{"family":"cannon","size":"huge","gain":0.5,"shape":"sawtooth","durationMs":95,"dirY":18000,"tail":null}"""), Json);
        Assert.False(table.IsValid);
        Assert.Contains("shape", table.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_UnknownSize_RejectsTheWholeTable()
    {
        var table = VoiceProfileTable.FromConfig(JsonOf(
            """{"family":"cannon","size":"titan","gain":0.5,"shape":"constant","durationMs":95,"dirY":18000,"tail":null}"""), Json);
        Assert.False(table.IsValid);
        Assert.Contains("size", table.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_MalformedJson_RejectsTheWholeTable()
    {
        var table = VoiceProfileTable.FromConfig("{ not json ]", Json);
        Assert.False(table.IsValid);
        Assert.False(string.IsNullOrEmpty(table.Error));
    }

    [Fact]
    public void Invalid_EmptyGainOnValidEntry_RejectsTheWholeTable()
    {
        var table = VoiceProfileTable.FromConfig(JsonOf(
            """{"family":"cannon","size":"huge","shape":"constant","durationMs":95,"dirY":18000,"tail":null}"""), Json);
        Assert.False(table.IsValid);
    }

    [Fact]
    public void Invalid_NonNullTailOnlyForKnownShape()
    {
        // A tail must name a real shape; an unknown tail is a typo waiting to happen.
        var table = VoiceProfileTable.FromConfig(JsonOf(
            """{"family":"plasma","size":"large","gain":0.25,"shape":"constant","durationMs":350,"dirY":18000,"tail":"zigzag"}"""), Json);
        Assert.False(table.IsValid);
    }

    [Fact]
    public void Valid_NullTailAccepted()
    {
        var table = From(JsonOf(
            """{"family":"plasma","size":"large","gain":0.25,"shape":"constant","durationMs":350,"dirY":18000,"tail":null}"""));
        Assert.True(table.IsValid);
        Assert.Null(Resolve(table, "plasma", "large").Tail);
    }

    [Fact]
    public void Resolve_DoesNotMutateWildcardIntoExactLookup()
    {
        // Resolving (cannon, big_huge) with a wildcard cannon:* must NOT accidentally treat the
        // wildcard as an exact match for a different size - the wildcard applies only when the
        // requested size has no exact row, and a wildcard row itself is never the "exact" row.
        var table = From(JsonOf(
            """{"family":"cannon","size":"small","gain":0.30,"shape":"constant","durationMs":70,"dirY":18000,"tail":null}, """ +
            """{"family":"cannon","size":"*","gain":0.70,"shape":"constant","durationMs":95,"dirY":18000,"tail":null}"""));

        Assert.Equal(0.30, Resolve(table, "cannon", "small").Gain);   // exact
        Assert.Equal(0.70, Resolve(table, "cannon", "large").Gain);   // wildcard (no large row) - NOT 0.30
        Assert.Equal(0.70, Resolve(table, "cannon", "medium").Gain);  // wildcard
    }

    [Fact]
    public void RoundTrip_SerializesBackToSnakeCaseKeys()
    {
        var table = From(JsonOf(
            """{"family":"cannon","size":"huge","gain":0.50,"shape":"constant","durationMs":95,"dirY":18000,"tail":null}"""));
        var back = table.ToConfigJson(Json);
        using var doc = JsonDocument.Parse(back);
        Assert.True(doc.RootElement.TryGetProperty("voices", out var voices));
        Assert.Equal(JsonValueKind.Array, voices.ValueKind);
        var first = voices[0];
        Assert.True(first.TryGetProperty("gain", out var gain) && gain.GetDouble() == 0.50);
        Assert.True(first.TryGetProperty("durationMs", out _));   // camelCase, as the card shows
        Assert.True(first.TryGetProperty("dirY", out _));
    }
}