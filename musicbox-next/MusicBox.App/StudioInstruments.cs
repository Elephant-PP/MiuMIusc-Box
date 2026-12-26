using MusicBox.Core;

namespace MusicBox.App;

// One glyph per family. The track tile remains the colour picker,
// even if the user overrides its MIDI instrument.
internal static class StudioInstruments
{
    /// <summary>The glyph a track shows once it uses this voice. Blocks, modules and schemes keep their own artwork.</summary>
    public static Glyph? VoiceGlyph(string voice) =>
        voice != "fl:studio" && (voice.StartsWith("synth:", StringComparison.Ordinal) || voice.StartsWith("fl:", StringComparison.Ordinal))
            ? For(new ProjectTrack { Voice = voice }) : null;

    public static Glyph For(ProjectTrack track) => InstrumentCategory.For(track) switch
    {
        "zither" when track.Voice == "synth:harp" => Glyph.Harp,
        "strings" when track.Program is 46 or 47 && InstrumentCategory.FollowsProgram(track.Voice) => track.Program == 46 ? Glyph.Harp : Glyph.Drum,
        "keyboard" or "organ" => Glyph.Keys,
        "strings" => Glyph.Violin,
        "guitar" or "zither" => Glyph.Guitar,
        "bass" => Glyph.BassClef,
        "drums" => Glyph.Drum,
        "chromatic" => Glyph.Mallets,
        "ensemble" or "pad" => Glyph.Layers,
        "brass" => Glyph.Trumpet,
        "pipe" or "reed" => Glyph.Flute,
        "noteblock" => Glyph.Block,
        "lead" => Glyph.Notes,
        _ => Glyph.Waveform
    };
}
