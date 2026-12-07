using System.Text.Json.Serialization;

namespace EdMoza.WindowsUI.Models;

/// <summary>
/// Main configuration model matching SDD §8 schema.
/// </summary>
public record Config
{
    /// <summary>ED telemetry directory, may include env vars.</summary>
    [JsonPropertyName("telemetryDir")]
    public string TelemetryDir { get; init; } = "%USERPROFILE%\\Saved Games\\Frontier Developments\\Elite Dangerous";

    /// <summary>Global gain scaling (0–1).</summary>
    [JsonPropertyName("masterGain")]
    public double MasterGain { get; init; } = 1.0;

    /// <summary>FFB engine configuration.</summary>
    [JsonPropertyName("engine")]
    public EngineConfig Engine { get; init; } = new();

    /// <summary>MOZA device configuration.</summary>
    [JsonPropertyName("device")]
    public DeviceConfig Device { get; init; } = new();

    /// <summary>Logging configuration.</summary>
    [JsonPropertyName("logging")]
    public LoggingConfig Logging { get; init; } = new();

    /// <summary>Per-effect configuration overrides.</summary>
    [JsonPropertyName("effects")]
    public List<EffectConfig> Effects { get; init; } = new();
}

/// <summary>Engine-level tuning.</summary>
public record EngineConfig
{
    public int ContinuousUpdateIntervalMs { get; init; } = 20;
    public int BurstCoalesceMs { get; init; } = 50;
    public int MaxContinuousMs { get; init; } = 0;
    public int IndexStart { get; init; } = 1;
    public int IndexEnd { get; init; } = 80;
}

/// <summary>MOZA device configuration.</summary>
public record DeviceConfig
{
    public string PreferredName { get; init; } = string.Empty;
    public int[] AutoReconnectMs { get; init; } = new[] { 1000, 5000 };
    public string FfbEnableParam { get; init; } = "Main_CtrlFfbEnable";
}

/// <summary>Logging configuration.</summary>
public record LoggingConfig
{
    public string File { get; init; } = "%LOCALAPPDATA%\\EDMozaBridge\\bridge.log";
    public string Level { get; init; } = "info";
    public long MaxBytes { get; init; } = 1_048_576;
    public int BackupCount { get; init; } = 3;
}

/// <summary>Per-effect configuration.</summary>
public record EffectConfig
{
    /// <summary>Logical effect identifier (e.g., HullDamage, Overheating).</summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    /// <summary>Whether this effect is enabled.</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; } = true;

    /// <summary>Effect type: constant, ramp, sine, etc.</summary>
    [JsonPropertyName("type")]
    public string Type { get; init; } = "constant";

    /// <summary>Magnitude (0–1).</summary>
    [JsonPropertyName("mag")]
    public double Mag { get; init; } = 0.5;

    /// <summary>Duration in ms (0–65535).</summary>
    [JsonPropertyName("durationMs")]
    public ushort DurationMs { get; init; } = 300;

    /// <summary>Axis: x, y, or both.</summary>
    [JsonPropertyName("axis")]
    public string Axis { get; init; } = "both";

    /// <summary>Direction vector [x, y] (degrees*100).</summary>
    [JsonPropertyName("direction")]
    public List<double> Direction { get; init; } = new() { 0, 0 };

    /// <summary>Envelope parameters.</summary>
    [JsonPropertyName("envelope")]
    public Envelope? Envelope { get; init; }
}

public record Envelope
{
    public double AttackLevel { get; init; } = 0.4;
    public double FadeLevel { get; init; } = 0.2;
    public uint AttackMs { get; init; } = 30;
    public uint FadeMs { get; init; } = 60;
}
