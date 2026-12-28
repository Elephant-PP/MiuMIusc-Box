using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using MusicBox.Audio;
using MusicBox.Core;
using MusicBox.Midi;

namespace MusicBox.App;

public partial class MainWindow : Window
{
    static readonly (string Id, string Label)[] Presets = [("fall", "落条"), ("pulse", "脉冲"), ("particles", "粒子"), ("orbit", "绕行"), ("breath", "呼吸")];
    internal static (string Id, string Label)[] Voices => VoiceCatalog.Voices;
    internal static readonly string[] UiThemeNames =
    [
        "浅色",
        "深色",
        "暖砂",
        "雾蓝",
        "石墨"
    ];
    internal static (string Id, string Label)[] GroupVoiceSchemes => VoiceCatalog.GroupVoiceSchemes;
    internal static (string Id, string Label)[] GroupVoices => VoiceCatalog.GroupVoices;
    readonly AudioEngine audio;
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    StageFrameTimer? playbackFrames;
    int frameRate;
    PlaybackClock playbackClock;
    readonly DispatcherTimer recoveryTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly List<ProjectSnapshot> history = [];
    readonly List<ProjectNote> clipboard = [];
    ProjectDocument project = ProjectDocument.CreateEmpty();
    ProjectTimingMap transportTiming = null!;
    MidiMeterMap? transportMeter;
    int historyIndex, activeTrack;
    long openRequest;
    string status = "就绪";
    bool updating, closeApproved, transitioning, exporting, debugMonitoringAcquired;
    GridLength expandedLibraryWidth;
    readonly double expandedLibraryMinWidth;
    readonly bool testing;
    readonly AppSettings settings;
    DebugOverlayPanel? debugPanel;
    DocumentSession session = null!;
    readonly string recoveryDirectory;

    public bool IsDebugOverlayVisible => DebugOverlayHost.Visibility == Visibility.Visible;
    internal static bool IsLightTheme => IsLightThemeIndex(currentThemeIndex);

    public MainWindow() : this(false, null, null) { }
    public MainWindow(bool testing) : this(testing, null, null) { }

    public MainWindow(bool testing, string? recoveryDirectoryOverride, string? startupPath = null)
    {
        this.testing = testing;
        settings = testing ? new AppSettings() : AppSettings.Load();
        recoveryDirectory = recoveryDirectoryOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicBoxNext");
        audio = new(settings.UseSoundFont ? settings.SoundFont : null);
        InitializeComponent();
        WindowChrome.ShowWhenDrawn(this);
        expandedLibraryMinWidth = LibraryColumn.MinWidth;
        var appIcon = LoadEmbeddedAppIcon();
        if (appIcon != null)
            Icon = appIcon;
        SignatureBox.ItemsSource = new[] { "4/4", "3/4", "6/8", "5/4", "7/8" };
        GridBox.ItemsSource = new[] { "1/4", "1/8", "1/16", "1/32", "1/8 三连", "1/4 三连" };
        GridBox.SelectedIndex = Math.Clamp(settings.GridIndex, 0, 5);
        ThemeBox.ItemsSource = UiThemeNames;
        ThemeBox.SelectedIndex = Math.Clamp(settings.ThemeIndex, 0, UiThemeNames.Length - 1);
        ApplyUiTheme(ThemeBox.SelectedIndex);
        ApplySettings(true);
        ApplyGraphicsSettings(false);
        WireEvents();
        DiagnosticsMonitor.Shared.Updated += OnTelemetryUpdated;
        SyncDebugOverlayState();
        audio.PlaybackError += error =>
        {
            // 声卡不可用时提示里已经说明原因，其余都是程序自己的错误
            if (error is not InvalidOperationException) CrashLog.Write(error, "音频引擎中断");
            Dispatcher.BeginInvoke(() => { if (!closeApproved) WindowChrome.ShowAlert(this, error.Message, "音频播放失败"); });
        };
        Adopt(project, false);
        Loaded += async (_, _) => { if (startupPath != null) await OpenFile(startupPath); else if (!testing) await RestoreRecovery(); };
        clock.Tick += (_, _) => PollTransport();
        Loaded += (_, _) => SynchronizeClock();
        Loaded += async (_, _) => { await audio.Ready; if (audio.SoundFontError != null) SetStatus($"音源库打不开，暂用内置音色：{audio.SoundFontError}"); };
        StateChanged += (_, _) => SynchronizeClock();
        Closed += (_, _) => playbackFrames?.Dispose();
        recoveryTimer.Tick += async (_, _) => { recoveryTimer.Stop(); await SaveRecovery(); };
    }

    void WireEvents()
    {
        WireArrangement();
        WireKeyboard();
        SidebarButton.Click += (_, _) => ToggleLibrary();
        ImportButton.Click += async (_, _) => await OpenDialog();
        EmptyImportButton.Click += async (_, _) => await OpenDialog();
        EmptyDemoButton.Click += async (_, _) => await OpenDemoSong();
        ExportButton.Click += async (_, _) => await ExportMidi();
        ThemeBox.SelectionChanged += (_, _) =>
        {
            if (updating || ThemeBox.SelectedIndex < 0) return;
            settings.ThemeIndex = ThemeBox.SelectedIndex;
            SwitchTheme(settings.ThemeIndex);
            if (!testing) settings.Save();
            SetStatus($"已切换界面风格：{UiThemeNames[settings.ThemeIndex]}");
        };
        UndoButton.Click += (_, _) => Undo(); RedoButton.Click += (_, _) => Redo();
        WireFileMenu();
        HelpButton.Click += (_, _) => ShowHelp();
        DebugButton.Click += (_, _) => ToggleDebugOverlay();
        PrefsButton.Click += (_, _) => ShowPreferences();
        PlayButton.Click += (_, _) => TogglePlay(); StopButton.Click += (_, _) => { StopPreview(); audio.Stop(); UpdateClock(); };
        ShowButton.Click += (_, _) => ShowStage();
        AddTrackButton.Click += (_, _) => Change(() =>
        {
            AppendTrackWithGroupVoice(project, new ProjectTrack { Name = $"轨道 {project.Tracks.Count + 1}", Color = TrackPalette.At(project.Tracks.Count) });
            activeTrack = project.Tracks.Count - 1;
        });
        GridBox.SelectionChanged += (_, _) => UpdateGrid();
        SnapCheck.Checked += (_, _) => PianoRoll.Snap = true; SnapCheck.Unchecked += (_, _) => PianoRoll.Snap = false;
        QuantizeButton.Click += (_, _) => ChangeSelected(n => n.Tick = Math.Max(0, Math.Round(n.Tick / PianoRoll.GridTicks) * PianoRoll.GridTicks));
        OctaveDownButton.Click += (_, _) => Transpose(-12); DownButton.Click += (_, _) => Transpose(-1); UpButton.Click += (_, _) => Transpose(1); OctaveUpButton.Click += (_, _) => Transpose(12);
        VelocityDownButton.Click += (_, _) => ChangeSelected(n => n.Velocity = Math.Clamp(n.Velocity - 12, 1, 127));
        VelocityUpButton.Click += (_, _) => ChangeSelected(n => n.Velocity = Math.Clamp(n.Velocity + 12, 1, 127));
        VelocityLaneButton.Click += (_, _) => ToggleVelocityLane();
        DuplicateButton.Click += (_, _) => Duplicate(); DeleteButton.Click += (_, _) => DeleteSelected(); FitButton.Click += (_, _) => PianoRoll.Fit();
        Overview.SeekRequested += SeekArrangement;
        Overview.ResumeFollowRequested += () =>
        {
            if (FollowCheck.IsChecked != true) FollowCheck.IsChecked = true;
            else PianoRoll.ResumeFollow();
        };
        PianoRoll.FollowDetachedChanged += detached =>
        {
            Overview.FollowDetached = detached;
            if (detached)
                SetStatus("自由浏览中 · 点按全曲总览的播放头可恢复跟随");
            else
            {
                if (FollowCheck.IsChecked != true) FollowCheck.IsChecked = true;
                SetStatus("已切回跟随播放头");
            }
            UpdateClock();
        };
        FollowCheck.Checked += (_, _) =>
        {
            if (!updating && PianoRoll.IsFollowDetached)
                PianoRoll.ResumeFollow();
        };
        PianoRoll.EditStarting += Remember;
        PianoRoll.EditFinished += Changed;
        PianoRoll.SelectionChanged += UpdateStatus;
        PianoRoll.SeekPreviewRequested += PreviewScrub;
        PianoRoll.SeekRequested += CommitSeek;
        PianoRoll.LostMouseCapture += (_, _) => CancelScrub();
        PianoRoll.NoteAuditioned += (pitch, vel, channel) =>
        {
            if (!testing && activeTrack >= 0 && activeTrack < project.Tracks.Count)
                audio.Audition(project.Tracks[activeTrack], pitch, vel, 0.28, activeTrack, channel);
        };
        SpeedSlider.ValueChanged += (_, _) => { audio.Speed = SpeedSlider.Value; SpeedText.Text = SpeedSlider.Value.ToString("0.00", CultureInfo.InvariantCulture) + "×"; };
        VolumeSlider.ValueChanged += (_, _) =>
        {
            audio.Volume = VolumeSlider.Value;
            if (preview != null) preview.Volume = VolumeSlider.Value;
        };
        LoopCheck.Checked += (_, _) => audio.Loop = true; LoopCheck.Unchecked += (_, _) => audio.Loop = false;
        ProjectName.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Keyboard.ClearFocus(); e.Handled = true; }
        };
        ProjectName.LostKeyboardFocus += (_, _) => { if (!updating && project.Name != ProjectName.Text.Trim()) Change(() => project.Name = string.IsNullOrWhiteSpace(ProjectName.Text) ? "未命名" : ProjectName.Text.Trim()); };
        BpmBox.LostKeyboardFocus += (_, _) => ApplyBpm();
        BpmBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ApplyBpm(); Keyboard.ClearFocus(); e.Handled = true; } };
        SignatureBox.SelectionChanged += (_, _) => ApplySignature();
        GroupVoiceButton.Click += (_, _) => ChooseGroupVoice();
        PreviewKeyDown += OnShortcut;
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += async (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) await OpenFile(files[0]); };
        Closing += OnClosing;
        Loaded += (_, _) => GlassHost.Register(ContentLayer, RootGrid);
        SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(this)).AddHook(OnSystemMessage);
        Closed += (_, _) => { ++openRequest; GlassHost.Clear(ContentLayer); };
    }

    IntPtr OnSystemMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmSysColorChange = 0x0015, WmSettingChange = 0x001A;
        if (message == WmSysColorChange || message == WmSettingChange)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (IsLoaded) RefreshSystemAppearance(); });
        return IntPtr.Zero;
    }

    internal void Adopt(ProjectDocument loaded, bool needsSave, string? path = null)
    {
        StopPreview();
        CancelScrub();
        WriteKeys.IsChecked = false;
        project = loaded; activeTrack = 0; PianoRoll.Selected.Clear();
        var initial = ProjectSnapshot.Capture(project);
        session = new DocumentSession(project, !needsSave, recoveryDirectory, path, initial);
        history.Clear(); history.Add(initial); historyIndex = 0;
        audio.Stop();
        audio.SetProject(project, initial);
        RefreshAll();
        TrackScrollViewer.ScrollToTop();
        LaneScrollViewer.ScrollToTop();
        fitEditorOnOpen = true;
        if (EditorPane.IsVisible) FitNewDocument();
    }

    void Remember()
    {
        // history[historyIndex] 在 Adopt / Changed / RestoreHistory 后已是当前基线快照，无需重复全量序列化
    }

    void Changed()
    {
        double maxEnd = project.EndTick;
        for (int t = 0; t < project.Tracks.Count; t++)
        {
            var notes = project.Tracks[t].Notes;
            for (int n = 0; n < notes.Count; n++)
            {
                double end = notes[n].Tick + notes[n].Duration;
                if (end > maxEnd) maxEnd = end;
            }
        }
        project.EndTick = maxEnd;
        PianoRoll.InvalidateScanCache();
        StopPreview();
        var previous = history[historyIndex];
        var current = ProjectSnapshot.Capture(project, previous);
        if (!current.ContentEquals(history[historyIndex]))
        {
            history.RemoveRange(historyIndex + 1, history.Count - historyIndex - 1);
            history.Add(current);
            if (history.Count > 96) history.RemoveAt(0); else historyIndex++;
            if (!current.SamePlaybackAs(previous)) audio.SetProject(project, current);
            if (!testing && settings.AutoSave) { recoveryTimer.Stop(); recoveryTimer.Start(); }
        }
        RefreshAll();
    }

    void Change(Action action) { Remember(); action(); Changed(); }
    void ChangeSelected(Action<ProjectNote> action) { if (PianoRoll.Selected.Count == 0) return; Change(() => { foreach (var note in PianoRoll.Selected) action(note); }); }
    void Transpose(int amount) => ChangeSelected(note => note.Pitch = Math.Clamp(note.Pitch + amount, 0, 127));

    void RestoreHistory(int index)
    {
        if (index < 0 || index >= history.Count) return;
        StopPreview();
        historyIndex = index; project = history[index].ToDocument(); session.ReplaceDocument(project); activeTrack = Math.Clamp(activeTrack, 0, project.Tracks.Count - 1);
        PianoRoll.Selected.Clear(); audio.SetProject(project, history[index]); if (!testing && settings.AutoSave) { recoveryTimer.Stop(); recoveryTimer.Start(); } RefreshAll();
    }
    void Undo() => RestoreHistory(historyIndex - 1);
    void Redo() => RestoreHistory(historyIndex + 1);

    void RefreshAll()
    {
        CancelScrub();
        updating = true;
        transportTiming = new ProjectTimingMap(project);
        transportMeter = project.Smpte == null ? new MidiMeterMap(project) : null;
        lastTransportSeconds = double.NaN;
        if (ProjectName.Text != project.Name) ProjectName.Text = project.Name;
        int bpm = project.TempoMap.Count == 0 ? 120 : (int)Math.Round(60_000_000d / project.TempoMap[0].UsPerQuarter);
        string bpmText = bpm.ToString(CultureInfo.InvariantCulture);
        if (BpmBox.Text != bpmText) BpmBox.Text = bpmText;
        var sig = project.TimeSignatureMap.Count > 0 ? project.TimeSignatureMap[0] : null;
        string sigText = sig == null ? "4/4" : $"{sig.Numerator}/{sig.Denominator}";
        if (!Equals(SignatureBox.SelectedItem, sigText)) SignatureBox.SelectedItem = sigText;
        string groupVoiceId = DetectGroupVoiceId(project);
        string gvLabel = GroupVoiceLabel(groupVoiceId);
        if (GroupVoiceName.Text != gvLabel) GroupVoiceName.Text = gvLabel;
        string tcText = project.Tracks.Count.ToString(CultureInfo.CurrentCulture);
        if (TrackCountText.Text != tcText) TrackCountText.Text = tcText;
        PianoRoll.Document = project; PianoRoll.ActiveTrack = project.Tracks[Math.Clamp(activeTrack, 0, project.Tracks.Count - 1)];
        Overview.SetScore(project);
        UpdateGrid(); RenderTracks(); UpdateStatus();
        updating = false;
        UpdateClock();
    }

    void UpdateStatus()
    {
        if (StatusText.Text != status) StatusText.Text = status;
        int noteCount = 0;
        for (int i = 0; i < project.Tracks.Count; i++) noteCount += project.Tracks[i].Notes.Count;
        int selected = PianoRoll.Selected.Count;
        EmptyScoreGuide.Visibility = noteCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        ArrangementGuide.Visibility = noteCount == 0 && project.Tracks.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        SetProjectCaption(noteCount, selected);
        PitchTools.IsEnabled = SelectionTools.IsEnabled = selected > 0;
        string title = "MiuMiusc Box — " + project.Name + (session.IsSnapshotDirty(history[historyIndex]) ? " *" : "");
        if (Title != title) Title = title;
        bool canUndo = historyIndex > 0, canRedo = historyIndex < history.Count - 1;
        NoteToolbar.Visibility = noteCount > 0 || canUndo || canRedo ? Visibility.Visible : Visibility.Collapsed;
        if (UndoButton.IsEnabled != canUndo) UndoButton.IsEnabled = canUndo;
        if (RedoButton.IsEnabled != canRedo) RedoButton.IsEnabled = canRedo;
    }

    void ToggleVelocityLane()
    {
        PianoRoll.ShowVelocityLane = !PianoRoll.ShowVelocityLane;
        SetToolState(VelocityLaneButton, PianoRoll.ShowVelocityLane);
        SetStatus(PianoRoll.ShowVelocityLane ? "已展开音符力度编辑栏（拖动底部柱条可绘制渐强/渐弱）" : "已收起音符力度编辑栏");
    }

    void SetStatus(string text) { CrashLog.Step(text); status = text; UpdateStatus(); }
    internal static string GroupVoiceLabel(string id) => VoiceCatalog.GroupVoiceLabel(id);

    void ChooseGroupVoice()
    {
        var track = project.Tracks[activeTrack];
        void Audition(string id)
        {
            var note = track.Notes.FirstOrDefault();
            var preview = new ProjectTrack
            {
                Program = track.Program, Channel = track.Channel, IsDrum = track.IsDrum,
                Voice = PresetVoiceForTrack(track, activeTrack, id)
            };
            if (id.StartsWith("preset:", StringComparison.Ordinal)) preview.PresetVoice = preview.Voice;
            int fallbackPitch = preview.IsDrum || preview.Channel == 9 ? 38 : 64;
            audio.Audition(preview, note?.Pitch ?? fallbackPitch, note?.Velocity ?? 96, 0.55, activeTrack, note?.Channel);
        }
        var picker = new GroupVoiceWindow(this, DetectGroupVoiceId(project), track.Name, Audition);
        if (picker.ShowDialog() == true && picker.ChosenId is string selected)
        {
            Change(() => ApplyGroupVoice(project, selected));
            SetStatus($"已应用总体音色 · {GroupVoiceLabel(selected)}");
        }
    }

    void UpdateGrid()
    {
        double[] fractions = [1, 0.5, 0.25, 0.125, 1d / 3, 2d / 3];
        PianoRoll.GridTicks = project.Ppq * fractions[Math.Clamp(GridBox.SelectedIndex, 0, fractions.Length - 1)];
        PianoRoll.Snap = SnapCheck.IsChecked == true;
    }

    static ImageSource? cachedAppIcon;
    internal static ImageSource? LoadEmbeddedAppIcon()
    {
        if (cachedAppIcon != null) return cachedAppIcon;
        try
        {
            using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("MusicBox.App.icon.ico");
            if (stream == null) return null;
            var mem = new MemoryStream();
            stream.CopyTo(mem);
            mem.Position = 0;
            // 图标文件自带 16 至 256 像素的各个尺寸，Windows 会从中选用合适的一张
            var decoder = new IconBitmapDecoder(mem, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var best = decoder.Frames.FirstOrDefault();
            if (best != null && best.CanFreeze) best.Freeze();
            cachedAppIcon = best;
            return best;
        }
        catch { return null; }
    }

    internal static string VoiceLabel(string? voiceId) => VoiceCatalog.VoiceLabel(voiceId);
    internal static string DetectGroupVoiceId(ProjectDocument doc) => VoiceCatalog.DetectGroupVoiceId(doc);
    static string PresetVoiceForTrack(ProjectTrack track, int index, string presetId) => VoiceCatalog.PresetVoiceForTrack(track, index, presetId);
    internal static void ApplyGroupVoice(ProjectDocument doc, string groupVoiceId) => VoiceCatalog.ApplyGroupVoice(doc, groupVoiceId);

    static void AppendTrackWithGroupVoice(ProjectDocument doc, ProjectTrack track)
    {
        string id = DetectGroupVoiceId(doc);
        if (id != "mixed")
        {
            track.Voice = PresetVoiceForTrack(track, doc.Tracks.Count, id);
            if (id.StartsWith("preset:", StringComparison.Ordinal))
            {
                if (doc.GroupVoicePreset == null)
                {
                    // Remember a uniquely inferred legacy arrangement without revoicing existing tracks.
                    foreach (var existing in doc.Tracks) existing.PresetVoice = existing.Voice;
                    doc.GroupVoicePreset = id;
                }
                track.PresetVoice = track.Voice;
            }
        }
        doc.Tracks.Add(track);
    }

    void ApplyBpm()
    {
        if (updating) return;
        if (!int.TryParse(BpmBox.Text, out int bpm) || bpm is < 30 or > 300) { BpmBox.Text = (project.TempoMap.Count == 0 ? 120 : 60_000_000 / project.TempoMap[0].UsPerQuarter).ToString(CultureInfo.InvariantCulture); return; }
        int tempo = (int)Math.Round(60_000_000d / bpm);
        if (project.TempoMap.Count == 0) Change(() => project.TempoMap.Add(new TempoChange { UsPerQuarter = tempo }));
        else if (project.TempoMap[0].UsPerQuarter != tempo) Change(() => project.TempoMap[0].UsPerQuarter = tempo);
    }

    void ApplySignature()
    {
        if (updating || SignatureBox.SelectedItem is not string text) return;
        var parts = text.Split('/'); int numerator = int.Parse(parts[0]), denominator = int.Parse(parts[1]);
        var current = project.TimeSignatureMap.FirstOrDefault();
        if (current != null && current.Numerator == numerator && current.Denominator == denominator) return;
        Change(() => { if (current == null) project.TimeSignatureMap.Add(new TimeSignatureChange { Numerator = numerator, Denominator = denominator }); else { current.Numerator = numerator; current.Denominator = denominator; } });
    }

    void DeleteSelected()
    {
        if (PianoRoll.Selected.Count == 0) return;
        Change(() => { foreach (var t in project.Tracks) t.Notes.RemoveAll(n => PianoRoll.Selected.Contains(n)); PianoRoll.Selected.Clear(); });
    }

    void Copy()
    {
        clipboard.Clear();
        foreach (var n in PianoRoll.Selected) clipboard.Add(CloneNote(n));
        SetStatus($"已复制 {clipboard.Count} 个音符");
    }

    static ProjectNote CloneNote(ProjectNote n) => new() { Tick = n.Tick, Duration = n.Duration, Pitch = n.Pitch, Velocity = n.Velocity, Channel = n.Channel, Extra = n.Extra?.ToDictionary(pair => pair.Key, pair => pair.Value.Clone()) };
    void Paste(bool atPlayhead)
    {
        if (clipboard.Count == 0) return;
        Change(() =>
        {
            double first = clipboard.Min(n => n.Tick), offset = atPlayhead ? ProjectTiming.SecondsToTick(project, audio.Position) - first : PianoRoll.GridTicks;
            PianoRoll.Selected.Clear();
            foreach (var source in clipboard) { var copy = CloneNote(source); copy.Tick = Math.Max(0, copy.Tick + offset); project.Tracks[activeTrack].Notes.Add(copy); PianoRoll.Selected.Add(copy); }
        });
    }
    void Duplicate() { Copy(); Paste(false); }

    async Task OpenDialog()
    {
        var dialog = new OpenFileDialog { Filter = ScoreFile.OpenFilter };
        if (dialog.ShowDialog(this) == true) await OpenFile(dialog.FileName);
    }

    async Task OpenFile(string path)
    {
        if (transitioning || closeApproved) return;
        long request = ++openRequest;
        var previousSession = session;
        try
        {
            var (loaded, normalized) = await ScoreFile.LoadAsync(path);
            if (request != openRequest || previousSession != session || closeApproved) return;
            bool nativeProject = Path.GetExtension(path).Equals(".mbxnext", StringComparison.OrdinalIgnoreCase) && !normalized;
            if (await SwitchProject(loaded, !nativeProject, nativeProject ? path : null))
                SetStatus("已打开 " + Path.GetFileName(path) + (normalized ? " · 已转换时间基准，请另存工程" : ""));
        }
        catch (Exception ex)
        {
            if (request == openRequest && previousSession == session && !closeApproved)
                WindowChrome.ShowAlert(this, ex.Message, "无法打开");
        }
    }

    async Task<bool> SaveProject()
    {
        Keyboard.ClearFocus();
        var savingSession = session;
        string? path = savingSession.ProjectPath;
        if (path == null)
        {
            var dialog = new SaveFileDialog { Filter = "MiuMiusc Box 工程|*.mbxnext", FileName = project.Name + ".mbxnext", AddExtension = true };
            if (dialog.ShowDialog(this) != true) return false;
            path = dialog.FileName;
        }
        try
        {
            bool clean = await savingSession.SaveAsync(path);
            if (!ReferenceEquals(session, savingSession)) return false;
            SetStatus(clean ? "工程已保存" : "已保存，但仍有新的更改");
            return clean;
        }
        catch (Exception ex) { WindowChrome.ShowAlert(this, ex.Message, "保存失败"); return false; }
    }

    async Task<bool> ConfirmDiscard()
    {
        Keyboard.ClearFocus();
        if (!session.IsDirty) return true;
        var answer = WindowChrome.ShowConfirm(this, $"要保存对「{project.Name}」的更改吗？", "保存工程", allowCancel: true);
        return answer == MessageBoxResult.No || (answer == MessageBoxResult.Yes && await SaveProject() && !session.IsDirty);
    }

    async Task ExportMidi()
    {
        var dialog = new SaveFileDialog { Filter = "MIDI 文件|*.mid", FileName = project.Name + ".mid" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var export = project.Smpte == null ? project : MidiFile.ConvertSmpteToPpq(project);
            byte[] bytes = MidiFile.Write(export);
            string target = Path.GetFullPath(dialog.FileName);
            string temporary = Path.Combine(Path.GetDirectoryName(target)!, ".musicbox-" + Guid.NewGuid().ToString("N") + ".tmp");
            try { await File.WriteAllBytesAsync(temporary, bytes); if (File.Exists(target)) File.Replace(temporary, target, null); else File.Move(temporary, target); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            SetStatus(project.Smpte == null ? "MIDI 已导出" : "MIDI 已转换为 PPQ 并导出");
        }
        catch (Exception ex) { WindowChrome.ShowAlert(this, ex.Message, "导出失败"); }
    }

    async Task SaveRecovery()
    {
        var savingSession = session;
        try { await savingSession.SaveRecoverySnapshotAsync(history[historyIndex]); }
        catch (Exception ex) { SetStatus("自动恢复保存失败：" + ex.Message); }
    }

    async Task RestoreRecovery()
    {
        try
        {
            if (!Directory.Exists(recoveryDirectory)) return;
            string? recoveryPath = Directory.EnumerateFiles(recoveryDirectory, "recovery*.mbxnext")
                .Where(path => !string.Equals(path, session.RecoveryPath, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (recoveryPath == null) return;
            if (WindowChrome.ShowConfirm(this, "发现上次的自动恢复工程，是否立即恢复并打开？", "恢复工程") != MessageBoxResult.Yes) return;
            var recovered = await ProjectFiles.LoadAsync(recoveryPath);
            if (recovered.Smpte != null) recovered = MidiFile.ConvertSmpteToPpq(recovered);
            if (await SwitchProject(recovered, true)) SetStatus("已恢复工程，请另存");
        }
        catch (Exception ex) { WindowChrome.ShowAlert(this, ex.Message, "恢复失败"); }
    }

    async Task NewProject()
    {
        if (await SwitchProject(ProjectDocument.CreateEmpty(), false)) SetStatus("新工程");
    }

    async Task<bool> SwitchProject(ProjectDocument loaded, bool needsSave, string? path = null)
    {
        if (transitioning) return false;
        transitioning = true;
        try
        {
            ProjectFiles.Validate(loaded);
            if (!await ConfirmDiscard()) return false;
            IsEnabled = false;
            recoveryTimer.Stop();
            await session.CloseRecoveryAsync();
            Adopt(loaded, needsSave, path);
            return true;
        }
        catch (Exception ex)
        {
            if (session.IsDirty && !testing) { recoveryTimer.Stop(); recoveryTimer.Start(); }
            WindowChrome.ShowAlert(this, ex.Message, "无法切换工程");
            return false;
        }
        finally { IsEnabled = true; transitioning = false; }
    }

    async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (exporting) { e.Cancel = true; SetStatus("正在导出音频，请等待完成"); return; }
        StopPreview();
        if (testing) { ReleaseDebugMonitor(true); SuspendClock(); recoveryTimer.Stop(); audio.Dispose(); return; }
        if (closeApproved)
        {
            ReleaseDebugMonitor(true);
            SuspendClock(); recoveryTimer.Stop();
            SaveWindowBounds();
            audio.Dispose();
            return;
        }
        e.Cancel = true;
        if (transitioning) return;
        transitioning = true;
        try
        {
            // Let WPF finish cancelling this close before a dialog or another Close() is issued.
            await Task.Yield();
            if (!await ConfirmDiscard()) return;
            IsEnabled = false;
            recoveryTimer.Stop();
            await session.CloseRecoveryAsync();
            closeApproved = true;
            IsEnabled = true;
            Close();
        }
        catch (Exception ex)
        {
            if (session.IsDirty) { recoveryTimer.Stop(); recoveryTimer.Start(); }
            WindowChrome.ShowAlert(this, ex.Message, "无法关闭工程");
        }
        finally { IsEnabled = true; transitioning = false; }
    }

    async void OnShortcut(object sender, KeyEventArgs e)
    {
        if (pendingSeek.HasValue && e.Key is not (Key.None or Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl))
        {
            CancelScrub();
            if (e.Key == Key.Escape) { e.Handled = true; return; }
        }
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (openFlyout != null && ((ctrl && e.Key is Key.S or Key.O or Key.N or Key.OemComma) || e.Key is Key.F11 or Key.F3 or Key.F1))
            CloseFlyout(true);
        if (ctrl && e.Key == Key.S) { e.Handled = true; await SaveProject(); return; }
        if (ctrl && e.Key == Key.O) { e.Handled = true; await OpenDialog(); return; }
        if (ctrl && e.Key == Key.N) { e.Handled = true; await NewProject(); return; }
        if (ctrl && e.Key == Key.OemComma) { e.Handled = true; ShowPreferences(); return; }
        if (e.Key == Key.F11) { ShowStage(); e.Handled = true; return; }
        if (e.Key == Key.F3) { ToggleDebugOverlay(); e.Handled = true; return; }
        if (e.Key == Key.F1) { ShowHelp(); e.Handled = true; return; }
        if (HandleArrangementShortcut(e, ctrl, shift)) return;
        if (e.Key == Key.Space && Keyboard.FocusedElement is not TextBox and not ComboBoxItem and not CheckBox && !(Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }))
        {
            TogglePlay();
            e.Handled = true;
            return;
        }
        if (Keyboard.FocusedElement is TextBox or ComboBox or Slider) return;
        if (ctrl && e.Key == Key.Z) { if (shift) Redo(); else Undo(); }
        else if (ctrl && e.Key == Key.Y) Redo();
        else if (ctrl && e.Key == Key.C) Copy();
        else if (ctrl && e.Key == Key.V) Paste(true);
        else if (ctrl && e.Key == Key.D) Duplicate();
        else if (ctrl && e.Key == Key.A) { PianoRoll.Selected.Clear(); foreach (var n in project.Tracks.SelectMany(t => t.Notes)) PianoRoll.Selected.Add(n); PianoRoll.InvalidateVisual(); UpdateStatus(); }
        else if (e.Key == Key.Delete) DeleteSelected();
        else if (e.Key == Key.Up) Transpose(shift ? 12 : 1);
        else if (e.Key == Key.Down) Transpose(shift ? -12 : -1);
        else if (e.Key == Key.Left || e.Key == Key.Right) ChangeSelected(n => n.Tick = Math.Max(0, n.Tick + (e.Key == Key.Left ? -1 : 1) * (shift ? project.Ppq : PianoRoll.GridTicks)));
        else if (e.Key == Key.Q) ChangeSelected(n => n.Tick = Math.Round(n.Tick / PianoRoll.GridTicks) * PianoRoll.GridTicks);
        else if (!ctrl && e.Key == Key.V) ToggleVelocityLane();
        else if (e.Key is Key.OemPlus or Key.Add) ChangeSelected(n => n.Velocity = Math.Clamp(n.Velocity + 8, 1, 127));
        else if (e.Key is Key.OemMinus or Key.Subtract) ChangeSelected(n => n.Velocity = Math.Clamp(n.Velocity - 8, 1, 127));
        else if (e.Key == Key.Home) { audio.Seek(0); UpdateClock(); }
        else if (e.Key == Key.Escape && PianoRoll.Selected.Count > 0) { PianoRoll.Selected.Clear(); PianoRoll.InvalidateVisual(); UpdateStatus(); }
        else return;
        e.Handled = true;
    }
}
