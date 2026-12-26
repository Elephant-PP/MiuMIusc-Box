using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using MusicBox.App;
using MusicBox.Core;

static class Program
{
    static readonly BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, PrivateInstance)!.GetValue(target)!;
    static object? Call(object target, string name, params object?[] args) => target.GetType().GetMethod(name, PrivateInstance)!.Invoke(target, args);
    static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS " + message); }

    [STAThread]
    static int Main()
    {
        string directory = Path.Combine(Path.GetTempPath(), "musicbox-window-document-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        int result = 1;
        try
        {
            var app = new App { IsTestHost = true, ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            var window = new MainWindow(true, directory);
            window.Show();
            window.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    var rejected = Path.Combine(directory, "recovery-rejected.mbxnext");
                    var damaged = Path.Combine(directory, "recovery-damaged.mbxnext");
                    await File.WriteAllTextAsync(rejected, "old recovery");
                    await File.WriteAllTextAsync(damaged, "broken recovery");
                    var project = Field<ProjectDocument>(window, "project");
                    var session = Field<DocumentSession>(window, "session");
                    Check(!session.IsDirty, "empty window starts clean");
                    project.Name = "修改一";
                    Call(window, "Changed");
                    Check(session.IsDirty, "window edit marks session dirty");
                    Call(window, "Undo");
                    Check(!session.IsDirty && Field<ProjectDocument>(window, "project").Name != "修改一", "window undo restores clean baseline");
                    Call(window, "Redo");
                    Check(session.IsDirty && Field<ProjectDocument>(window, "project").Name == "修改一", "window redo restores dirty document");
                    string file = Path.Combine(directory, "project.mbxnext");
                    Check(await session.SaveAsync(file), "window session saves actual document");
                    Call(window, "Undo");
                    Check(session.IsDirty && session.ProjectPath == file, "undo preserves saved path and marks differences");
                    Call(window, "Redo");
                    Check(!session.IsDirty, "redo to saved state clears dirty flag");
                    Check(await session.SaveRecoveryAsync(), "window session recovery is written");
                    string firstRecovery = session.RecoveryPath;
                    var next = ProjectDocument.CreateEmpty(); next.Name = "另一个工程";
                    Check(await (Task<bool>)Call(window, "SwitchProject", next, true, null)!, "window switches a clean session");
                    var second = Field<DocumentSession>(window, "session");
                    Check(second.IsDirty && second.RecoveryPath != firstRecovery && !File.Exists(firstRecovery), "switch clears only prior session recovery and marks import unsaved");
                    Check(await File.ReadAllTextAsync(rejected) == "old recovery" && await File.ReadAllTextAsync(damaged) == "broken recovery", "switch preserves rejected and damaged recovery files");
                    Check(await second.SaveAsync(Path.Combine(directory, "second.mbxnext")), "import can be saved as new project");
                    await (Task)Call(window, "NewProject")!;
                    Check(!Field<DocumentSession>(window, "session").IsDirty && Field<ProjectDocument>(window, "project").Tracks.Count == 1, "new project uses safe switch and is clean");
                    await CheckScorePaths(window, directory);
                    var note = new ProjectNote { Pitch = 0, Extra = new() { ["vendor"] = JsonDocument.Parse("{\"x\":42}").RootElement.Clone() } };
                    var clone = (ProjectNote)typeof(MainWindow).GetMethod("CloneNote", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [note])!;
                    Check(clone.Pitch == 0 && clone.Extra!["vendor"].GetProperty("x").GetInt32() == 42 && clone.Id != note.Id, "copied note retains unknown data and receives new identity");
                    result = 0;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
                finally { window.Close(); app.Shutdown(); }
            });
            app.Run();
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
        }
        return result;
    }

    static async Task CheckScorePaths(MainWindow window, string directory)
    {
        var song = ProjectDocument.CreateEmpty();
        song.Name = "导入回归";
        song.Tracks[0].Notes.Add(new ProjectNote { Tick = 0, Duration = 480, Pitch = 60, Velocity = 96 });
        string xml = ScoreFormats.WriteMusicXml(song);
        string json = ProjectFiles.Serialize(song);
        using var xmlArchive = new MemoryStream();
        using (var archive = new ZipArchive(xmlArchive, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(archive.CreateEntry("score.musicxml").Open()))
            writer.Write(xml);
        var cases = new (string File, byte[] Bytes)[]
        {
            ("score.NBS", ScoreFormats.WriteNbs(song)),
            ("score.mxl", xmlArchive.ToArray()),
            ("score.abc", Encoding.UTF8.GetBytes("T:导入回归\nL:1/4\nK:C\nC|")),
            ("legacy.mbx", Encoding.UTF8.GetBytes("musicbox 2\nname legacy\ntrack melody 0 0 1 0\nnote 60 96 0 0.5\n")),
            ("xml-as-text.txt", Encoding.UTF8.GetBytes(xml)),
            ("renamed.scoredata", Encoding.UTF8.GetBytes(json))
        };
        var demoReader = typeof(App).GetMethod("LoadOrDemo", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var (name, bytes) in cases)
        {
            string path = Path.Combine(directory, name);
            await File.WriteAllBytesAsync(path, bytes);
            var preview = (ProjectDocument)demoReader.Invoke(null, [path])!;
            await (Task)Call(window, "OpenFile", path)!;
            var loaded = Field<ProjectDocument>(window, "project");
            var session = Field<DocumentSession>(window, "session");
            Check(loaded.Tracks.SelectMany(track => track.Notes).Single().Pitch == 60 &&
                  preview.Tracks.SelectMany(track => track.Notes).Single().Pitch == 60 && loaded.Name == preview.Name,
                  $"editor and preview decode {name} from disk");
            bool imported = session.IsDirty && session.ProjectPath == null;
            bool saved = await session.SaveAsync(Path.Combine(directory, "copy.mbxnext"));
            byte[] original = await File.ReadAllBytesAsync(path);
            Check(imported && saved && bytes.SequenceEqual(original), $"import preserves source {name}");
        }
    }
}
