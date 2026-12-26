using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace MusicBox.Core;

/// <summary>
/// 扩展多格式乐谱解析器：
/// 支持 Minecraft Note Block Studio (.nbs, v0–v5)、MusicXML (.musicxml / .xml / .mxl)、ABC 记谱法 (.abc) 与简谱/音名文本 (.txt / .mms)。
/// </summary>
public static class ScoreFormats
{
    static readonly string[] NbsInstrumentVoices =
    [
        "nbs:harp",              // 0: Harp
        "nbs:dbass",             // 1: Double Bass
        "nbs:bdrum",             // 2: Bass Drum
        "nbs:sdrum",             // 3: Snare Drum
        "nbs:click",             // 4: Click
        "nbs:guitar",            // 5: Guitar
        "nbs:flute",             // 6: Flute
        "nbs:bell",              // 7: Bell
        "nbs:icechime",          // 8: Chime
        "nbs:xylobone",          // 9: Xylophone
        "nbs:iron_xylophone",    // 10: Iron Xylophone
        "nbs:cow_bell",          // 11: Cow Bell
        "nbs:didgeridoo",        // 12: Didgeridoo
        "nbs:bit",               // 13: Bit
        "nbs:banjo",             // 14: Banjo
        "nbs:pling"              // 15: Pling
    ];

    static readonly string[] NbsInstrumentNames =
    [
        "MC 竖琴", "MC 贝斯", "MC 底鼓", "MC 军鼓", "MC 点击", "MC 吉他", "MC 长笛", "MC 铃铛",
        "MC 冰晶", "MC 骨木琴", "MC 铁木琴", "MC 牛铃", "MC 迪吉里杜管", "MC 方波", "MC 班卓琴", "MC 电钢"
    ];

    /// <summary>解析 Minecraft Note Block Studio (.nbs) 经典版 (v0) 与 OpenNBS 新版 (v1–v5)。</summary>
    public static ProjectDocument ReadNbs(byte[] bytes, string? fallbackName = null)
    {
        using var ms = new MemoryStream(bytes);
        using var br = new BinaryReader(ms, Encoding.UTF8);

        string ReadNbsString()
        {
            int len = br.ReadInt32();
            if (len < 0 || len > 65536 || ms.Position + len > ms.Length)
                throw new InvalidDataException("NBS 字符串长度超出范围");
            byte[] strBytes = br.ReadBytes(len);
            return Encoding.UTF8.GetString(strBytes);
        }

        if (bytes.Length < 20) throw new InvalidDataException("NBS 文件过短");
        ushort firstShort = br.ReadUInt16();
        int version = 0;
        int vanillaInstCount = 16;
        if (firstShort == 0)
        {
            version = br.ReadByte();
            if (version is < 1 or > 5) throw new InvalidDataException($"不支持的 NBS 版本: {version}");
            vanillaInstCount = br.ReadByte();
            if (version >= 3) _ = br.ReadUInt16(); // song length
        }

        int layerCount = br.ReadUInt16();
        string songName = ReadNbsString();
        _ = ReadNbsString(); // author
        _ = ReadNbsString(); // original author
        _ = ReadNbsString(); // description
        ushort tempoHundredths = br.ReadUInt16(); // ticks per second * 100
        _ = br.ReadByte();   // auto-saving
        _ = br.ReadByte();   // auto-saving duration
        int timeSig = Math.Clamp((int)br.ReadByte(), 2, 8);
        _ = br.ReadInt32();  // minutes spent
        _ = br.ReadInt32();  // left clicks
        _ = br.ReadInt32();  // right clicks
        _ = br.ReadInt32();  // note blocks added
        _ = br.ReadInt32();  // note blocks removed
        _ = ReadNbsString(); // MIDI/schematic file name
        if (version >= 4)
        {
            _ = br.ReadByte();   // loop on/off
            _ = br.ReadByte();   // max loop count
            _ = br.ReadUInt16(); // loop start tick
        }

        double tps = Math.Clamp(tempoHundredths / 100.0, 1.0, 80.0);
        // 在 NBS 中通常 4 个 NBS tick = 1 拍 (1 quarter note)
        double bpm = Math.Clamp(tps * 15.0, 24.0, 300.0);
        int ppq = 480;
        int stepTicks = ppq / 4; // 1 NBS tick = 1/16 note (120 ticks)

        var tracksByInst = new Dictionary<int, ProjectTrack>();
        int currentTick = -1;
        while (ms.Position + 2 <= ms.Length)
        {
            ushort jumpTicks = br.ReadUInt16();
            if (jumpTicks == 0) break;
            currentTick += jumpTicks;
            int currentLayer = -1;
            while (ms.Position + 2 <= ms.Length)
            {
                ushort jumpLayers = br.ReadUInt16();
                if (jumpLayers == 0) break;
                currentLayer += jumpLayers;
                if (ms.Position + 2 > ms.Length) break;
                byte inst = br.ReadByte();
                byte key = br.ReadByte();
                byte vel = 100;
                if (version >= 4 && ms.Position + 4 <= ms.Length)
                {
                    vel = br.ReadByte();
                    _ = br.ReadByte();  // panning
                    _ = br.ReadInt16(); // fine pitch
                }
                int mappedInst = inst < NbsInstrumentVoices.Length ? inst : inst % NbsInstrumentVoices.Length;
                if (!tracksByInst.TryGetValue(mappedInst, out var track))
                {
                    bool isDrum = mappedInst is 2 or 3 or 4;
                    track = new ProjectTrack
                    {
                        Name = NbsInstrumentNames[mappedInst],
                        Voice = NbsInstrumentVoices[mappedInst],
                        Channel = isDrum ? 9 : tracksByInst.Count % 8,
                        IsDrum = isDrum,
                        Color = TrackPalette.At(tracksByInst.Count)
                    };
                    tracksByInst[mappedInst] = track;
                }
                // NBS Key 33..57 对应 F#3..F#5 (MIDI 54..78)，即 midiPitch = key + 21
                int midiPitch = Math.Clamp(key + 21, 0, 127);
                track.Notes.Add(new ProjectNote
                {
                    Tick = currentTick * stepTicks,
                    Duration = stepTicks,
                    Pitch = midiPitch,
                    Velocity = Math.Clamp((int)vel, 1, 127)
                });
            }
        }

        var doc = new ProjectDocument
        {
            Name = string.IsNullOrWhiteSpace(songName) ? (fallbackName ?? "NBS 音符盒工程") : songName.Trim(),
            Ppq = ppq,
            TempoMap = [new TempoChange { Tick = 0, UsPerQuarter = (int)Math.Round(60_000_000.0 / bpm) }],
            TimeSignatureMap = [new TimeSignatureChange { Tick = 0, Numerator = timeSig, Denominator = 4 }],
            Tracks = tracksByInst.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList()
        };
        if (doc.Tracks.Count == 0) doc.Tracks.Add(new ProjectTrack { Name = "MC 竖琴", Voice = "nbs:harp" });
        doc.EndTick = doc.Tracks.SelectMany(t => t.Notes).Select(n => n.Tick + n.Duration).DefaultIfEmpty(ppq * 4).Max();
        ProjectFiles.Validate(doc);
        return doc;
    }

    /// <summary>解析压缩 MusicXML (.mxl) 或标准 MusicXML (.musicxml / .xml)。</summary>
    public static ProjectDocument ReadMusicXmlBytes(byte[] bytes, string? fallbackName = null)
    {
        // .mxl 为 ZIP 压缩包
        if (bytes.Length >= 4 && bytes[0] == 'P' && bytes[1] == 'K')
        {
            using var ms = new MemoryStream(bytes);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            var entry = zip.Entries.FirstOrDefault(e =>
                (e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || e.FullName.EndsWith(".musicxml", StringComparison.OrdinalIgnoreCase))
                && !e.FullName.Contains("META-INF", StringComparison.OrdinalIgnoreCase));
            if (entry == null) throw new InvalidDataException("MXL 压缩包内未找到 MusicXML 乐谱文件");
            using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
            return ReadMusicXml(sr.ReadToEnd(), fallbackName);
        }
        return ReadMusicXml(Encoding.UTF8.GetString(bytes), fallbackName);
    }

    public static ProjectDocument ReadMusicXml(string xmlText, string? fallbackName = null)
    {
        var xdoc = XDocument.Parse(xmlText);
        var root = xdoc.Root ?? throw new InvalidDataException("无效的 XML 文件");
        int ppq = 480;
        string title = root.Descendants().FirstOrDefault(e => e.Name.LocalName is "work-title" or "movement-title")?.Value?.Trim()
                       ?? fallbackName ?? "MusicXML 乐谱";

        double bpm = 120;
        var soundEl = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "sound" && e.Attribute("tempo") != null);
        if (soundEl != null && double.TryParse(soundEl.Attribute("tempo")!.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedBpm))
            bpm = Math.Clamp(parsedBpm, 24, 300);

        int num = 4, den = 4;
        var timeEl = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "time");
        if (timeEl != null)
        {
            int.TryParse(timeEl.Elements().FirstOrDefault(e => e.Name.LocalName == "beats")?.Value, out num);
            int.TryParse(timeEl.Elements().FirstOrDefault(e => e.Name.LocalName == "beat-type")?.Value, out den);
            if (num <= 0) num = 4;
            if (den <= 0) den = 4;
        }

        var partNames = new Dictionary<string, string>();
        foreach (var sp in root.Descendants().Where(e => e.Name.LocalName == "score-part"))
        {
            string? id = sp.Attribute("id")?.Value;
            string? pn = sp.Elements().FirstOrDefault(e => e.Name.LocalName == "part-name")?.Value?.Trim();
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(pn)) partNames[id] = pn;
        }

        var tracks = new List<ProjectTrack>();
        foreach (var part in root.Descendants().Where(e => e.Name.LocalName == "part"))
        {
            string partId = part.Attribute("id")?.Value ?? "";
            string trackName = partNames.TryGetValue(partId, out var pn) ? pn : $"声部 {tracks.Count + 1}";
            var track = new ProjectTrack
            {
                Name = trackName,
                Color = TrackPalette.At(tracks.Count),
                Channel = tracks.Count % 8
            };

            int divisions = 1;
            double cursorTick = 0;
            double lastNoteStartTick = 0;

            foreach (var measure in part.Elements().Where(e => e.Name.LocalName == "measure"))
            {
                foreach (var el in measure.Elements())
                {
                    string ln = el.Name.LocalName;
                    if (ln == "attributes")
                    {
                        var divEl = el.Elements().FirstOrDefault(x => x.Name.LocalName == "divisions");
                        if (divEl != null && int.TryParse(divEl.Value, out int d) && d > 0) divisions = d;
                    }
                    else if (ln == "backup")
                    {
                        if (double.TryParse(el.Elements().FirstOrDefault(x => x.Name.LocalName == "duration")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double bDur))
                            cursorTick = Math.Max(0, cursorTick - bDur * ppq / divisions);
                    }
                    else if (ln == "forward")
                    {
                        if (double.TryParse(el.Elements().FirstOrDefault(x => x.Name.LocalName == "duration")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double fDur))
                            cursorTick += fDur * ppq / divisions;
                    }
                    else if (ln == "note")
                    {
                        bool isRest = el.Elements().Any(x => x.Name.LocalName == "rest");
                        bool isChord = el.Elements().Any(x => x.Name.LocalName == "chord");
                        double durDiv = 1;
                        var durEl = el.Elements().FirstOrDefault(x => x.Name.LocalName == "duration");
                        if (durEl != null) double.TryParse(durEl.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out durDiv);
                        double durTicks = Math.Max(30, durDiv * ppq / Math.Max(1, divisions));
                        double startTick = isChord ? lastNoteStartTick : cursorTick;

                        if (!isRest)
                        {
                            var pitchEl = el.Elements().FirstOrDefault(x => x.Name.LocalName == "pitch");
                            if (pitchEl != null)
                            {
                                string step = pitchEl.Elements().FirstOrDefault(x => x.Name.LocalName == "step")?.Value?.Trim() ?? "C";
                                int octave = 4;
                                int.TryParse(pitchEl.Elements().FirstOrDefault(x => x.Name.LocalName == "octave")?.Value, out octave);
                                double alter = 0;
                                double.TryParse(pitchEl.Elements().FirstOrDefault(x => x.Name.LocalName == "alter")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out alter);
                                int semi = char.ToUpperInvariant(step[0]) switch
                                {
                                    'C' => 0, 'D' => 2, 'E' => 4, 'F' => 5, 'G' => 7, 'A' => 9, 'B' => 11, _ => 0
                                };
                                int midiPitch = Math.Clamp((octave + 1) * 12 + semi + (int)Math.Round(alter), 0, 127);
                                track.Notes.Add(new ProjectNote
                                {
                                    Tick = startTick,
                                    Duration = durTicks,
                                    Pitch = midiPitch,
                                    Velocity = 96
                                });
                            }
                        }

                        if (!isChord)
                        {
                            lastNoteStartTick = cursorTick;
                            cursorTick += durTicks;
                        }
                    }
                }
            }
            if (track.Notes.Count > 0) tracks.Add(track);
        }

        if (tracks.Count == 0) tracks.Add(new ProjectTrack { Name = "轨道 1" });
        var doc = new ProjectDocument
        {
            Name = title,
            Ppq = ppq,
            TempoMap = [new TempoChange { Tick = 0, UsPerQuarter = (int)Math.Round(60_000_000.0 / bpm) }],
            TimeSignatureMap = [new TimeSignatureChange { Tick = 0, Numerator = num, Denominator = den }],
            Tracks = tracks
        };
        doc.EndTick = doc.Tracks.SelectMany(t => t.Notes).Select(n => n.Tick + n.Duration).DefaultIfEmpty(ppq * 4).Max();
        ProjectFiles.Validate(doc);
        return doc;
    }

    /// <summary>解析 ABC 记谱法 (.abc) 或简谱/音名文本 (.txt / .mms)。</summary>
    public static ProjectDocument ReadAbcOrText(string text, string? fallbackName = null)
    {
        int ppq = 480;
        string title = fallbackName ?? "文本乐谱";
        double bpm = 120;
        int num = 4, den = 4;
        double unitQuarterRatio = 0.5; // 默认 L:1/8 = 半拍

        var track = new ProjectTrack { Name = "主旋律" };
        double cursorTick = 0;

        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('%') || line.StartsWith('#')) continue;

            if (line.Length > 2 && line[1] == ':')
            {
                char tag = char.ToUpperInvariant(line[0]);
                string val = line[2..].Trim();
                if (tag == 'T' && val.Length > 0) title = val;
                else if (tag == 'M' && val.Contains('/'))
                {
                    var p = val.Split('/');
                    if (int.TryParse(p[0], out int n) && int.TryParse(p[1], out int d) && n > 0 && d > 0) { num = n; den = d; }
                }
                else if (tag == 'L' && val.Contains('/'))
                {
                    var p = val.Split('/');
                    if (double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double ln) &&
                        double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double ld) && ld > 0)
                        unitQuarterRatio = (ln / ld) * 4.0;
                }
                else if (tag == 'Q')
                {
                    int eq = val.IndexOf('=');
                    string bpmStr = eq >= 0 ? val[(eq + 1)..].Trim() : val;
                    if (double.TryParse(bpmStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double qBpm))
                        bpm = Math.Clamp(qBpm, 24, 300);
                }
                continue;
            }

            int i = 0;
            while (i < line.Length)
            {
                char c = line[i];
                if (char.IsWhiteSpace(c) || c is '|' or ':' or '[' or ']') { i++; continue; }

                int accidental = 0;
                while (i < line.Length && line[i] is '^' or '_' or '=' or '#' or 'b')
                {
                    if (line[i] is '^' or '#') accidental++;
                    else if (line[i] is '_' or 'b') accidental--;
                    i++;
                }
                if (i >= line.Length) break;
                c = line[i];

                int? midiPitch = null;
                if (c is >= 'A' and <= 'G' or >= 'a' and <= 'g')
                {
                    bool lower = char.IsLower(c);
                    int semi = char.ToUpperInvariant(c) switch
                    {
                        'C' => 0, 'D' => 2, 'E' => 4, 'F' => 5, 'G' => 7, 'A' => 9, 'B' => 11, _ => 0
                    };
                    int octave = lower ? 5 : 4;
                    i++;
                    // 如果紧跟数字且形如 C4 / D5 音名记谱
                    if (!lower && i < line.Length && line[i] is >= '2' and <= '7' && (i + 1 >= line.Length || char.IsWhiteSpace(line[i + 1])))
                    {
                        octave = line[i] - '0';
                        i++;
                    }
                    else
                    {
                        while (i < line.Length && line[i] is '\'' or ',')
                        {
                            if (line[i] == '\'') octave++; else octave--;
                            i++;
                        }
                    }
                    midiPitch = Math.Clamp((octave + 1) * 12 + semi + accidental, 0, 127);
                }
                else if (c is >= '1' and <= '7')
                {
                    // 数字简谱 1..7 -> C4..B4
                    int[] jianpuSemis = [0, 0, 2, 4, 5, 7, 9, 11];
                    int deg = c - '0';
                    int octave = 4;
                    i++;
                    while (i < line.Length && line[i] is '\'' or ',')
                    {
                        if (line[i] == '\'') octave++; else octave--;
                        i++;
                    }
                    midiPitch = Math.Clamp((octave + 1) * 12 + jianpuSemis[deg] + accidental, 0, 127);
                }
                else if (c is 'z' or 'Z' or '0' or '-')
                {
                    i++;
                    if (c == '-' && track.Notes.Count > 0)
                    {
                        double ext = ppq * unitQuarterRatio;
                        track.Notes[^1].Duration += ext;
                        cursorTick += ext;
                        continue;
                    }
                }
                else
                {
                    i++;
                    continue;
                }

                // 解析音符后的时值倍数或除数 (如 A2, A/2, A3/2)
                double mult = 1.0;
                int numStart = i;
                while (i < line.Length && char.IsDigit(line[i])) i++;
                if (i > numStart && double.TryParse(line[numStart..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double m1) && m1 > 0)
                    mult = m1;
                if (i < line.Length && line[i] == '/')
                {
                    i++;
                    int denStart = i;
                    while (i < line.Length && char.IsDigit(line[i])) i++;
                    double div = 2.0;
                    if (i > denStart && double.TryParse(line[denStart..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double d1) && d1 > 0)
                        div = d1;
                    mult /= div;
                }

                double durTicks = Math.Max(30, ppq * unitQuarterRatio * mult);
                if (midiPitch.HasValue)
                {
                    track.Notes.Add(new ProjectNote
                    {
                        Tick = cursorTick,
                        Duration = durTicks,
                        Pitch = midiPitch.Value,
                        Velocity = 96
                    });
                }
                cursorTick += durTicks;
            }
        }

        var doc = new ProjectDocument
        {
            Name = title,
            Ppq = ppq,
            TempoMap = [new TempoChange { Tick = 0, UsPerQuarter = (int)Math.Round(60_000_000.0 / bpm) }],
            TimeSignatureMap = [new TimeSignatureChange { Tick = 0, Numerator = num, Denominator = den }],
            Tracks = [track]
        };
        doc.EndTick = track.Notes.Select(n => n.Tick + n.Duration).DefaultIfEmpty(ppq * 4).Max();
        ProjectFiles.Validate(doc);
        return doc;
    }

    /// <summary>将工程导出为 OpenNBS v4 (.nbs) 格式。</summary>
    public static byte[] WriteNbs(ProjectDocument doc)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8);

        void WriteNbsString(string s)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(s ?? "");
            bw.Write(bytes.Length);
            bw.Write(bytes);
        }

        double stepTicks = Math.Max(1.0, doc.Ppq / 4.0);
        var cells = new SortedDictionary<int, List<(int Layer, byte Inst, byte Key, byte Vel)>>();
        int layerIdx = 0;

        foreach (var track in doc.Tracks)
        {
            if (track.Notes.Count == 0) continue;
            byte inst = ResolveNbsInstrument(track.Voice, track.Program, track.IsDrum || track.Channel == 9);
            foreach (var note in track.Notes)
            {
                int nbsTick = Math.Max(0, (int)Math.Round(note.Tick / stepTicks));
                byte nbsKey = (byte)Math.Clamp(note.Pitch - 21, 0, 87);
                byte nbsVel = (byte)Math.Clamp(note.Velocity, 1, 100);
                if (!cells.TryGetValue(nbsTick, out var list))
                {
                    list = [];
                    cells[nbsTick] = list;
                }
                list.Add((layerIdx, inst, nbsKey, nbsVel));
            }
            layerIdx++;
        }

        int totalLayers = Math.Max(1, layerIdx);
        ushort songLength = (ushort)Math.Clamp(cells.Count == 0 ? 0 : cells.Keys.Max(), 0, ushort.MaxValue);
        int bpm = doc.TempoMap.Count == 0 ? 120 : (int)Math.Clamp(Math.Round(60_000_000.0 / Math.Max(1, doc.TempoMap[0].UsPerQuarter)), 24, 300);
        ushort tpsHundredths = (ushort)Math.Clamp((int)Math.Round(bpm / 15.0 * 100.0), 100, 8000);
        byte timeSig = (byte)Math.Clamp(doc.TimeSignatureMap.FirstOrDefault()?.Numerator ?? 4, 2, 8);

        bw.Write((ushort)0);       // New NBS indicator
        bw.Write((byte)4);         // NBS Version 4
        bw.Write((byte)16);        // Vanilla instrument count
        bw.Write(songLength);      // Song length
        bw.Write((ushort)totalLayers);
        WriteNbsString(doc.Name);
        WriteNbsString("MusicBox");
        WriteNbsString("");
        WriteNbsString("Exported by MusicBox");
        bw.Write(tpsHundredths);
        bw.Write((byte)0);         // Auto-save
        bw.Write((byte)0);         // Auto-save duration
        bw.Write(timeSig);
        bw.Write(0);               // Minutes spent
        bw.Write(0);               // Left clicks
        bw.Write(0);               // Right clicks
        bw.Write(cells.Values.Sum(l => l.Count));
        bw.Write(0);               // Blocks removed
        WriteNbsString("");
        bw.Write((byte)0);         // Loop off
        bw.Write((byte)0);         // Max loop count
        bw.Write((ushort)0);       // Loop start tick

        int prevTick = -1;
        foreach (var (tick, notes) in cells)
        {
            int jumpTick = tick - prevTick;
            if (jumpTick <= 0) continue;
            bw.Write((ushort)Math.Min(ushort.MaxValue, jumpTick));
            prevTick = tick;

            int prevLayer = -1;
            foreach (var n in notes.OrderBy(x => x.Layer))
            {
                int jumpLayer = n.Layer - prevLayer;
                if (jumpLayer <= 0) jumpLayer = 1;
                bw.Write((ushort)Math.Min(ushort.MaxValue, jumpLayer));
                prevLayer = n.Layer;
                bw.Write(n.Inst);
                bw.Write(n.Key);
                bw.Write(n.Vel);
                bw.Write((byte)100); // Center panning
                bw.Write((short)0);  // Fine pitch
            }
            bw.Write((ushort)0); // End of tick
        }
        bw.Write((ushort)0); // End of notes

        for (int i = 0; i < totalLayers; i++)
        {
            WriteNbsString(i < doc.Tracks.Count ? doc.Tracks[i].Name : $"Layer {i + 1}");
            bw.Write((byte)0);   // Lock
            bw.Write((byte)100); // Volume
            bw.Write((byte)100); // Stereo center
        }
        bw.Write((byte)0); // Custom instruments count
        bw.Flush();
        return ms.ToArray();
    }

    static byte ResolveNbsInstrument(string? voice, int program, bool isDrum)
    {
        if (!string.IsNullOrWhiteSpace(voice))
        {
            int idx = Array.IndexOf(NbsInstrumentVoices, voice);
            if (idx >= 0) return (byte)idx;
        }
        if (isDrum) return 2;
        return program switch
        {
            >= 32 and < 40 => 1,  // Double Bass
            >= 24 and < 32 => 5,  // Guitar
            >= 72 and < 80 => 6,  // Flute
            >= 8 and < 16 => 7,   // Bell
            >= 80 and < 88 => 13, // Bit
            _ => 0                // Harp
        };
    }

    /// <summary>将当前工程导出为标准 MusicXML 4.0 (partwise) 格式，供打谱软件与 DAW 互通。</summary>
    public static string WriteMusicXml(ProjectDocument doc)
    {
        int ppq = Math.Max(1, doc.Ppq);
        int bpm = doc.TempoMap.Count == 0 ? 120 : (int)Math.Clamp(Math.Round(60_000_000.0 / Math.Max(1, doc.TempoMap[0].UsPerQuarter)), 24, 300);
        var sig = doc.TimeSignatureMap.FirstOrDefault() ?? new TimeSignatureChange();
        int num = Math.Max(1, sig.Numerator);
        int den = Math.Max(1, sig.Denominator);
        int measureTicks = Math.Max(1, (int)Math.Round(ppq * 4.0 * num / den));

        static (string Step, int Alter, int Octave) PitchToStep(int midi)
        {
            int clamped = Math.Clamp(midi, 0, 127);
            int octave = clamped / 12 - 1;
            return (clamped % 12) switch
            {
                0 => ("C", 0, octave),
                1 => ("C", 1, octave),
                2 => ("D", 0, octave),
                3 => ("D", 1, octave),
                4 => ("E", 0, octave),
                5 => ("F", 0, octave),
                6 => ("F", 1, octave),
                7 => ("G", 0, octave),
                8 => ("G", 1, octave),
                9 => ("A", 0, octave),
                10 => ("A", 1, octave),
                _ => ("B", 0, octave)
            };
        }

        var partList = new XElement("part-list");
        var root = new XElement("score-partwise",
            new XAttribute("version", "4.0"),
            new XElement("work", new XElement("work-title", string.IsNullOrWhiteSpace(doc.Name) ? "MiuMiusc Box Score" : doc.Name)),
            partList);

        var sourceTracks = doc.Tracks.Count > 0 ? doc.Tracks : [new ProjectTrack { Name = "轨道 1" }];
        for (int tIdx = 0; tIdx < sourceTracks.Count; tIdx++)
        {
            var track = sourceTracks[tIdx];
            string partId = $"P{tIdx + 1}";
            partList.Add(new XElement("score-part",
                new XAttribute("id", partId),
                new XElement("part-name", string.IsNullOrWhiteSpace(track.Name) ? $"Track {tIdx + 1}" : track.Name)));

            var partEl = new XElement("part", new XAttribute("id", partId));
            var sorted = track.Notes.OrderBy(n => n.Tick).ThenBy(n => n.Pitch).ToList();
            double maxEnd = sorted.Count == 0 ? measureTicks : sorted.Max(n => n.Tick + n.Duration);
            int totalMeasures = Math.Max(1, (int)Math.Ceiling(maxEnd / measureTicks));
            int noteCursor = 0;

            for (int m = 0; m < totalMeasures; m++)
            {
                int mStart = m * measureTicks;
                int mEnd = mStart + measureTicks;
                var measureEl = new XElement("measure", new XAttribute("number", m + 1));
                if (m == 0)
                {
                    measureEl.Add(new XElement("attributes",
                        new XElement("divisions", ppq),
                        new XElement("key", new XElement("fifths", 0)),
                        new XElement("time", new XElement("beats", num), new XElement("beat-type", den)),
                        new XElement("clef", new XElement("sign", "G"), new XElement("line", 2))));
                    if (tIdx == 0)
                    {
                        measureEl.Add(new XElement("direction",
                            new XAttribute("placement", "above"),
                            new XElement("sound", new XAttribute("tempo", bpm))));
                    }
                }

                while (noteCursor < sorted.Count && (int)Math.Round(sorted[noteCursor].Tick) < mStart)
                    noteCursor++;

                int posInMeasure = mStart;
                int idx = noteCursor;
                while (idx < sorted.Count)
                {
                    int nTick = (int)Math.Round(sorted[idx].Tick);
                    if (nTick >= mEnd) break;
                    if (nTick > posInMeasure)
                    {
                        measureEl.Add(new XElement("note",
                            new XElement("rest"),
                            new XElement("duration", nTick - posInMeasure)));
                        posInMeasure = nTick;
                    }

                    // Group simultaneous chord notes starting at the same tick
                    int groupEnd = idx;
                    int maxDurInChord = 1;
                    while (groupEnd < sorted.Count && Math.Abs((int)Math.Round(sorted[groupEnd].Tick) - nTick) <= 1)
                    {
                        int dur = Math.Clamp((int)Math.Round(sorted[groupEnd].Duration), 1, mEnd - nTick);
                        if (dur > maxDurInChord) maxDurInChord = dur;
                        var (step, alter, oct) = PitchToStep(sorted[groupEnd].Pitch);
                        var pitchEl = new XElement("pitch", new XElement("step", step));
                        if (alter != 0) pitchEl.Add(new XElement("alter", alter));
                        pitchEl.Add(new XElement("octave", oct));

                        var noteEl = new XElement("note");
                        if (groupEnd > idx) noteEl.Add(new XElement("chord"));
                        noteEl.Add(pitchEl, new XElement("duration", dur));
                        measureEl.Add(noteEl);
                        groupEnd++;
                    }
                    posInMeasure = nTick + maxDurInChord;
                    idx = groupEnd;
                }
                noteCursor = idx;

                if (posInMeasure < mEnd)
                {
                    measureEl.Add(new XElement("note",
                        new XElement("rest"),
                        new XElement("duration", mEnd - posInMeasure)));
                }
                partEl.Add(measureEl);
            }
            root.Add(partEl);
        }

        var xdoc = new XDocument(new XDeclaration("1.0", "UTF-8", "no"), root);
        using var sw = new StringWriter(CultureInfo.InvariantCulture);
        xdoc.Save(sw);
        return sw.ToString();
    }
}
