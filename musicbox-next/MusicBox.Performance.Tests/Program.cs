using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using MusicBox.App;
using MusicBox.Core;

class Program
{
    [STAThread]
    static int Main()
    {
        var app = new App { IsTestHost = true };
        app.InitializeComponent();
        foreach (int count in new[] { 10_000, 100_000, 1_000_000 })
        {
            var doc = ProjectDocument.CreateEmpty();
            var track = doc.Tracks[0];
            for (int i = 0; i < count; i++)
                track.Notes.Add(new ProjectNote { Tick = i * 120d, Duration = 100, Pitch = 36 + i % 48 });
            var view = new PianoRollView { Document = doc, ActiveTrack = track };
            view.Measure(new Size(1000, 600));
            view.Arrange(new Rect(0, 0, 1000, 600));
            var method = typeof(PianoRollView).GetMethod("OnRender", BindingFlags.Instance | BindingFlags.NonPublic)!;
            void Render()
            {
                var visual = new DrawingVisual();
                using var context = visual.RenderOpen();
                method.Invoke(view, [context]);
            }
            for (int i = 0; i < 5; i++) Render();
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < 30; i++) Render();
            watch.Stop();
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Console.WriteLine($"notes={count} render average={watch.Elapsed.TotalMilliseconds / 30:0.00}ms allocations={allocated / 30 / 1024.0:0.0}KiB/frame");
        }
        foreach (int count in new[] { 10_000, 100_000 })
        {
            var doc = ProjectDocument.CreateEmpty();
            var track = doc.Tracks[0];
            for (int i = 0; i < count; i++)
                track.Notes.Add(new ProjectNote { Tick = i * 120d, Duration = 100, Pitch = 36 + i % 48 });
            var window = new MainWindow(true);
            window.Show(); window.UpdateLayout();
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var adopt = typeof(MainWindow).GetMethod("Adopt", flags)!;
            var adoptWatch = Stopwatch.StartNew();
            adopt.Invoke(window, [doc, false, null]);
            window.UpdateLayout();
            adoptWatch.Stop();
            var view = (PianoRollView)typeof(MainWindow).GetField("PianoRoll", flags)!.GetValue(window)!;
            var updateStatus = typeof(MainWindow).GetMethod("UpdateStatus", flags)!;
            var selectWatch = Stopwatch.StartNew();
            for (int i = 0; i < 5; i++) updateStatus.Invoke(window, null);
            selectWatch.Stop();
            view.Selected.Add(doc.Tracks[0].Notes[0]);
            var button = (Button)typeof(MainWindow).GetField("UpButton", flags)!.GetValue(window)!;
            long memory = GC.GetAllocatedBytesForCurrentThread();
            var editWatch = Stopwatch.StartNew();
            for (int i = 0; i < 5; i++) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            editWatch.Stop();
            memory = GC.GetAllocatedBytesForCurrentThread() - memory;
            Console.WriteLine($"notes={count} adopt={adoptWatch.Elapsed.TotalMilliseconds:0.00}ms status={selectWatch.Elapsed.TotalMilliseconds / 5:0.00}ms edit={editWatch.Elapsed.TotalMilliseconds / 5:0.00}ms allocations={memory / 5 / 1024.0 / 1024.0:0.0}MiB/edit");
            window.Close();
        }
        return 0;
    }
}
