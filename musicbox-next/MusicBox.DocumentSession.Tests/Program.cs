using MusicBox.App;
using MusicBox.Core;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    Console.WriteLine("PASS " + message);
}

var directory = Path.Combine(Path.GetTempPath(), "musicbox-session-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
    var rejected = Path.Combine(directory, "recovery-rejected.mbxnext");
    var damaged = Path.Combine(directory, "recovery-damaged.mbxnext");
    await File.WriteAllTextAsync(rejected, "original recovery");
    await File.WriteAllTextAsync(damaged, "damaged recovery");
    var target = Path.Combine(directory, "song.mbxnext");
    var song = ProjectDocument.CreateEmpty();
    var writerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseWriter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int writes = 0;
    async Task DelayedWrite(string snapshot, string path, CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref writes) == 1)
        {
            writerStarted.SetResult();
            await releaseWriter.Task.WaitAsync(cancellationToken);
        }
        await ProjectFiles.SaveAsync(ProjectFiles.Deserialize(snapshot), path, cancellationToken);
    }
    var session = new DocumentSession(song, true, directory, null, DelayedWrite);
    Check(!session.IsDirty, "clean session starts clean");
    bool reservedRejected = false;
    try { await session.SaveAsync(rejected); } catch (InvalidOperationException) { reservedRejected = true; }
    Check(reservedRejected && await File.ReadAllTextAsync(rejected) == "original recovery", "manual save cannot overwrite retained recovery");
    reservedRejected = false;
    try { await session.SaveAsync(session.RecoveryPath); } catch (InvalidOperationException) { reservedRejected = true; }
    Check(reservedRejected && !File.Exists(session.RecoveryPath), "manual save cannot target current recovery");
    song.Name = "写入之前";
    var firstSave = session.SaveAsync(target);
    await writerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    song.Name = "写入期间编辑";
    releaseWriter.SetResult();
    Check(!await firstSave && session.IsDirty, "edit during save stays dirty");
    Check((await ProjectFiles.LoadAsync(target)).Name == "写入之前", "first save writes captured snapshot");
    Check(await session.SaveAsync(target) && !session.IsDirty, "next save writes latest edit");
    Check((await ProjectFiles.LoadAsync(target)).Name == "写入期间编辑", "latest edit reaches disk");
    string sessionRecoveryPath = session.RecoveryPath;
    var replaced = ProjectFiles.Deserialize(ProjectFiles.Serialize(session.Document));
    replaced.Name = "撤销后的修改";
    session.ReplaceDocument(replaced);
    Check(session.IsDirty && session.ProjectPath == target && session.RecoveryPath == sessionRecoveryPath, "replace document retains save baseline and recovery session");
    session.ReplaceDocument(await ProjectFiles.LoadAsync(target));
    Check(!session.IsDirty && session.ProjectPath == target && session.RecoveryPath == sessionRecoveryPath, "undo to saved snapshot becomes clean");
    song = session.Document;

    var legacy = Path.Combine(directory, "legacy.mbx");
    await File.WriteAllTextAsync(legacy, "old data");
    song.Name = "不能覆盖旧工程";
    bool rejectedSave = false;
    try { await session.SaveAsync(legacy); } catch (InvalidOperationException) { rejectedSave = true; }
    Check(rejectedSave && session.IsDirty && await File.ReadAllTextAsync(legacy) == "old data", "legacy file remains untouched on save");
    var savedFile = await File.ReadAllTextAsync(target);
    using (var locked = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        bool failed = false;
        try { await session.SaveAsync(target); } catch (IOException) { failed = true; }
        Check(failed && session.IsDirty && session.ProjectPath == target, "failed save keeps dirty state and previous path");
    }
    Check(await File.ReadAllTextAsync(target) == savedFile, "failed save keeps previously saved file");

    var edits = ProjectDocument.CreateEmpty();
    edits.Tracks[0].Notes.Add(new ProjectNote { Pitch = 61, Tick = 12, Duration = 72, Channel = 3 });
    var editSnapshot = ProjectSnapshot.Capture(edits);
    var editor = new DocumentSession(edits, false, directory);
    edits.Tracks[0].Notes[0].Pitch = 63; // transient drag, not committed to undo history
    Check(await editor.SaveRecoverySnapshotAsync(editSnapshot), "recovery accepts an existing undo snapshot");
    Check(editSnapshot.Matches(await ProjectFiles.LoadAsync(editor.RecoveryPath)) && editor.IsDirty,
        "recovery preserves the committed edit and leaves the live document dirty");
    var captureOnRequest = editor.SaveRecoveryAsync();
    edits.Tracks[0].Notes[0].Pitch = 65;
    Check(await captureOnRequest && (await ProjectFiles.LoadAsync(editor.RecoveryPath)).Tracks[0].Notes[0].Pitch == 63,
        "standalone recovery captures at request time before the editor changes");
    await editor.CloseRecoveryAsync();

    var score = ProjectDocument.CreateEmpty();
    score.Name = "月光 🎵";
    score.Extra = new() { ["future"] = System.Text.Json.JsonSerializer.SerializeToElement(new { version = 4 }) };
    for (int i = 0; i < 1024; i++)
        score.Tracks[0].Notes.Add(new ProjectNote { Pitch = i % 128, Tick = i * 120, Channel = i % 16 });
    var large = new DocumentSession(score, false, directory);
    var committed = ProjectSnapshot.Capture(score);
    await large.SaveRecoverySnapshotAsync(committed);
    var expected = System.Text.Encoding.UTF8.GetBytes(ProjectFiles.Serialize(score));
    Check((await File.ReadAllBytesAsync(large.RecoveryPath)).SequenceEqual(expected),
        "streamed recovery matches the original UTF-8 format across buffer boundaries");
    score.Name = "新修改";
    using (var lockedRecovery = new FileStream(large.RecoveryPath, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        bool failed = false;
        try { await large.SaveRecoveryAsync(); } catch (IOException) { failed = true; }
        Check(failed, "recovery write failure is reported");
    }
    Check((await File.ReadAllBytesAsync(large.RecoveryPath)).SequenceEqual(expected) &&
          !Directory.EnumerateFiles(directory, ".musicbox-*.tmp").Any(),
        "failed recovery preserves the previous file and cleans up temporary data");
    Check(await large.SaveRecoveryAsync() && (await ProjectFiles.LoadAsync(large.RecoveryPath)).Name == score.Name,
        "recovery can retry with the latest edits after a failed write");
    await large.CloseRecoveryAsync();

    var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var writeOrder = new List<int>();
    async Task RecordWrite(string json, string path, CancellationToken token)
    {
        writeOrder.Add(ProjectFiles.Deserialize(json).Tracks[0].Notes[0].Pitch);
        if (writeOrder.Count == 1)
        {
            firstStarted.SetResult();
            await releaseFirst.Task.WaitAsync(token);
        }
    }
    var queued = new DocumentSession(edits, false, directory, null, RecordWrite);
    var early = queued.SaveAsync(target);
    await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    using (var cancel = new CancellationTokenSource())
    {
        edits.Tracks[0].Notes[0].Pitch = 67;
        var skipped = queued.SaveAsync(target, cancel.Token);
        cancel.Cancel();
        try { await skipped; } catch (OperationCanceledException) { }
        Check(skipped.IsCanceled && queued.ProjectPath == null, "cancelling a queued save leaves the baseline intact");
    }
    edits.Tracks[0].Notes[0].Pitch = 69;
    var later = queued.SaveAsync(target);
    edits.Tracks[0].Notes[0].Pitch = 71;
    releaseFirst.SetResult();
    Check(!await early && !await later && writeOrder.SequenceEqual([65, 69]),
        "queued saves use their original snapshots in order and skip cancelled writes");
    edits.Tracks[0].Notes[0].Pitch = 69;
    Check(!queued.IsDirty, "the last completed save becomes the baseline");

    var recoveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseRecovery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task DelayedRecovery(string snapshot, string path, CancellationToken cancellationToken)
    {
        recoveryStarted.SetResult();
        await releaseRecovery.Task.WaitAsync(cancellationToken);
        await ProjectFiles.SaveAsync(ProjectFiles.Deserialize(snapshot), path, cancellationToken);
    }
    var recovery = new DocumentSession(song, false, directory, null, DelayedRecovery);
    Check(recovery.RecoveryPath != session.RecoveryPath && recovery.RecoveryPath != rejected && recovery.RecoveryPath != damaged, "each session has a unique recovery file");
    var inFlight = recovery.SaveRecoveryAsync();
    await recoveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    var waiting = recovery.SaveRecoverySnapshotAsync(ProjectSnapshot.Capture(song));
    var closing = recovery.CloseRecoveryAsync();
    Check(!closing.IsCompleted, "close waits for active recovery write");
    Check(!await recovery.SaveRecoveryAsync(), "new recovery writes rejected after close begins");
    releaseRecovery.SetResult();
    Check(await inFlight, "active recovery write completes");
    Check(!await waiting, "a queued recovery never recreates a closing session's file");
    await closing.WaitAsync(TimeSpan.FromSeconds(5));
    Check(!File.Exists(recovery.RecoveryPath), "close cleans only its own recovery file");
    Check(await File.ReadAllTextAsync(rejected) == "original recovery" && await File.ReadAllTextAsync(damaged) == "damaged recovery", "rejected and damaged recoveries are preserved");
    var blocked = new DocumentSession(song, false, directory);
    Check(await blocked.SaveRecoveryAsync(), "recovery file created for failure test");
    using (var lockedRecovery = new FileStream(blocked.RecoveryPath, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        bool failed = false;
        try { await blocked.CloseRecoveryAsync(); } catch (IOException) { failed = true; }
        Check(failed, "close reports recovery cleanup failure");
    }
    Check(await blocked.SaveRecoveryAsync(), "recovery remains enabled after cleanup failure");
    await blocked.CloseRecoveryAsync();
    Console.WriteLine("Document session checks passed");
}
finally
{
    foreach (var file in Directory.EnumerateFiles(directory)) File.Delete(file);
    Directory.Delete(directory);
}
