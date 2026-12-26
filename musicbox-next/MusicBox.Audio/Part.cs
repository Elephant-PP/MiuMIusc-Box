using MusicBox.Core;

namespace MusicBox.Audio;

/// <summary>
/// 一条音轨（或音轨里的一个 MIDI 通道）此刻的演奏状态：音色、音量、表情、声像、弯音、混响等。
/// 音量、声像和弯音在约 6 毫秒内平滑过渡，控制值跳变时不会有杂音。
/// </summary>
internal sealed class Part
{
    public const float Smoothing = .2f; // 每 64 帧靠近目标的比例

    /// <summary>GS 对单个鼓件的调整。</summary>
    public struct DrumEdit { public float Pitch, Level, Pan, Reverb; }

    public readonly int Track, Channel;
    public readonly string Voice;
    public readonly bool Drum;
    /// <summary>乐曲开始时的音色号，途中可能被换音色事件改变。</summary>
    public readonly int StartProgram;
    /// <summary>乐曲没有指定声像、混响时采用的位置和空间感。</summary>
    public float Seat, Room;
    /// <summary>乐曲里是否真的写了声像、混响；全部停在默认值的视为没有写。</summary>
    public bool Panned, Roomed;
    public Tone? Tone;
    /// <summary>按琴键高低左右展开的幅度，只用于单声道录音。</summary>
    public readonly float Spread;

    public int Program, Bank;
    /// <summary>影响正在发声的声部的控制每变一次加一。</summary>
    public int Version;
    /// <summary>此刻使用的音区，由 <see cref="SampleBank.Resolve"/> 维护。</summary>
    public Region[]? Regions;
    public int RegionsVersion = -1;
    public DrumEdit[]? Drums;

    public float Gain { get; private set; }
    public float Pan { get; private set; }
    /// <summary>弯音，半音。</summary>
    public float Bend { get; private set; }
    public float Reverb { get; private set; }
    public float Chorus { get; private set; }

    private readonly int[] controls = new int[128];
    private int pressure, bend, parameter;
    private float bendRange, tune;

    public Part(int track, int channel, string voice, int program, bool drum)
    {
        (Track, Channel, Voice, StartProgram, Drum) = (track, channel, voice, program, drum);
        Spread = drum ? 0 : program is < 16 or 46 ? .3f : .08f;
        Reset();
    }

    /// <summary>同一声部的新副本，回到乐曲开始时的状态。</summary>
    public Part Copy() => new(Track, Channel, Voice, StartProgram, Drum) { Seat = Seat, Room = Room, Panned = Panned, Roomed = Roomed };

    public void Reset()
    {
        Array.Clear(controls);
        controls[TrackControl.Volume] = 100;
        controls[TrackControl.Pan] = 64;
        controls[TrackControl.Reverb] = 40;
        for (int i = 71; i <= 78; i++) controls[i] = 64;
        ResetPlaying();
        (Program, Bank, bendRange, tune, Drums, RegionsVersion) = (StartProgram, 0, 2, 0, null, -1);
        Version++;
    }

    // CC121 只复位演奏中的控制，音量、声像、音色和混响保持不变
    private void ResetPlaying()
    {
        controls[TrackControl.Modulation] = 0;
        controls[TrackControl.Expression] = 127;
        (pressure, bend, parameter) = (0, 0, -1);
    }

    public void Apply(int type, int value)
    {
        switch (type)
        {
            case TrackControl.Program: Program = value; RegionsVersion = -1; return;
            case TrackControl.BankSelect: Bank = value; RegionsVersion = -1; return;
            case TrackControl.PitchBend: bend = value; return;
            case TrackControl.Pressure: pressure = value; Version++; return;
            case TrackControl.ResetControllers: ResetPlaying(); Version++; return;
            case TrackControl.Registered: parameter = value << 7 | (parameter < 0 ? 0 : parameter & 127); return;
            case TrackControl.RegisteredFine: parameter = parameter < 0 || parameter >= 0x10000 ? value : parameter & ~127 | value; return;
            case TrackControl.NonRegistered: parameter = 0x10000 | value << 7 | (parameter < 0x10000 ? 0 : parameter & 127); return;
            case TrackControl.NonRegisteredFine: parameter = 0x10000 | (parameter < 0x10000 ? 0 : parameter & 0x3f80) | value; return;
            case TrackControl.DataEntry: Enter(value); return;
            case < 0 or > 127: return;
        }
        controls[type] = value;
        if (type is not (TrackControl.Volume or TrackControl.Pan or TrackControl.Expression or TrackControl.Reverb or TrackControl.Chorus)) Version++;
    }

    private void Enter(int value)
    {
        switch (parameter)
        {
            case 0: bendRange = Math.Min(value, 48); return;
            case 1: tune = (value - 64) / 64f; return;      // 微调，±1 半音
            case 2: tune = Math.Clamp(value - 64, -24, 24); return; // 移调
            // GS：颤音速率、深度、延迟，滤波与包络，相当于 GM2 的 CC 71–78
            case 0x10088: controls[76] = value; break;
            case 0x10089: controls[77] = value; break;
            case 0x1008a: controls[78] = value; break;
            case 0x100a0: controls[74] = value; break;
            case 0x100a1: controls[71] = value; break;
            case 0x100e3: controls[73] = value; break;
            case 0x100e4: controls[75] = value; break;
            case 0x100e6: controls[72] = value; break;
            default:
                int key = parameter & 127;
                switch (parameter >> 7)
                {
                    case 0x218: Edit(key).Pitch = value - 64; break;
                    case 0x21a: Edit(key).Level = value / 100f * (value / 100f); break;
                    case 0x21c: Edit(key).Pan = value == 0 ? 0 : (value - 64) / 64f; break;
                    case 0x21d: Edit(key).Reverb = value / 127f; break;
                }
                return;
        }
        Version++;
    }

    private ref DrumEdit Edit(int key)
    {
        if (Drums == null)
        {
            Drums = new DrumEdit[128];
            for (int i = 0; i < 128; i++) Drums[i] = new DrumEdit { Level = 1, Pan = float.NaN, Reverb = 1 };
        }
        return ref Drums[key];
    }

    /// <summary>GM2 的音色微调：71 共振、72 释音、73 起音、74 明亮度、75 衰减、76–78 颤音。中间值返回 0。</summary>
    public float Shape(int control) => controls[control] - 64;

    /// <summary>调制规则的输入，0–1。</summary>
    public float Source(int index, bool controller) => controller ? controls[index] / 127f : index switch
    {
        13 => pressure / 127f,
        16 => bendRange / 127f,
        0 => 1,
        _ => 0
    };

    private float TargetGain => Square(controls[TrackControl.Volume] / 127f) * Square(controls[TrackControl.Expression] / 127f);
    private float TargetPan => Panned ? Math.Clamp((controls[TrackControl.Pan] - 64) / 63f, -1, 1) : Seat;
    private float TargetReverb => Roomed ? Math.Max(controls[TrackControl.Reverb] / 127f, Room * .25f) : Room;
    private static float Square(float x) => x * x;

    /// <summary>直接采用当前控制值。没有声部在响时使用，避免第一个音从旧音量滑过来。</summary>
    public void Snap() => (Gain, Pan, Bend, Reverb, Chorus) = (TargetGain, TargetPan, TargetBend, TargetReverb, controls[TrackControl.Chorus] / 127f);

    private float TargetBend => bend / 8192f * bendRange + tune;

    public void Advance()
    {
        Gain += (TargetGain - Gain) * Smoothing;
        Pan += (TargetPan - Pan) * Smoothing;
        Bend += (TargetBend - Bend) * Smoothing;
        if (Math.Abs(TargetBend - Bend) < 1e-4f) Bend = TargetBend;
        Reverb += (TargetReverb - Reverb) * Smoothing;
        Chorus += (controls[TrackControl.Chorus] / 127f - Chorus) * Smoothing;
    }
}
