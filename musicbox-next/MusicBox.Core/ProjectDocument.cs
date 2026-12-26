using System.Text.Json;
using System.Text.Json.Serialization;

namespace MusicBox.Core;

public sealed class ProjectDocument
{
    public string Name { get; set; } = "新乐曲";
    public int Ppq { get; set; } = 480;
    public int Format { get; set; } = 1;
    public List<TempoChange> TempoMap { get; set; } = [new()];
    [JsonPropertyName("timeSigMap")]
    public List<TimeSignatureChange> TimeSignatureMap { get; set; } = [new()];
    public List<ProjectTrack> Tracks { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GroupVoicePreset { get; set; }
    public SmpteTiming? Smpte { get; set; }
    public double EndTick { get; set; }
    public string? SourceFormat { get; set; }
    public string? SourceContent { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    static long nextIdCounter;
    static readonly string IdPrefix = Guid.NewGuid().ToString("N")[..6];
    internal static string NextId() => IdPrefix + Interlocked.Increment(ref nextIdCounter).ToString("x");

    public static ProjectDocument CreateEmpty() => new() { Tracks = [new ProjectTrack()] };
}

public sealed class ProjectTrack
{
    string? id;
    public string Id { get => id ??= ProjectDocument.NextId(); set => id = string.IsNullOrEmpty(value) ? null : value; }
    public string Name { get; set; } = "轨道 1";
    public int Channel { get; set; }
    public int Program { get; set; }
    public bool IsDrum { get; set; }
    public string Color { get; set; } = TrackPalette.At(0);
    public bool Muted { get; set; }
    public bool Soloed { get; set; }
    public string Voice { get; set; } = "gm";
    // The preset's assignment is stable when the user edits pitches or reorders tracks.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PresetVoice { get; set; }
    /// <summary>音量、声像、表情、弯音等演奏控制，按时间排列。修改时整组替换，不要改动数组里的内容。</summary>
    [JsonConverter(typeof(TrackControl.Converter))]
    public TrackControl[] Controls { get; set; } = [];
    public TrackAction Action { get; set; } = new();
    public List<ProjectNote> Notes { get; set; } = [];
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class ProjectNote
{
    string? id;
    public string Id { get => id ??= ProjectDocument.NextId(); set => id = string.IsNullOrEmpty(value) ? null : value; }
    public double Tick { get; set; }
    public double Duration { get; set; } = 120;
    public int Pitch { get; set; } = 60;
    public int Velocity { get; set; } = 100;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Channel { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class TrackAction
{
    public string Preset { get; set; } = "fall";
    public double Speed { get; set; } = 1;
    public double Amplitude { get; set; } = 1;
    public double Spread { get; set; } = 1;
    public double Size { get; set; } = 1;
    public double Hue { get; set; }
    public bool Enabled { get; set; } = true;
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class TempoChange
{
    public double Tick { get; set; }
    public int UsPerQuarter { get; set; } = 500000;
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class TimeSignatureChange
{
    public double Tick { get; set; }
    public int Numerator { get; set; } = 4;
    public int Denominator { get; set; } = 4;
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class SmpteTiming
{
    public double Fps { get; set; }
    public int TicksPerFrame { get; set; }
    public double TicksPerSecond { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}
