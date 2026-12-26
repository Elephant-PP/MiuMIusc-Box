using System.IO;
using System.Text;

/// <summary>在测试里现做一个很小的 SoundFont 2 文件，不依赖任何外部音源库。</summary>
internal static class TestFont
{
    public const int KeyRange = 43, VelocityRange = 44, SampleModes = 54, ExclusiveClass = 57, Attenuation = 48, Pan = 17, Release = 38, FineTune = 52;

    public sealed record Sample(string Name, short[] Data, int LoopStart, int LoopEnd, int Root, int Cents = 0, int Type = 1, int Rate = 44100);
    /// <param name="Target">乐器层指向采样，预置层指向乐器；-1 表示其余区域共用的默认值。</param>
    public sealed record Zone(int Target, params (int Id, int Value)[] Gens);
    public sealed record Instrument(string Name, params Zone[] Zones);
    public sealed record Preset(string Name, int Bank, int Program, params Zone[] Zones);

    public static int Range(int low, int high) => low | high << 8;

    public static short[] Sine(double hz, double seconds, double level = .5, double fade = 0, double phase = 0) =>
        [.. Enumerable.Range(0, (int)(44100 * seconds)).Select(n => (short)Math.Round(32767 * level * Math.Exp(-fade * n / 44100.0) * Math.Sin(2 * Math.PI * hz * n / 44100 + phase)))];

    public static void Write(string path, Sample[] samples, Instrument[] instruments, Preset[] presets)
    {
        using var info = new MemoryStream();
        Chunk(info, "ifil", writer => { writer.Write((ushort)2); writer.Write((ushort)4); });
        Chunk(info, "INAM", writer => writer.Write(Encoding.ASCII.GetBytes("Test bank\0")));
        using var pcm = new MemoryStream();
        var starts = new int[samples.Length];
        Chunk(pcm, "smpl", writer =>
        {
            for (int i = 0, at = 0; i < samples.Length; i++)
            {
                starts[i] = at;
                foreach (short value in samples[i].Data) writer.Write(value);
                for (int k = 0; k < 46; k++) writer.Write((short)0);
                at += samples[i].Data.Length + 46;
            }
        });

        using var tables = new MemoryStream();
        void Layer(string header, string bags, string mods, string gens, int link, IReadOnlyList<(Action<BinaryWriter, int> Head, Zone[] Zones)> items)
        {
            int bag = 0;
            Chunk(tables, header, writer => { foreach (var (head, zones) in items) { head(writer, bag); bag += zones.Length; } });
            var all = items.SelectMany(item => item.Zones).ToArray();
            int gen = 0;
            Chunk(tables, bags, writer =>
            {
                foreach (var zone in all) { writer.Write((ushort)gen); writer.Write((ushort)0); gen += zone.Gens.Length + (zone.Target >= 0 ? 1 : 0); }
                writer.Write((ushort)gen); writer.Write((ushort)0);
            });
            Chunk(tables, mods, writer => writer.Write(new byte[10]));
            Chunk(tables, gens, writer =>
            {
                foreach (var zone in all)
                {
                    foreach (var (id, value) in zone.Gens) { writer.Write((ushort)id); writer.Write(unchecked((ushort)value)); }
                    if (zone.Target >= 0) { writer.Write((ushort)link); writer.Write((ushort)zone.Target); }
                }
                writer.Write(new byte[4]);
            });
        }
        static byte[] Name(string text) { var bytes = new byte[20]; Encoding.ASCII.GetBytes(text).CopyTo(bytes, 0); return bytes; }
        var presetItems = presets.Select(preset => ((Action<BinaryWriter, int>)((writer, bag) =>
        {
            writer.Write(Name(preset.Name)); writer.Write((ushort)preset.Program); writer.Write((ushort)preset.Bank); writer.Write((ushort)bag); writer.Write(new byte[12]);
        }), preset.Zones)).Append(((writer, bag) => { writer.Write(Name("EOP")); writer.Write(new byte[4]); writer.Write((ushort)bag); writer.Write(new byte[12]); }, [])).ToArray();
        var instrumentItems = instruments.Select(instrument => ((Action<BinaryWriter, int>)((writer, bag) =>
        {
            writer.Write(Name(instrument.Name)); writer.Write((ushort)bag);
        }), instrument.Zones)).Append(((writer, bag) => { writer.Write(Name("EOI")); writer.Write((ushort)bag); }, [])).ToArray();
        Layer("phdr", "pbag", "pmod", "pgen", 41, presetItems);
        Layer("inst", "ibag", "imod", "igen", 53, instrumentItems);
        Chunk(tables, "shdr", writer =>
        {
            for (int i = 0; i < samples.Length; i++)
            {
                var sample = samples[i];
                writer.Write(Name(sample.Name));
                writer.Write(starts[i]); writer.Write(starts[i] + sample.Data.Length); writer.Write(starts[i] + sample.LoopStart); writer.Write(starts[i] + sample.LoopEnd);
                writer.Write(sample.Rate); writer.Write((byte)sample.Root); writer.Write((sbyte)sample.Cents); writer.Write((ushort)0); writer.Write((ushort)sample.Type);
            }
            writer.Write(Name("EOS")); writer.Write(new byte[26]);
        });

        using var file = new FileStream(path, FileMode.Create);
        using var output = new BinaryWriter(file);
        output.Write("RIFF"u8);
        output.Write((uint)(4 + 3 * 12 + info.Length + pcm.Length + tables.Length));
        output.Write("sfbk"u8);
        foreach (var (type, body) in new[] { ("INFO", info), ("sdta", pcm), ("pdta", tables) })
        {
            output.Write("LIST"u8); output.Write((uint)(4 + body.Length)); output.Write(Encoding.ASCII.GetBytes(type));
            output.Write(body.ToArray());
        }
    }

    private static void Chunk(Stream target, string id, Action<BinaryWriter> fill)
    {
        using var body = new MemoryStream();
        using (var writer = new BinaryWriter(body, Encoding.ASCII, true)) fill(writer);
        using var output = new BinaryWriter(target, Encoding.ASCII, true);
        output.Write(Encoding.ASCII.GetBytes(id));
        output.Write((uint)body.Length);
        output.Write(body.ToArray());
        if (body.Length % 2 != 0) output.Write((byte)0);
    }
}
