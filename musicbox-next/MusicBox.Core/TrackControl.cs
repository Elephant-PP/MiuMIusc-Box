using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MusicBox.Core;

/// <summary>
/// 与音符同时进行的 MIDI 演奏控制。<see cref="Type"/> 0–127 是控制器编号，其余见下面的常量。
/// 一条音轨的控制只能整组替换，数组建立后不再改动，撤销快照因此可以直接共用它。
/// </summary>
/// <param name="Channel">只在一条音轨含有多个 MIDI 通道时使用，-1 表示整条音轨。</param>
public readonly record struct TrackControl(double Tick, int Type, int Value, int Channel = -1)
{
    public const int BankSelect = 0, Modulation = 1, DataEntry = 6, Volume = 7, Pan = 10, Expression = 11, BankSelectFine = 32,
        DataEntryFine = 38, Reverb = 91, Chorus = 93, NonRegisteredFine = 98, NonRegistered = 99, RegisteredFine = 100, Registered = 101,
        ResetControllers = 121;
    /// <summary>中途换音色，值为 0–127。</summary>
    public const int Program = 128;
    /// <summary>弯音轮，值为 -8192–8191。</summary>
    public const int PitchBend = 129;
    /// <summary>通道触后，值为 0–127。</summary>
    public const int Pressure = 130;

    public bool IsValid => double.IsFinite(Tick) && Tick >= 0 && Type is >= 0 and <= Pressure && Channel is >= -1 and <= 15 &&
        (Type == PitchBend ? Value is >= -8192 and <= 8191 : Value is >= 0 and <= 127);

    internal static bool Same(TrackControl[] a, TrackControl[] b) => ReferenceEquals(a, b) || a.AsSpan().SequenceEqual(b);

    /// <summary>一行写完的紧凑形式：[[刻度,类型,值],…]，有通道时多一项。</summary>
    internal static string Write(TrackControl[] controls)
    {
        var text = new StringBuilder(controls.Length * 14 + 2).Append('[');
        foreach (var c in controls)
        {
            if (text.Length > 1) text.Append(',');
            text.Append('[').Append(c.Tick.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(c.Type).Append(',').Append(c.Value);
            if (c.Channel >= 0) text.Append(',').Append(c.Channel);
            text.Append(']');
        }
        return text.Append(']').ToString();
    }

    internal sealed class Converter : JsonConverter<TrackControl[]>
    {
        public override bool HandleNull => true;

        public override TrackControl[] Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return [];
            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("控制事件不是列表");
            var result = new List<TrackControl>();
            Span<double> item = stackalloc double[4];
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("控制事件格式不正确");
                int count = 0;
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    if (count == 4 || !reader.TryGetDouble(out item[count])) throw new JsonException("控制事件格式不正确");
                    count++;
                }
                if (count < 3 || item[1] != (int)item[1] || item[2] != (int)item[2] || count == 4 && item[3] != (int)item[3])
                    throw new JsonException("控制事件格式不正确");
                result.Add(new TrackControl(item[0], (int)item[1], (int)item[2], count == 4 ? (int)item[3] : -1));
            }
            return result.Count == 0 ? [] : result.ToArray();
        }

        public override void Write(Utf8JsonWriter writer, TrackControl[] value, JsonSerializerOptions options) => writer.WriteRawValue(TrackControl.Write(value), true);
    }
}
