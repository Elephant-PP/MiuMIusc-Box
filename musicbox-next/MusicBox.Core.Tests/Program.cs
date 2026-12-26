using System.Text.Json;
using MusicBox.Core;

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}

static void Near(double actual, double expected, string name) => Check(Math.Abs(actual - expected) < 1e-8, name);

var root = Path.Combine(Path.GetTempPath(), "musicbox-core-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var empty = ProjectDocument.CreateEmpty();
    Check(empty.Tracks.Count == 1 && empty.Ppq == 480 && empty.Tracks[0].Notes.Count == 0, "empty project");
    var score = ProjectDocument.CreateEmpty();
    score.Tracks.Add(new ProjectTrack());
    score.Tracks[0].Notes.Add(new ProjectNote());
    var baseline = ProjectSnapshot.Capture(score);
    score.Name = "New title";
    score.Tracks[0].Name = "Piano";
    score.Tracks[0].Color = "#123456";
    var metadata = ProjectSnapshot.Capture(score, baseline);
    Check(!metadata.ContentEquals(baseline) && metadata.SamePlaybackAs(baseline) &&
        baseline.TrackNotesKey(0) == metadata.TrackNotesKey(0), "Visual edits reuse notes and playback");
    score.Tracks[0].Notes[0].Pitch++;
    var changedNote = ProjectSnapshot.Capture(score, metadata);
    Check(!changedNote.SamePlaybackAs(metadata) && changedNote.TrackNotesKey(0) != metadata.TrackNotesKey(0) &&
        changedNote.TrackNotesKey(1) == metadata.TrackNotesKey(1), "Same-count note edit invalidates only its track");
    score.Tracks[0].Muted = true;
    var silenced = ProjectSnapshot.Capture(score, changedNote);
    Check(!silenced.SamePlaybackAs(changedNote) && silenced.TrackNotesKey(0) == changedNote.TrackNotesKey(0), "Mute invalidates playback without changing notes");
    score.TempoMap[0].UsPerQuarter++;
    Check(!ProjectSnapshot.Capture(score, silenced).SamePlaybackAs(silenced), "Tempo change invalidates playback");
    TrackControl[] controls = [new(0, TrackControl.Volume, 90), new(12.5, TrackControl.PitchBend, -8192), new(480, TrackControl.Expression, 64, 3)];
    var tempoChanged = ProjectSnapshot.Capture(score, silenced);
    score.Tracks[1].Controls = controls;
    var controlled = ProjectSnapshot.Capture(score, tempoChanged);
    Check(!controlled.SamePlaybackAs(tempoChanged) && !controlled.ContentEquals(tempoChanged) && !tempoChanged.Matches(score) && controlled.Matches(score) &&
        controlled.TrackNotesKey(1) == tempoChanged.TrackNotesKey(1), "Controllers count as a playback change and keep the notes");
    Check(controlled.ToDocument().Tracks[1].Controls.SequenceEqual(controls) && ProjectSnapshot.CloneTrack(score.Tracks[1]).Controls.SequenceEqual(controls), "Undo and track copies keep controllers");
    var controlsText = ProjectFiles.Serialize(score);
    var controlsBack = ProjectFiles.Deserialize(controlsText);
    Check(controlsBack.Tracks[1].Controls.SequenceEqual(controls) && controlsBack.Tracks[0].Controls.Length == 0 &&
        ProjectSnapshot.Capture(controlsBack).ContentEquals(controlled) && controlsText.Split("\"controls\"").Length == 2, "Controllers survive saving; tracks without them write nothing");
    foreach (string bad in new[] { "[[0,7]]", "[[0,7,200]]", "[[0,131,1]]", "[[-1,7,1]]", "[[0,7,1,16]]", "[[0,7.5,1]]", "[7]", "{}" })
    {
        bool refusedControls = false;
        try { ProjectFiles.Deserialize(controlsText.Replace("[[0,7,90],[12.5,129,-8192],[480,11,64,3]]", bad)); }
        catch (Exception error) when (error is InvalidDataException or JsonException) { refusedControls = true; }
        Check(refusedControls, "invalid controllers rejected: " + bad);
    }
    var invalidEnd = ProjectDocument.CreateEmpty();
    invalidEnd.EndTick = double.NaN;
    bool invalidEndRejected = false;
    try { ProjectFiles.Validate(invalidEnd); } catch (InvalidDataException) { invalidEndRejected = true; }
    Check(invalidEndRejected, "non-finite end position rejected");
    invalidEnd.EndTick = -1;
    invalidEndRejected = false;
    try { ProjectFiles.Validate(invalidEnd); } catch (InvalidDataException) { invalidEndRejected = true; }
    Check(invalidEndRejected, "negative end position rejected");
    invalidEnd.EndTick = 0;
    invalidEnd.Tracks[0].Notes.Add(new ProjectNote { Tick = double.MaxValue, Duration = double.MaxValue });
    invalidEndRejected = false;
    try { ProjectFiles.Validate(invalidEnd); } catch (InvalidDataException) { invalidEndRejected = true; }
    Check(invalidEndRejected, "overflowing note end rejected");
    var time = ProjectDocument.CreateEmpty();
    time.TempoMap = [new() { Tick = 0, UsPerQuarter = 500000 }, new() { Tick = 480, UsPerQuarter = 1000000 }];
    Near(ProjectTiming.TickToSeconds(time, 960), 1.5, "tempo changes in tick to seconds");
    Near(ProjectTiming.SecondsToTick(time, 1.5), 960, "tempo changes in seconds to tick");
    var timingMap = new ProjectTimingMap(time);
    Near(timingMap.BeatsPerMinuteAt(479), 120, "display tempo before change");
    Near(timingMap.BeatsPerMinuteAt(480), 60, "display tempo at change");
    foreach (double tick in new[] { 0d, 479, 480, 481, 960, 50000 })
    {
        var seconds = ProjectTiming.TickToSeconds(time, tick);
        Near(timingMap.TickToSeconds(tick), seconds, "cached tempo conversion at " + tick);
        Near(timingMap.SecondsToTick(seconds), tick, "cached reverse conversion at " + tick);
    }
    time.Smpte = new() { Fps = 25, TicksPerFrame = 40, TicksPerSecond = 1000 };
    Near(ProjectTiming.TickToSeconds(time, 2500), 2.5, "SMPTE to seconds");
    Near(ProjectTiming.SecondsToTick(time, 2.5), 2500, "SMPTE from seconds");
    var smpteMap = new ProjectTimingMap(time);
    Near(smpteMap.TickToSeconds(2500), 2.5, "cached SMPTE to seconds");
    Near(smpteMap.SecondsToTick(2.5), 2500, "cached SMPTE from seconds");

    const string smpteNullPpq = """{"ppq":null,"smpte":{"fps":25,"ticksPerFrame":40},"tracks":[{"notes":[]}]}""";
    var importedSmpte = ProjectFiles.Deserialize(smpteNullPpq);
    Check(importedSmpte.Ppq == 480 && importedSmpte.Smpte?.TicksPerSecond == 1000, "legacy JSON SMPTE null PPQ normalized");
    const string smpteMissingPpq = """{"smpte":{"fps":25,"ticksPerFrame":40},"tracks":[{"notes":[]}]}""";
    Check(ProjectFiles.Deserialize(smpteMissingPpq).Ppq == 480, "legacy JSON SMPTE missing PPQ normalized");
    bool badPpq = false;
    try { ProjectFiles.Deserialize("""{"ppq":null,"tracks":[{"notes":[]}]}"""); } catch (InvalidDataException) { badPpq = true; }
    Check(badPpq, "JSON null PPQ without SMPTE rejected");

    const string nullFields = """{"name":null,"tracks":[{"id":null,"name":null,"voice":null,"color":null,"notes":[{"id":null,"tick":0,"duration":120,"pitch":60,"velocity":100}]}]}""";
    var normalizedFields = ProjectFiles.Deserialize(nullFields);
    Check(normalizedFields.Name == "未命名乐曲" && normalizedFields.Tracks[0].Name == "轨道 1" &&
          normalizedFields.Tracks[0].Voice == "gm" && normalizedFields.Tracks[0].Color == "#0a84ff" &&
          !string.IsNullOrWhiteSpace(normalizedFields.Tracks[0].Id) && !string.IsNullOrWhiteSpace(normalizedFields.Tracks[0].Notes[0].Id),
          "legacy JSON null text fields receive safe defaults");

    const string json = """
      {"name":"中文 工程","ppq":480,"format":1,"future":{"version":9},
       "tempoMap":[{"tick":0,"usPerQuarter":500000},{"tick":480,"usPerQuarter":1000000}],
       "timeSigMap":[{"tick":0,"numerator":4,"denominator":4},{"tick":960,"numerator":7,"denominator":8}],
       "tracks":[{"id":"t1","name":"旋律","color":"#123456","channel":3,"program":42,
         "trackFuture":"keep","action":{"preset":"orbit","speed":1.4,"amplitude":0.7,"spread":0.5,"size":1.8,"hue":32,"enabled":false,"actionFuture":5},
         "notes":[{"id":"zero","pitch":0,"velocity":127,"tick":42,"duration":120,"noteFuture":true}]}]}
      """;
    var oldJson = Path.Combine(root, "old.musicbox.json");
    await File.WriteAllTextAsync(oldJson, json);
    var imported = await ProjectFiles.LoadAsync(oldJson);
    Check(imported.Tracks[0].Notes[0].Pitch == 0 && imported.TimeSignatureMap[1].Denominator == 8 && imported.Tracks[0].Action.Speed == 1.4, "JSON zero pitch, time signatures and action");
    var next = Path.Combine(root, "saved.mbxnext");
    await ProjectFiles.SaveAsync(imported, next);
    Check(await File.ReadAllTextAsync(oldJson) == json, "source JSON remains untouched");
    using (var savedJson = JsonDocument.Parse(await File.ReadAllTextAsync(next)))
    {
        var doc = savedJson.RootElement;
        var track = doc.GetProperty("tracks")[0];
        Check(doc.GetProperty("future").GetProperty("version").GetInt32() == 9 &&
              track.GetProperty("trackFuture").GetString() == "keep" &&
              track.GetProperty("action").GetProperty("actionFuture").GetInt32() == 5 &&
              track.GetProperty("notes")[0].GetProperty("noteFuture").GetBoolean(), "unknown JSON fields preserved at every level");
    }
    var roundtrip = await ProjectFiles.LoadAsync(next);
    Check(roundtrip.Tracks[0].Notes[0].Pitch == 0 && roundtrip.TempoMap.Count == 2, "new project roundtrip");
    bool refused = false;
    try { await ProjectFiles.SaveAsync(imported, oldJson); } catch (InvalidOperationException) { refused = true; }
    Check(refused && await File.ReadAllTextAsync(oldJson) == json, "legacy file cannot be overwritten");

    const string mbx = "musicbox 2\nname %E4%B8%AD%E6%96%87_%E5%B7%A5%E7%A8%8B\nbpm 123.45\nbar 6\nbeat 8\ntrack %E4%B8%BB_%E5%A5%8F 0 9 1 11 voice=nbs%3Aharp preset=orbit color=FF112233\nnote 0 100 1.2345 0.1234\nunknown extra\n";
    var oldMbx = Path.Combine(root, "old.mbx");
    await File.WriteAllTextAsync(oldMbx, mbx);
    var mbxProject = await ProjectFiles.LoadAsync(oldMbx);
    Check(mbxProject.Name == "中文_工程" && mbxProject.Tracks[0].Name == "主_奏" && mbxProject.Tracks[0].Muted && mbxProject.Tracks[0].Soloed && mbxProject.Tracks[0].Color == "#FF112233", "MBX names and track attributes");
    Near(ProjectTiming.TickToSeconds(mbxProject, mbxProject.Tracks[0].Notes[0].Tick), 1.2345, "MBX start time preserved");
    Near(ProjectTiming.TickToSeconds(mbxProject, mbxProject.Tracks[0].Notes[0].Duration), 0.1234, "MBX duration preserved");
    Check(mbxProject.SourceContent == mbx && await File.ReadAllTextAsync(oldMbx) == mbx, "MBX original contents retained and untouched");
    var legacy = Path.Combine(root, "legacy.mbx");
    await File.WriteAllTextAsync(legacy, "name old_song\ntrack hello_world 0 0 0 00\n");
    var legacyProject = await ProjectFiles.LoadAsync(legacy);
    Check(legacyProject.Name == "old song" && legacyProject.Tracks[0].Name == "hello world", "legacy MBX underscore decoding");

    var before = await File.ReadAllTextAsync(next);
    using (var lockStream = new FileStream(next, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        bool failed = false;
        try { await ProjectFiles.SaveAsync(mbxProject, next); } catch (IOException) { failed = true; }
        Check(failed, "locked destination reports save failure");
    }
    Check(await File.ReadAllTextAsync(next) == before, "failed save retains original destination");
    using (var cancelled = new CancellationTokenSource())
    {
        cancelled.Cancel();
        bool failed = false;
        try { await ProjectFiles.SaveAsync(mbxProject, next, cancelled.Token); } catch (OperationCanceledException) { failed = true; }
        Check(failed && await File.ReadAllTextAsync(next) == before, "cancelled save retains original destination");
    }
    Check(!Directory.EnumerateFiles(root, ".musicbox-*.tmp").Any(), "temporary files cleaned up");
    Console.WriteLine("Core checks passed");
}
finally
{
    foreach (var file in Directory.EnumerateFiles(root)) File.Delete(file);
    Directory.Delete(root);
}
