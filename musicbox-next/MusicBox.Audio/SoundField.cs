using MusicBox.Core;

namespace MusicBox.Audio;

/// <summary>
/// 每个声部在左右声场里的位置，-1 是最左，1 是最右。混音器按它发声，舞台按它排座，所以看到的和听到的一致。
/// 位置只取决于乐谱和音色。静音或独奏不会让其他声部换位置。
/// </summary>
public sealed class SoundField
{
    private readonly record struct Place(float Seat, double[] Ticks, float[] Pans);

    // 每条音轨 17 格：第 0 格是音轨本身，之后是音轨内的 16 个 MIDI 通道，没有用到的留空
    private readonly Place?[][] places;

    /// <summary>乐谱里是否真的写了声像。全部停在中间的视为没有写，改用乐器习惯的位置。</summary>
    public bool Written { get; }

    public SoundField(ProjectDocument project)
    {
        var tracks = project.Tracks;
        places = new Place?[tracks.Count][];
        var parts = new List<(int Track, int Channel, float Habit, bool Drum, bool Low)>(tracks.Count);
        for (int t = 0; t < tracks.Count; t++)
        {
            var track = tracks[t];
            places[t] = new Place?[17];
            int channels = 0;
            foreach (var note in track.Notes) if (note.Channel is >= 0 and <= 15 and var channel) channels |= 1 << channel;
            for (int channel = -1; channel < 16; channel++)
            {
                if (channel >= 0 && (channels & 1 << channel) == 0) continue;
                var (drum, voice) = Mixer.ResolveNoteVoice(track, channel < 0 ? null : channel);
                parts.Add((t, channel, Mixer.SeatFor(voice, track.Program, drum), drum, drum || Mixer.IsBass(voice, track.Program)));
                foreach (var control in track.Controls)
                    if (control is { Type: TrackControl.Pan, Value: not 64 } && Applies(control, track, channel)) Written = true;
            }
        }
        for (int i = 0; i < parts.Count; i++)
        {
            var (t, channel, habit, drum, low) = parts[i];
            // 低音、鼓和主奏居中，其余按乐器习惯的位置分开，同类乐器错开
            int same = 0, before = 0;
            for (int k = 0; k < parts.Count; k++)
                if (parts[k].Track != t && !parts[k].Drum && parts[k].Habit == habit) { same++; if (k < i) before++; }
            float apart = same == 0 || low ? 0 : (before / (float)same - .5f) * .5f;
            float seat = parts.Count == 1 ? 0 : Math.Clamp(habit * .62f + apart, -.7f, .7f);
            var controls = Written ? tracks[t].Controls.Where(c => c.Type == TrackControl.Pan && Applies(c, tracks[t], channel)).OrderBy(c => c.Tick).ToArray() : [];
            places[t][channel + 1] = new Place(seat, Array.ConvertAll(controls, c => c.Tick), Array.ConvertAll(controls, c => Side(c.Value)));
        }
    }

    /// <summary>音轨上的一个控制是否作用于其中的某个通道，-1 表示音轨本身。</summary>
    internal static bool Applies(in TrackControl control, ProjectTrack track, int channel) =>
        control.Channel < 0 || control.Channel == channel || channel < 0 && control.Channel == track.Channel;

    /// <summary>CC10 的值换算成位置。</summary>
    internal static float Side(int value) => Math.Clamp((value - 64) / 63f, -1, 1);

    private Place Find(int track, int? channel) => places[track][channel is >= 0 and <= 15 and var c ? c + 1 : 0] ?? places[track][0]!.Value;

    /// <summary>乐曲没有写声像时采用的位置。</summary>
    internal float SeatOf(int track, int channel) => Find(track, channel < 0 ? null : channel).Seat;

    /// <summary>一个声部在某一时刻的位置。</summary>
    /// <param name="channel">音符自带的通道，跟随音轨时为空。</param>
    public float At(int track, int? channel, double tick)
    {
        if ((uint)track >= (uint)places.Length) return 0;
        var place = Find(track, channel);
        if (!Written) return place.Seat;
        int low = 0, high = place.Ticks.Length;
        while (low < high) { int middle = (low + high) / 2; if (place.Ticks[middle] <= tick) low = middle + 1; else high = middle; }
        return low == 0 ? 0 : place.Pans[low - 1];
    }
}
