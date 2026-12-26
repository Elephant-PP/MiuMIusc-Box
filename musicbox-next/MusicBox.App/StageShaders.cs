using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace MusicBox.App;

/// <summary>
/// The compiled programs of Stage.hlsl. Compiling takes two seconds, so it happens while developing:
/// run MusicBox.App.Tests with the argument shaders after a change. A test compares the source with the pack.
/// </summary>
internal static class StageShaders
{
    const string Resource = "MusicBox.App.Stage.shaders";

    public static Dictionary<string, byte[]> Load()
    {
        using var stream = Open();
        stream.Seek(SHA256.HashSizeInBytes, SeekOrigin.Begin);
        using var reader = new BinaryReader(new BrotliStream(stream, CompressionMode.Decompress));
        int count = reader.ReadInt32();
        var programs = new Dictionary<string, byte[]>(count);
        for (int i = 0; i < count; i++) programs[reader.ReadString()] = reader.ReadBytes(reader.ReadInt32());
        return programs;
    }

    static Stream Open() => typeof(StageShaders).Assembly.GetManifestResourceStream(Resource)
        ?? throw new NotSupportedException(Resource);

    internal static void Save(string path, byte[] source, IReadOnlyDictionary<string, byte[]> programs)
    {
        using var file = File.Create(path);
        file.Write(SHA256.HashData(source));
        using var writer = new BinaryWriter(new BrotliStream(file, CompressionLevel.SmallestSize));
        writer.Write(programs.Count);
        foreach (var (name, code) in programs.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            writer.Write(name);
            writer.Write(code.Length);
            writer.Write(code);
        }
    }

    internal static bool Matches(byte[] source)
    {
        using var stream = Open();
        var made = new byte[SHA256.HashSizeInBytes];
        stream.ReadExactly(made);
        return made.AsSpan().SequenceEqual(SHA256.HashData(source));
    }
}
