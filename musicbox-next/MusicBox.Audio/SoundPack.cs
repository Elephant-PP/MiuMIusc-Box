using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

namespace MusicBox.Audio;

/// <summary>
/// 内置采样包（sounds.pack，由 pack_sounds.py 生成）。16 位单声道 PCM 以线性预测加 Rice 编码无损存放，
/// 解码结果与 native/sounds 的 WAV 逐位相同；每个采样可独立、并行地解码。
/// </summary>
internal static class SoundPack
{
    private const int Block = 4096, Part = 128, History = 16;
    private readonly record struct Entry(int Rate, int Frames, int Offset, int Length);
    private static readonly Lazy<(byte[] Bytes, Dictionary<string, Entry> Entries)> Pack = new(Open);

    internal static IReadOnlyCollection<string> Names => Pack.Value.Entries.Keys;
    internal static bool Exists => typeof(SoundPack).Assembly.GetManifestResourceInfo("MusicBox.sounds.pack") != null;

    private static (byte[], Dictionary<string, Entry>) Open()
    {
        using var stream = typeof(SoundPack).Assembly.GetManifestResourceStream("MusicBox.sounds.pack");
        if (stream == null) return ([], []);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (!bytes.AsSpan(0, 4).SequenceEqual("MBS1"u8)) throw new InvalidDataException("内置采样包格式无效");
        int count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4)), at = 6;
        var entries = new Dictionary<string, Entry>(count, StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            int length = bytes[at++];
            string name = Encoding.UTF8.GetString(bytes, at, length);
            at += length;
            int Next() { int value = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at)); at += 4; return value; }
            entries[name] = new Entry(Next(), Next(), Next(), Next());
        }
        foreach (string name in entries.Keys.ToArray())
            entries[name] = entries[name] with { Offset = entries[name].Offset + at };
        return (bytes, entries);
    }

    internal static bool TryRead(string name, out float[] data, out int rate)
    {
        var (bytes, entries) = Pack.Value;
        if (!entries.TryGetValue(name, out var entry)) { data = []; rate = 0; return false; }
        rate = entry.Rate;
        data = Decode(bytes.AsSpan(entry.Offset, entry.Length), entry.Frames);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static float[] Decode(ReadOnlySpan<byte> source, int frames)
    {
        var data = new float[frames];
        // 最近 16 个样本放在块前面，预测时不必判断边界
        Span<int> pcm = stackalloc int[History + Block];
        Span<int> coefficients = stackalloc int[History];
        pcm.Clear();
        var bits = new BitReader(source);
        for (int start = 0; start < frames; start += Block)
        {
            int count = Math.Min(Block, frames - start);
            int order = (int)bits.Read(5), shift = (int)bits.Read(5);
            for (int i = 0; i < order; i++) coefficients[i] = (int)bits.Read(15) << 17 >> 17;
            int k = 0;
            for (int i = 0; i < count; i++)
            {
                if (i % Part == 0) k = (int)bits.Read(4);
                uint code = bits.ReadRice(k);
                long predicted = 0;
                for (int j = 0; j < order; j++) predicted += (long)coefficients[j] * pcm[History + i - 1 - j];
                int value = (int)(predicted >> shift) + ((int)(code >> 1) ^ -(int)(code & 1));
                pcm[History + i] = value;
                data[start + i] = value / 32768f;
            }
            pcm.Slice(count, History).CopyTo(pcm);
        }
        return data;
    }

    private ref struct BitReader(ReadOnlySpan<byte> source)
    {
        private readonly ReadOnlySpan<byte> source = source;
        private ulong buffer;   // 高位对齐，尚未读取的位在最前
        private int available, position;

        private void Fill()
        {
            while (available <= 56 && position < source.Length)
            {
                buffer |= (ulong)source[position++] << (56 - available);
                available += 8;
            }
        }

        internal uint Read(int count)
        {
            if (count == 0) return 0;
            if (available < count) Fill();
            if (available < count) throw new InvalidDataException("内置采样包不完整");
            uint value = (uint)(buffer >> (64 - count));
            buffer <<= count;
            available -= count;
            return value;
        }

        internal uint ReadRice(int k)
        {
            uint quotient = 0;
            while (true)
            {
                if (available == 0) Fill();
                if (available == 0) throw new InvalidDataException("内置采样包不完整");
                int zeros = Math.Min(BitOperations.LeadingZeroCount(buffer), available);
                quotient += (uint)zeros;
                if (zeros < available)
                {
                    buffer = zeros == 63 ? 0 : buffer << (zeros + 1);
                    available -= zeros + 1;
                    return quotient << k | Read(k);
                }
                buffer = 0;
                available = 0;
            }
        }
    }
}
