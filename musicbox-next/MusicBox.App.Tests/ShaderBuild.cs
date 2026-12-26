using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using MusicBox.App;

/// <summary>Compiles Stage.hlsl with the compiler that is part of Windows and packs the result for the app.</summary>
static unsafe class ShaderBuild
{
    [DllImport("d3dcompiler_47.dll")]
    static extern int D3DCompile(byte* source, nuint length, byte* name, void* defines, void* include, byte* entry, byte* target,
        uint flags, uint moreFlags, void** code, void** messages);

    static string Folder([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "MusicBox.App");

    /// <summary>With the line ends of the repository, so a checkout with others still counts as the same source.</summary>
    static byte[] Source() => Encoding.UTF8.GetBytes(File.ReadAllText(Path.Combine(Folder(), "Stage.hlsl")).ReplaceLineEndings("\n"));

    public static bool UpToDate() => StageShaders.Matches(Source());

    public static void Run()
    {
        byte[] source = Source();
        var programs = StageScene.Entries.AsParallel().ToDictionary(entry => entry, entry => Compile(source, entry));
        string pack = Path.GetFullPath(Path.Combine(Folder(), "Stage.shaders"));
        StageShaders.Save(pack, source, programs);
        Console.WriteLine($"{programs.Count} programs, {programs.Values.Sum(code => code.Length)} bytes, packed into {new FileInfo(pack).Length}: {pack}");
    }

    static byte[] Compile(byte[] source, string entry)
    {
        byte[] name = Encoding.UTF8.GetBytes(entry + "\0"), target = Encoding.UTF8.GetBytes(entry.EndsWith("VS") ? "vs_5_0\0" : "ps_5_0\0");
        void* code = null, messages = null;
        int result;
        fixed (byte* text = source, entryName = name, profile = target)
            result = D3DCompile(text, (nuint)source.Length, entryName, null, null, entryName, profile, 1u << 15, 0, &code, &messages);
        string said = messages == null ? "" : Encoding.UTF8.GetString(Take(messages)).TrimEnd('\0', '\n');
        if (result < 0) throw new InvalidDataException($"{entry}: {said}");
        return Take(code);
    }

    static byte[] Take(void* blob)
    {
        void** table = *(void***)blob;
        var bytes = new ReadOnlySpan<byte>(((delegate* unmanaged<void*, byte*>)table[3])(blob),
            (int)((delegate* unmanaged<void*, nuint>)table[4])(blob)).ToArray();
        ((delegate* unmanaged<void*, uint>)table[2])(blob);
        return bytes;
    }
}
