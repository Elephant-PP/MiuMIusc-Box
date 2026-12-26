using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MusicBox.Core;

public static class ProjectFiles
{
    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        SkipValidation = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    sealed class PooledBufferWriter : IBufferWriter<byte>, IDisposable
    {
        byte[] buffer;
        int written;

        public PooledBufferWriter(int initialCapacity) => buffer = ArrayPool<byte>.Shared.Rent(initialCapacity);
        public ReadOnlySpan<byte> WrittenSpan => buffer.AsSpan(0, written);

        public void Advance(int count) => written += count;

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            Ensure(sizeHint);
            return buffer.AsMemory(written);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            Ensure(sizeHint);
            return buffer.AsSpan(written);
        }

        void Ensure(int sizeHint)
        {
            int need = Math.Max(sizeHint, 256);
            if (buffer.Length - written >= need) return;
            int nextSize = Math.Max(buffer.Length * 2, written + need);
            var next = ArrayPool<byte>.Shared.Rent(nextSize);
            buffer.AsSpan(0, written).CopyTo(next);
            ArrayPool<byte>.Shared.Return(buffer);
            buffer = next;
        }

        public void Dispose()
        {
            var b = buffer;
            buffer = [];
            if (b.Length > 0) ArrayPool<byte>.Shared.Return(b);
        }
    }

    public static string Serialize(ProjectDocument project)
    {
        Validate(project);
        int estNotes = 0;
        for (int i = 0; i < project.Tracks.Count; i++) estNotes += project.Tracks[i].Notes.Count;
        using var buffer = new PooledBufferWriter(Math.Max(1024, estNotes * 164 + 2048));
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteDocument(w, project);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    static void WriteExtra(Utf8JsonWriter w, Dictionary<string, JsonElement>? extra)
    {
        if (extra is null || extra.Count == 0) return;
        foreach (var kv in extra)
        {
            w.WritePropertyName(kv.Key);
            kv.Value.WriteTo(w);
        }
    }

    static void WriteDocument(Utf8JsonWriter w, ProjectDocument d, CancellationToken cancellationToken = default)
    {
        w.WriteStartObject();
        w.WriteString("name"u8, d.Name);
        w.WriteNumber("ppq"u8, d.Ppq);
        w.WriteNumber("format"u8, d.Format);

        w.WriteStartArray("tempoMap"u8);
        for (int i = 0; i < d.TempoMap.Count; i++)
        {
            var t = d.TempoMap[i];
            w.WriteStartObject();
            w.WriteNumber("tick"u8, t.Tick);
            w.WriteNumber("usPerQuarter"u8, t.UsPerQuarter);
            WriteExtra(w, t.Extra);
            w.WriteEndObject();
        }
        w.WriteEndArray();

        w.WriteStartArray("timeSigMap"u8);
        for (int i = 0; i < d.TimeSignatureMap.Count; i++)
        {
            var s = d.TimeSignatureMap[i];
            w.WriteStartObject();
            w.WriteNumber("tick"u8, s.Tick);
            w.WriteNumber("numerator"u8, s.Numerator);
            w.WriteNumber("denominator"u8, s.Denominator);
            WriteExtra(w, s.Extra);
            w.WriteEndObject();
        }
        w.WriteEndArray();

        w.WriteStartArray("tracks"u8);
        for (int i = 0; i < d.Tracks.Count; i++)
        {
            var tr = d.Tracks[i];
            w.WriteStartObject();
            w.WriteString("id"u8, tr.Id);
            w.WriteString("name"u8, tr.Name);
            w.WriteNumber("channel"u8, tr.Channel);
            w.WriteNumber("program"u8, tr.Program);
            w.WriteBoolean("isDrum"u8, tr.IsDrum);
            w.WriteString("color"u8, tr.Color);
            w.WriteBoolean("muted"u8, tr.Muted);
            w.WriteBoolean("soloed"u8, tr.Soloed);
            w.WriteString("voice"u8, tr.Voice);
            if (tr.PresetVoice is not null) w.WriteString("presetVoice"u8, tr.PresetVoice);
            if (tr.Controls.Length > 0)
            {
                w.WritePropertyName("controls"u8);
                w.WriteRawValue(TrackControl.Write(tr.Controls), true);
            }

            var a = tr.Action;
            w.WriteStartObject("action"u8);
            w.WriteString("preset"u8, a.Preset);
            w.WriteNumber("speed"u8, a.Speed);
            w.WriteNumber("amplitude"u8, a.Amplitude);
            w.WriteNumber("spread"u8, a.Spread);
            w.WriteNumber("size"u8, a.Size);
            w.WriteNumber("hue"u8, a.Hue);
            w.WriteBoolean("enabled"u8, a.Enabled);
            WriteExtra(w, a.Extra);
            w.WriteEndObject();

            w.WriteStartArray("notes"u8);
            var notes = tr.Notes;
            for (int n = 0; n < notes.Count; n++)
            {
                var note = notes[n];
                w.WriteStartObject();
                w.WriteString("id"u8, note.Id);
                w.WriteNumber("tick"u8, note.Tick);
                w.WriteNumber("duration"u8, note.Duration);
                w.WriteNumber("pitch"u8, note.Pitch);
                w.WriteNumber("velocity"u8, note.Velocity);
                if (note.Channel.HasValue) w.WriteNumber("channel"u8, note.Channel.Value);
                WriteExtra(w, note.Extra);
                w.WriteEndObject();
                // Utf8JsonWriter(Stream) otherwise buffers the entire score until disposal.
                if (w.BytesPending >= 32 * 1024)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    w.Flush();
                }
            }
            w.WriteEndArray();

            WriteExtra(w, tr.Extra);
            w.WriteEndObject();
        }
        w.WriteEndArray();

        if (d.GroupVoicePreset is not null) w.WriteString("groupVoicePreset"u8, d.GroupVoicePreset);
        if (d.Smpte is { } sm)
        {
            w.WriteStartObject("smpte"u8);
            w.WriteNumber("fps"u8, sm.Fps);
            w.WriteNumber("ticksPerFrame"u8, sm.TicksPerFrame);
            w.WriteNumber("ticksPerSecond"u8, sm.TicksPerSecond);
            WriteExtra(w, sm.Extra);
            w.WriteEndObject();
        }
        else w.WriteNull("smpte"u8);
        w.WriteNumber("endTick"u8, d.EndTick);
        if (d.SourceFormat is not null) w.WriteString("sourceFormat"u8, d.SourceFormat); else w.WriteNull("sourceFormat"u8);
        if (d.SourceContent is not null) w.WriteString("sourceContent"u8, d.SourceContent); else w.WriteNull("sourceContent"u8);
        WriteExtra(w, d.Extra);
        w.WriteEndObject();
    }

    public static ProjectDocument Deserialize(string text)
    {
        try
        {
            ProjectDocument? project;
            try
            {
                // 快速零 DOM 反序列化路径（绕开 JsonNode 树与 SourceGen 扩展字段回退）
                project = JsonSerializer.Deserialize<ProjectDocument>(text, Options);
            }
            catch (JsonException)
            {
                // 仅在旧版 JSON（如 SMPTE 工程携带 "ppq": null）触发 JsonException 时回退到 DOM 兼容修复路径
                var root = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("工程格式不正确");
                if (root["ppq"] is null && root["smpte"] is not null) root["ppq"] = 480;
                project = root.Deserialize<ProjectDocument>(Options);
            }
            if (project is null) throw new InvalidDataException("工程格式不正确");
            if (project.Smpte is { TicksPerSecond: <= 0 } smpte && smpte.Fps > 0 && smpte.TicksPerFrame > 0)
                smpte.TicksPerSecond = smpte.Fps * smpte.TicksPerFrame;
            if (string.IsNullOrEmpty(project.Name)) project.Name = "未命名乐曲";
            if (project.Tracks != null)
            {
                for (int i = 0; i < project.Tracks.Count; i++)
                {
                    var track = project.Tracks[i];
                    if (track == null) continue;
                    if (string.IsNullOrEmpty(track.Name)) track.Name = $"轨道 {i + 1}";
                    if (string.IsNullOrEmpty(track.Voice)) track.Voice = "gm";
                    if (string.IsNullOrEmpty(track.Color)) track.Color = "#0a84ff";
                }
            }
            Validate(project);
            return project;
        }
        catch (JsonException ex) { throw new InvalidDataException("工程 JSON 无法解析", ex); }
    }

    public static async Task<ProjectDocument> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        string baseName = Path.GetFileNameWithoutExtension(path);
        if (extension == ".nbs")
            return ScoreFormats.ReadNbs(await File.ReadAllBytesAsync(path, cancellationToken), baseName);
        if (extension == ".mxl")
            return ScoreFormats.ReadMusicXmlBytes(await File.ReadAllBytesAsync(path, cancellationToken), baseName);

        var text = await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken);
        if (extension == ".mbx") return ReadMbx(text);
        if (extension is ".json" or ".mbxnext") return Deserialize(text);
        if (extension is ".musicxml" or ".xml") return ScoreFormats.ReadMusicXml(text, baseName);
        if (extension is ".abc" or ".txt" or ".mms")
        {
            string trimmed = text.TrimStart();
            if (trimmed.StartsWith('{')) return Deserialize(text);
            if (trimmed.StartsWith('<')) return ScoreFormats.ReadMusicXml(text, baseName);
            if (trimmed.StartsWith("musicbox", StringComparison.OrdinalIgnoreCase)) return ReadMbx(text);
            return ScoreFormats.ReadAbcOrText(text, baseName);
        }
        // A renamed project can still be imported and saved separately as .mbxnext.
        if (text.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal)) return Deserialize(text);
        throw new InvalidDataException("不支持的工程格式");
    }

    public static Task SaveAsync(ProjectDocument project, string path, CancellationToken cancellationToken = default)
    {
        if (!Path.GetExtension(path).Equals(".mbxnext", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请使用 .mbxnext 保存新工程，原始工程不会被覆盖");
        return SaveTextAsync(Serialize(project), path, cancellationToken);
    }

    // Called on the save worker. The immutable snapshot has already been validated
    // at capture time. Stream its UTF-8 directly without a second UTF-16 score.
    public static Task SaveSnapshotAsync(ProjectSnapshot snapshot, string path, CancellationToken cancellationToken = default) =>
        SaveAtomicallyAsync(path, cancellationToken, async temporary =>
        {
            var document = snapshot.ToDocument();
            cancellationToken.ThrowIfCancellationRequested();
            await using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await using var writer = new Utf8JsonWriter(stream, WriterOptions);
            WriteDocument(writer, document, cancellationToken);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        });

    public static Task SaveTextAsync(string text, string path, CancellationToken cancellationToken = default) =>
        SaveAtomicallyAsync(path, cancellationToken,
            temporary => File.WriteAllTextAsync(temporary, text, new UTF8Encoding(false), cancellationToken));

    static async Task SaveAtomicallyAsync(string path, CancellationToken cancellationToken, Func<string, Task> writeTemporary)
    {
        if (!Path.GetExtension(path).Equals(".mbxnext", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请使用 .mbxnext 保存新工程，原始工程不会被覆盖");
        cancellationToken.ThrowIfCancellationRequested();
        var target = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(target)!;
        var temporary = Path.Combine(directory, ".musicbox-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await writeTemporary(temporary).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(target)) File.Replace(temporary, target, null);
            else File.Move(temporary, target);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static void Validate(ProjectDocument project)
    {
        if (project is null || project.Ppq <= 0 || project.Ppq > 32767 || project.Tracks is null || project.Tracks.Count == 0)
            throw new InvalidDataException("工程缺少有效的时间基准或轨道");
        if (!FiniteNonNegative(project.EndTick)) throw new InvalidDataException("工程的结束位置无效");
        if (project.TempoMap is null || project.TimeSignatureMap is null)
            throw new InvalidDataException("工程包含无效的时间线或轨道");
        for (int i = 0; i < project.TempoMap.Count; i++)
        {
            var entry = project.TempoMap[i];
            if (entry is null || !FiniteNonNegative(entry.Tick) || entry.UsPerQuarter <= 0)
                throw new InvalidDataException("工程的速度或拍号无效");
        }
        for (int i = 0; i < project.TimeSignatureMap.Count; i++)
        {
            var entry = project.TimeSignatureMap[i];
            if (entry is null || !FiniteNonNegative(entry.Tick) || entry.Numerator <= 0 || entry.Denominator <= 0)
                throw new InvalidDataException("工程的速度或拍号无效");
        }
        if (project.Smpte is { } smpte && (!double.IsFinite(smpte.TicksPerSecond) || smpte.TicksPerSecond <= 0))
            throw new InvalidDataException("SMPTE 时间基准无效");
        for (int t = 0; t < project.Tracks.Count; t++)
        {
            var track = project.Tracks[t];
            if (track is null) throw new InvalidDataException("工程包含无效的时间线或轨道");
            if (track.Notes is null || track.Action is null || track.Channel is < 0 or > 15 || track.Program is < 0 or > 127)
                throw new InvalidDataException("工程包含无效的轨道");
            if (track.Controls is null || Array.Exists(track.Controls, control => !control.IsValid))
                throw new InvalidDataException("工程包含无效的演奏控制");
            var notes = track.Notes;
            for (int n = 0; n < notes.Count; n++)
            {
                var note = notes[n];
                if (note is null || !FiniteNonNegative(note.Tick) || !double.IsFinite(note.Duration) || note.Duration <= 0 || !double.IsFinite(note.Tick + note.Duration) ||
                    note.Pitch is < 0 or > 127 || note.Velocity is < 1 or > 127 || note.Channel is < 0 or > 15)
                    throw new InvalidDataException("工程包含无效的音符");
            }
        }
    }

    static bool FiniteNonNegative(double value) => double.IsFinite(value) && value >= 0;

    static ProjectDocument ReadMbx(string text)
    {
        var lines = text.Split('\n');
        bool legacy = true;
        double bpm = 120;
        int numerator = 4, denominator = 4;
        var project = new ProjectDocument { Name = "未命名", SourceFormat = "mbx", SourceContent = text };
        ProjectTrack? track = null;
        var pendingNotes = new List<(ProjectTrack Track, ProjectNote Note, double Start, double Length)>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (parts[0])
            {
                case "musicbox":
                    legacy = parts.Length < 2 || parts[1] != "2";
                    break;
                case "name" when parts.Length > 1:
                    project.Name = Unescape(parts[1], legacy);
                    break;
                case "bpm" when parts.Length > 1:
                    bpm = ParseDouble(parts[1]);
                    if (bpm is < 20 or > 400) throw new InvalidDataException("工程 BPM 无效");
                    break;
                case "bar" when parts.Length > 1:
                    numerator = ParseInt(parts[1]);
                    break;
                case "beat" when parts.Length > 1:
                    denominator = ParseInt(parts[1]);
                    break;
                case "track":
                    if (parts.Length < 5) throw new InvalidDataException("轨道信息不完整");
                    track = new ProjectTrack
                    {
                        Name = Unescape(parts[1], legacy), Program = ParseInt(parts[2]), Channel = ParseInt(parts[3]),
                        IsDrum = parts[4] == "1", Muted = parts.Length > 5 && parts[5].StartsWith('1'),
                        Soloed = parts.Length > 5 && parts[5].Length > 1 && parts[5][1] == '1'
                    };
                    foreach (var token in parts.Skip(5))
                    {
                        int separator = token.IndexOf('=');
                        if (separator <= 0) continue;
                        var key = token[..separator];
                        var value = token[(separator + 1)..];
                        if (key == "voice") track.Voice = Unescape(value, false);
                        else if (key == "preset") track.Action.Preset = Unescape(value, false);
                        else if (key == "color" && uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var color))
                            track.Color = $"#{color:X8}";
                    }
                    project.Tracks.Add(track);
                    break;
                case "note":
                    if (track is null || parts.Length < 5) throw new InvalidDataException("音符信息不完整");
                    var note = new ProjectNote { Pitch = ParseInt(parts[1]), Velocity = ParseInt(parts[2]) };
                    pendingNotes.Add((track, note, ParseDouble(parts[3]), ParseDouble(parts[4])));
                    break;
            }
        }
        var tempo = (int)Math.Round(60_000_000d / bpm);
        project.TempoMap = [new TempoChange { UsPerQuarter = tempo }];
        project.TimeSignatureMap = [new TimeSignatureChange { Numerator = numerator, Denominator = denominator }];
        foreach (var item in pendingNotes)
        {
            item.Note.Tick = item.Start * 1_000_000d * project.Ppq / tempo;
            item.Note.Duration = item.Length * 1_000_000d * project.Ppq / tempo;
            item.Track.Notes.Add(item.Note);
            project.EndTick = Math.Max(project.EndTick, item.Note.Tick + item.Note.Duration);
        }
        Validate(project);
        return project;
    }

    static string Unescape(string value, bool legacy)
    {
        var decoded = Uri.UnescapeDataString(value);
        return legacy ? decoded.Replace('_', ' ') : decoded;
    }

    static int ParseInt(string value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
        ? parsed : throw new InvalidDataException("工程整数无效");

    static double ParseDouble(string value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)
        ? parsed : throw new InvalidDataException("工程数字无效");
}
