namespace MusicBox.Core;

/// <summary>Defaults for new music only. Saved projects keep their own track colours.</summary>
public static class TrackPalette
{
    static readonly string[] Swatches =
    [
        "#0a84ff", "#8a78db", "#22a598", "#d67185",
        "#5984bd", "#bd8057", "#769e64", "#b571b0",
        "#42a2bc", "#6471c3", "#ba9655", "#8892a1"
    ];

    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(Swatches);
    public static string At(int index) => Swatches[index % Swatches.Length];
    public static string Next(string current) => At(1 + Array.FindIndex(Swatches,
        c => string.Equals(c, current, StringComparison.OrdinalIgnoreCase)));
}
