using System.IO;
using MusicBox.Core;
using MusicBox.Midi;

namespace MusicBox.App;

internal static class ScoreFile
{
    const string Midi = "*.mid;*.midi;*.kar;*.rmi";
    const string Nbs = "*.nbs";
    const string MusicXml = "*.musicxml;*.xml;*.mxl";
    const string Text = "*.abc;*.txt;*.mms";
    const string Project = "*.mbxnext;*.mbx;*.json";

    public const string OpenFilter =
        $"所有支持乐谱与工程|{Midi};{Nbs};{MusicXml};{Text};{Project}|MIDI 与卡拉 OK|{Midi}|MC 音符盒|{Nbs}|MusicXML 乐谱|{MusicXml}|ABC 与简谱文本|{Text}|音乐盒工程|{Project}|所有文件|*.*";

    public static async Task<(ProjectDocument Document, bool Normalized)> LoadAsync(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        var document = extension is ".mid" or ".midi" or ".kar" or ".rmi"
            ? MidiFile.Parse(await File.ReadAllBytesAsync(path).ConfigureAwait(false), Path.GetFileNameWithoutExtension(path))
            : await ProjectFiles.LoadAsync(path).ConfigureAwait(false);
        return document.Smpte == null ? (document, false) : (MidiFile.ConvertSmpteToPpq(document), true);
    }
}
