using MusicBox.Core;
using System.IO;

namespace MusicBox.App;

/// <summary>Tracks one editable document and its private recovery file. Use from the UI thread.</summary>
public sealed class DocumentSession
{
    readonly SemaphoreSlim saveGate = new(1, 1);
    readonly SemaphoreSlim recoveryGate = new(1, 1);
    readonly object recoveryLock = new();
    readonly Func<ProjectSnapshot, string, CancellationToken, Task> write;
    ProjectSnapshot? savedSnapshot;
    bool recoveryClosed;

    public ProjectDocument Document { get; private set; }
    public string? ProjectPath { get; private set; }
    public string RecoveryPath { get; }
    public bool IsDirty => savedSnapshot is null || !savedSnapshot.Matches(Document);
    public bool IsSnapshotDirty(ProjectSnapshot snapshot) => savedSnapshot is null || !savedSnapshot.ContentEquals(snapshot);

    public DocumentSession(ProjectDocument document, bool saved, string recoveryDirectory, string? projectPath = null)
        : this(document, saved, recoveryDirectory, projectPath, null, null) { }

    internal DocumentSession(ProjectDocument document, bool saved, string recoveryDirectory, string? projectPath,
        ProjectSnapshot? initialSnapshot)
        : this(document, saved, recoveryDirectory, projectPath, null, initialSnapshot) { }

    internal DocumentSession(ProjectDocument document, bool saved, string recoveryDirectory, string? projectPath,
        Func<string, string, CancellationToken, Task>? writer, ProjectSnapshot? initialSnapshot = null)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        ProjectPath = projectPath;
        savedSnapshot = saved ? (initialSnapshot ?? ProjectSnapshot.Capture(document)) : null;
        RecoveryPath = Path.Combine(recoveryDirectory, "recovery-" + Guid.NewGuid().ToString("N") + ".mbxnext");
        write = writer is null ? ProjectFiles.SaveSnapshotAsync :
            (snapshot, path, token) => writer(ProjectFiles.Serialize(snapshot.ToDocument()), path, token);
    }

    public void ReplaceDocument(ProjectDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ProjectFiles.Validate(document);
        Document = document;
    }

    public async Task<bool> SaveAsync(string path, CancellationToken cancellationToken = default)
    {
        string target = Path.GetFullPath(path);
        string recoveryDirectory = Path.GetDirectoryName(Path.GetFullPath(RecoveryPath))!;
        if (string.Equals(Path.GetDirectoryName(target), recoveryDirectory, StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(target).StartsWith("recovery", StringComparison.OrdinalIgnoreCase) &&
            Path.GetExtension(target).Equals(".mbxnext", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("该文件用于自动恢复，请选择其他文件保存工程。");
        cancellationToken.ThrowIfCancellationRequested();
        // Capture at request time, before waiting behind another save. Never read the
        // mutable editor document from the writer thread.
        var snapshot = ProjectSnapshot.Capture(Document, savedSnapshot);
        await saveGate.WaitAsync(cancellationToken);
        try
        {
            await WriteInBackgroundAsync(snapshot, target, cancellationToken);
            ProjectPath = path;
            savedSnapshot = snapshot;
            return !IsDirty;
        }
        finally { saveGate.Release(); }
    }

    public Task<bool> SaveRecoveryAsync(CancellationToken cancellationToken = default) =>
        SaveRecoverySnapshotAsync(null, cancellationToken);

    // The editor already owns an immutable undo entry for the most recent completed edit.
    internal async Task<bool> SaveRecoverySnapshotAsync(ProjectSnapshot? snapshot, CancellationToken cancellationToken = default)
    {
        lock (recoveryLock) if (recoveryClosed) return false;
        cancellationToken.ThrowIfCancellationRequested();
        snapshot ??= ProjectSnapshot.Capture(Document, savedSnapshot);
        await recoveryGate.WaitAsync(cancellationToken);
        try
        {
            lock (recoveryLock) if (recoveryClosed) return false;
            await WriteInBackgroundAsync(snapshot, RecoveryPath, cancellationToken, createDirectory: true);
            return true;
        }
        finally { recoveryGate.Release(); }
    }

    // Acquire the corresponding gate first so queued requests hold only lightweight
    // snapshots, never multiple expanded copies of the score and its JSON.
    Task WriteInBackgroundAsync(ProjectSnapshot snapshot, string path, CancellationToken cancellationToken,
        bool createDirectory = false) => Task.Run(() =>
    {
        if (createDirectory) Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return write(snapshot, path, cancellationToken);
    }, cancellationToken);

    public async Task CloseRecoveryAsync(CancellationToken cancellationToken = default)
    {
        lock (recoveryLock) recoveryClosed = true;
        try
        {
            await recoveryGate.WaitAsync(cancellationToken);
            try { if (File.Exists(RecoveryPath)) File.Delete(RecoveryPath); }
            finally { recoveryGate.Release(); }
        }
        catch { lock (recoveryLock) recoveryClosed = false; throw; }
    }
}
