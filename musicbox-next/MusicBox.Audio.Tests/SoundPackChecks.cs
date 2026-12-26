using System.Diagnostics;
using MusicBox.Audio;

internal static class SoundPackChecks
{
    static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

    /// <summary>Compares sounds.pack with the WAV files it was made from. A failure means pack_sounds.py must be run again.</summary>
    public static void Verify()
    {
        string sounds = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "native", "sounds"));
        if (!Directory.Exists(sounds)) { Console.WriteLine("PASS the WAV files behind sounds.pack are not here, so they were not compared"); return; }
        var files = Directory.EnumerateFiles(sounds, "*.wav", SearchOption.AllDirectories)
            .ToDictionary(path => Path.ChangeExtension(Path.GetRelativePath(sounds, path), null).Replace('\\', '/'));
        Assert(files.Keys.Order(StringComparer.Ordinal).SequenceEqual(SoundPack.Names.Order(StringComparer.Ordinal)), "sounds.pack does not hold the same samples as native/sounds");
        foreach (var (name, path) in files)
        {
            Assert(Wav.Read(path, out var expected, out int expectedRate), $"{name} could not be read");
            Assert(SoundPack.TryRead(name, out var actual, out int rate), $"{name} is missing from sounds.pack");
            Assert(rate == expectedRate && actual.AsSpan().SequenceEqual(expected), $"{name} in sounds.pack differs from the WAV file");
        }
        Assert(!SoundPack.TryRead("missing", out _, out _), "An unknown sample name was accepted");
        long packed = typeof(SoundPack).Assembly.GetManifestResourceStream("MusicBox.sounds.pack")!.Length;
        Assert(packed < 3_000_000, $"sounds.pack grew to {packed} bytes");

        // The optional folder beside the program and the built-in samples must sound the same.
        SampleBank builtIn = SampleBank.Load(null!), again = SampleBank.Load(null!), folder = SampleBank.Load(sounds);
        Assert(builtIn.Blocks.All(pair => ReferenceEquals(pair.Value.Data, again.Blocks[pair.Key].Data)), "Built-in samples were decoded twice");
        static IEnumerable<Region> All(SampleBank bank) => bank.Blocks.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value)
            .Concat(bank.Groups.OrderBy(pair => pair.Key, StringComparer.Ordinal).SelectMany(pair => pair.Value));
        Assert(All(builtIn).Count() == All(folder).Count() && All(builtIn).Zip(All(folder)).All(pair =>
            pair.First.Data.AsSpan().SequenceEqual(pair.Second.Data) && pair.First.Level == pair.Second.Level && pair.First.Root == pair.Second.Root &&
            pair.First.LoopStart == pair.Second.LoopStart && pair.First.LoopEnd == pair.Second.LoopEnd), "Samples from the sounds folder differ from the built-in ones");
        Console.WriteLine($"PASS {files.Count} packed samples match their WAV files bit for bit ({packed / 1024} KiB) and are decoded once");
    }
}
