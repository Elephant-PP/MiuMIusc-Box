using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MusicBox.App;

/// <summary>
/// 音乐工作台的分栏首选项。
/// 左侧毛玻璃导航栏切换四大专题（外观与分辨率 / 图形与舞台 / 性能与监控 / 编曲与走带），右侧宽敞无裁切展示全部画面调试项。
/// </summary>
public sealed class PreferencesWindow : Window
{
    readonly AppSettings settings;
    readonly Action<bool> onApplyLive;

    readonly Button[] navButtons = new Button[4];
    readonly UIElement[] pages = new UIElement[4];
    readonly TextBlock pageTitleText;
    readonly TextBlock pageSubtitleText;
    readonly Border pageHost;
    readonly ScrollViewer pageScroll;
    readonly StackPanel navStack = new();
    readonly Border navMark = new() { CornerRadius = new CornerRadius(17), VerticalAlignment = VerticalAlignment.Top };
    readonly TranslateTransform navPlace = new();
    int activeTab = -1;

    /// <summary>内容根（客户区）。窗口 ActualWidth/ActualHeight 含标题栏与边框，
    /// 离屏渲染要按内容根尺寸取，否则底部会多出一条透明带。</summary>
    public Grid ContentRoot { get; private set; } = null!;

    readonly ComboBox themeCombo;
    readonly Border[] themeSwatches = new Border[5];
    readonly ComboBox resolutionCombo;
    readonly TextBox widthBox;
    readonly TextBox heightBox;
    readonly CheckBox maxCheck;
    readonly ComboBox stageWindowModeCombo;

    readonly ComboBox stageFpsCombo;
    readonly ComboBox renderQualityCombo;
    readonly ComboBox particleDensityCombo;
    readonly ComboBox glassModeCombo;
    readonly ComboBox glassGlowCombo;
    readonly CheckBox stageWaterfallCheck;
    readonly CheckBox softwareRenderCheck;

    readonly CheckBox debugOverlayCheck;
    readonly ComboBox debugRefreshCombo;

    readonly ComboBox gridCombo;
    readonly Slider velSlider;
    readonly TextBlock velValueText;
    readonly CheckBox snapCheck;
    readonly CheckBox followCheck;
    readonly CheckBox loopCheck;
    readonly CheckBox autoSaveCheck;

    bool syncingResolution;
    bool syncingTheme;

    // Each section has a coloured tile, as in the system's own settings.
    static readonly (string Title, string Sub, Glyph Icon, string Color)[] NavSpecs =
    [
        ("外观与分辨率", "配色、窗口尺寸与舞台显示方式", Glyph.Display, "#0088FF"),
        ("图形与舞台", "帧率、画质与舞台效果", Glyph.Sparkles, "#6155F5"),
        ("性能与监控", "F3 性能监视器", Glyph.Pulse, "#30B350"),
        ("编曲与走带", "网格、力度与播放习惯", Glyph.Notes, "#FF2D55")
    ];

    static readonly (string HexA, string HexB, string Name)[] SwatchPalettes =
    [
        ("#F5F5F7", "#075DBA", "浅色"),
        ("#171719", "#8DC5FF", "深色"),
        ("#FBF8F4", "#934B14", "暖砂"),
        ("#1C232B", "#4AA8E8", "雾蓝"),
        ("#202022", "#B0B0B5", "石墨")
    ];

    public bool Saved { get; private set; }

    public PreferencesWindow(MainWindow owner, AppSettings settings, Action<bool> onApplyLive)
    {
        this.settings = settings;
        this.onApplyLive = onApplyLive;

        Owner = owner;
        Title = "首选项 · MiuMiusc Box";
        Width = Math.Min(704, SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(540, SystemParameters.WorkArea.Height - 32);
        MinWidth = 600;
        MinHeight = 460;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = owner.FontFamily;
        FontWeight = FontWeights.Medium;
        System.Windows.Documents.Typography.SetNumeralAlignment(this, FontNumeralAlignment.Tabular);
        FontSize = 13;
        ResizeMode = ResizeMode.CanResize;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        SetResourceReference(BackgroundProperty, "StudioEditorFill");
        SetResourceReference(ForegroundProperty, "TextBrush");
        WindowChrome.ShowWhenDrawn(this);
        WindowChrome.Apply(this, MainWindow.IsLightTheme);

        var root = new Grid();
        ContentRoot = root;

        var shellGrid = new Grid();
        shellGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        shellGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var sidebarCard = new Border
        {
            Padding = new Thickness(12, 20, 12, 14),
            BorderThickness = new Thickness(0, 0, 1, 0)
        };
        sidebarCard.SetResourceReference(Border.BackgroundProperty, "DialogSidebarFill");
        sidebarCard.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
        var sideDock = new DockPanel();
        var title = new TextBlock
        {
            Text = "首选项", FontSize = 20, FontWeight = FontWeights.Bold, Margin = new Thickness(5, 0, 0, 18)
        };
        DockPanel.SetDock(title, Dock.Top);
        sideDock.Children.Add(title);
        var resetBtn = new Button
        {
            Content = "恢复默认",
            Margin = new Thickness(2, 8, 2, 0),
            Padding = new Thickness(10, 5, 10, 5),
            FontSize = 12,
            ToolTip = "恢复所有默认设置"
        };
        resetBtn.Click += (_, _) => ResetToDefaults();
        DockPanel.SetDock(resetBtn, Dock.Bottom);
        sideDock.Children.Add(resetBtn);

        for (int i = 0; i < NavSpecs.Length; i++)
        {
            int idx = i;
            var icon = new Tile
            {
                Width = 22, Height = 22, Radius = 5.5, Margin = new Thickness(0, 0, 9, 0),
                Fill = SystemParameters.HighContrast ? SystemColors.WindowTextBrush
                    : (Brush)new BrushConverter().ConvertFromInvariantString(NavSpecs[i].Color)!,
                Child = new Symbol
                {
                    Glyph = NavSpecs[i].Icon, Size = 15,
                    Foreground = SystemParameters.HighContrast ? SystemColors.WindowBrush : Brushes.White
                }
            };
            var rowPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            rowPanel.Children.Add(icon);
            rowPanel.Children.Add(new TextBlock { Text = NavSpecs[i].Title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });

            var navBtn = new Button
            {
                Content = rowPanel,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 4),
                MinHeight = 34
            };
            AutomationProperties.SetName(navBtn, NavSpecs[i].Title);
            navBtn.Click += (_, _) => SelectTab(idx);
            navButtons[i] = navBtn;
            navStack.Children.Add(navBtn);
        }
        navMark.RenderTransform = navPlace;
        navStack.SizeChanged += (_, _) => PlaceNavMark(false);
        var nav = new Grid();
        nav.Children.Add(navMark);
        nav.Children.Add(navStack);
        sideDock.Children.Add(nav);
        sidebarCard.Child = sideDock;
        shellGrid.Children.Add(sidebarCard);

        var rightCard = new Border { Padding = new Thickness(22, 18, 22, 14) };
        Grid.SetColumn(rightCard, 1);
        var rightDock = new DockPanel();

        // 右侧顶部页眉
        var headerStack = new StackPanel { Margin = new Thickness(2, 0, 2, 12) };
        pageTitleText = new TextBlock { FontSize = 22, FontWeight = FontWeights.Bold };
        pageSubtitleText = new TextBlock { FontSize = 11.8, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        pageSubtitleText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        headerStack.Children.Add(pageTitleText);
        headerStack.Children.Add(pageSubtitleText);
        DockPanel.SetDock(headerStack, Dock.Top);
        rightDock.Children.Add(headerStack);

        // 右侧底部确认/取消动作条
        var footerPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var cancelBtn = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(16, 5, 16, 5) };
        var saveBtn = new Button
        {
            Content = "完成",
            IsDefault = true,
            Style = Application.Current?.TryFindResource("PrimaryButton") as Style,
            Padding = new Thickness(18, 5, 18, 5),
            Margin = new Thickness(0)
        };
        saveBtn.Click += (_, _) => CommitAndClose();
        footerPanel.Children.Add(cancelBtn);
        footerPanel.Children.Add(saveBtn);
        DockPanel.SetDock(footerPanel, Dock.Bottom);
        rightDock.Children.Add(footerPanel);

        // ---------------- Page 0: 外观与分辨率 ----------------
        var rows0 = new StackPanel();

        // 5 套主题可视化色板快选
        themeCombo = new ComboBox { ItemsSource = MainWindow.UiThemeNames, SelectedIndex = Math.Clamp(settings.ThemeIndex, 0, MainWindow.UiThemeNames.Length - 1), Width = 124, Margin = new Thickness(10, 0, 0, 0) };
        AutomationProperties.SetName(themeCombo, "界面外观");
        var swatchBar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int t = 0; t < 5; t++)
        {
            int tIdx = t;
            var paper = (Color)ColorConverter.ConvertFromString(SwatchPalettes[t].HexA);
            var ink = (Color)ColorConverter.ConvertFromString(SwatchPalettes[t].HexB);
            var fill = new LinearGradientBrush(paper, ink, 90);
            fill.GradientStops.Add(new GradientStop(paper, 0.72));
            fill.GradientStops.Add(new GradientStop(ink, 0.72));
            fill.Freeze();
            var sw = new Border
            {
                Width = 26,
                Height = 20,
                CornerRadius = new CornerRadius(6),
                Background = fill,
                BorderThickness = new Thickness(1)
            };
            var choose = new Button { Content = sw, Padding = new Thickness(1), Margin = new Thickness(0),
                MinWidth = 28, MinHeight = 28, BorderThickness = new Thickness(0), ToolTip = SwatchPalettes[t].Name,
                Style = TryFindResource("SegmentedButton") as Style };
            AutomationProperties.SetName(choose, $"使用{SwatchPalettes[t].Name}外观");
            choose.Click += (_, _) => themeCombo.SelectedIndex = tIdx;
            themeSwatches[t] = sw;
            swatchBar.Children.Add(choose);
        }
        var themeCtrl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        themeCtrl.Children.Add(swatchBar);
        themeCtrl.Children.Add(themeCombo);
        AddRow(rows0, "外观", "界面外观配色", themeCtrl, true);

        var presetLabels = AppSettings.ResolutionPresets.Select(p => p.Label).Concat(["自定义窗口分辨率"]).ToArray();
        resolutionCombo = new ComboBox { ItemsSource = presetLabels, Width = 228, Margin = new Thickness(0) };
        AutomationProperties.SetName(resolutionCombo, "画面分辨率预设");
        AddRow(rows0, "窗口尺寸", "常用尺寸或自定义", resolutionCombo);

        var customResPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        widthBox = new TextBox { Width = 60, HorizontalContentAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.Bold, Text = settings.WindowWidth.ToString(CultureInfo.InvariantCulture) };
        heightBox = new TextBox { Width = 60, HorizontalContentAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.Bold, Text = settings.WindowHeight.ToString(CultureInfo.InvariantCulture) };
        AutomationProperties.SetName(widthBox, "窗口宽度像素");
        AutomationProperties.SetName(heightBox, "窗口高度像素");
        var applySizeBtn = new Button { Content = "立即应用", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0), FontSize = 11.8, ToolTip = "立即缩放并居中主窗口" };
        applySizeBtn.Click += (_, _) => ApplyCustomSizePreview();
        customResPanel.Children.Add(widthBox);
        customResPanel.Children.Add(new TextBlock { Text = " × ", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 });
        customResPanel.Children.Add(heightBox);
        customResPanel.Children.Add(new TextBlock { Text = " px", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.65, FontSize = 11.2 });
        customResPanel.Children.Add(applySizeBtn);
        AddRow(rows0, "自定义尺寸", "最小 820 × 540", customResPanel);

        stageWindowModeCombo = new ComboBox
        {
            ItemsSource = new[] { "全屏 (默认)", "窗口 (使用上方尺寸)" },
            SelectedIndex = Math.Clamp(settings.StageWindowedMode, 0, 1),
            Width = 228,
            Margin = new Thickness(0)
        };
        AutomationProperties.SetName(stageWindowModeCombo, "演出舞台显示模式");
        AddRow(rows0, "演出舞台", "全屏或窗口显示", stageWindowModeCombo);

        maxCheck = new GlassSwitch { IsChecked = settings.Maximize, Margin = new Thickness(0) };
        AddRow(rows0, "启动时最大化", "下次启动时铺满屏幕", maxCheck);
        pages[0] = rows0;

        // ---------------- Page 1: 图形与舞台 ----------------
        var rows1 = new StackPanel();

        stageFpsCombo = new ComboBox
        {
            ItemsSource = new[] { "30 FPS", "40 FPS", "60 FPS (推荐)", "120 FPS", "跟随显示器" },
            SelectedIndex = Math.Clamp(settings.StageFpsIndex, 0, 4),
            Width = 216,
            Margin = new Thickness(0)
        };
        AutomationProperties.SetName(stageFpsCombo, "舞台目标帧率上限");
        AddRow(rows1, "帧率上限", "演出舞台与电平动画", stageFpsCombo, true);

        renderQualityCombo = new ComboBox
        {
            ItemsSource = new[] { "高", "标准", "性能优先" },
            SelectedIndex = Math.Clamp(settings.RenderQualityIndex, 0, 2),
            Width = 216,
            Margin = new Thickness(0)
        };
        AutomationProperties.SetName(renderQualityCombo, "抗锯齿与图像采样精度");
        AddRow(rows1, "画质", "边缘平滑与图片采样", renderQualityCombo);

        particleDensityCombo = new ComboBox
        {
            ItemsSource = new[] { "关闭", "少", "标准", "多" },
            SelectedIndex = Math.Clamp(settings.ParticleDensityIndex, 0, 3),
            Width = 186,
            Margin = new Thickness(0)
        };
        AutomationProperties.SetName(particleDensityCombo, "舞台粒子密度");
        AddRow(rows1, "粒子效果", SystemParameters.HighContrast || !SystemParameters.ClientAreaAnimation
            ? "当前系统设置已暂停动态效果" : "随音符力度变化，独立于瀑布显示", particleDensityCombo);

        glassModeCombo = new ComboBox
        {
            ItemsSource = new[] { "跟随系统", "开启", "关闭" },
            SelectedIndex = settings.GlassModeIndex,
            Width = 186,
            Margin = new Thickness(0)
        };
        AutomationProperties.SetName(glassModeCombo, "玻璃材质");
        AddRow(rows1, "玻璃材质", "播放栏与搜索框的背景折射", glassModeCombo);

        glassGlowCombo = new ComboBox
        {
            ItemsSource = new[] { "弱", "标准", "强" },
            SelectedIndex = Math.Clamp(settings.GlassGlowIndex, 0, 2),
            Width = 186,
            Margin = new Thickness(0)
        };
        AutomationProperties.SetName(glassGlowCombo, "液态玻璃光效强度");
        AddRow(rows1, "背景环境色", "玻璃面板后方的柔和色彩", glassGlowCombo);

        stageWaterfallCheck = new GlassSwitch { IsChecked = settings.StageWaterfallDefault, Margin = new Thickness(0) };
        AddRow(rows1, "默认显示音符流", "进入舞台时显示下落音符", stageWaterfallCheck);

        softwareRenderCheck = new GlassSwitch { IsChecked = settings.SoftwareRender, Margin = new Thickness(0) };
        AddRow(rows1, "软件渲染", "仅在显示异常时开启", softwareRenderCheck);
        pages[1] = rows1;

        // ---------------- Page 2: 性能与监控 (F3) ----------------
        var page2Stack = new StackPanel();
        var rows2 = new StackPanel();

        debugOverlayCheck = new GlassSwitch { IsChecked = settings.ShowDebugOverlay, Margin = new Thickness(0) };
        AutomationProperties.SetName(debugOverlayCheck, "开启实时性能调试表单");
        AddRow(rows2, "显示性能监视器", "帧率、CPU、GPU、内存与显存 (F3)", debugOverlayCheck, true);

        debugRefreshCombo = new ComboBox
        {
            ItemsSource = new[] { "0.25 秒", "0.5 秒", "1 秒" },
            SelectedIndex = Math.Clamp(settings.DebugRefreshIndex, 0, 2),
            Width = 186,
            Margin = new Thickness(0)
        };
        AutomationProperties.SetName(debugRefreshCombo, "硬件遥测刷新间隔");
        AddRow(rows2, "刷新间隔", "数值更新频率", debugRefreshCombo);
        page2Stack.Children.Add(rows2);

        var hwStack = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
        // Adapter enumeration is only needed when this page first appears.
        hwStack.Loaded += (_, _) =>
        {
            if (hwStack.Children.Count == 0) PopulateHardwareSummary(hwStack, owner);
        };
        page2Stack.Children.Add(hwStack);
        pages[2] = page2Stack;

        // ---------------- Page 3: 编曲与走带 ----------------
        var rows3 = new StackPanel();

        gridCombo = new ComboBox
        {
            ItemsSource = new[] { "1/4", "1/8", "1/16", "1/32", "1/8 三连", "1/4 三连" },
            SelectedIndex = Math.Clamp(settings.GridIndex, 0, 5),
            Width = 140,
            Margin = new Thickness(0)
        };
        AutomationProperties.SetName(gridCombo, "默认量化网格");
        AddRow(rows3, "默认网格", "新建工程时使用", gridCombo, true);

        var velWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        velSlider = new Slider { Minimum = 1, Maximum = 127, Value = settings.DefaultVelocity, Width = 142 };
        AutomationProperties.SetName(velSlider, "画笔默认力度");
        velValueText = new TextBlock
        {
            Text = settings.DefaultVelocity.ToString(CultureInfo.InvariantCulture),
            FontWeight = FontWeights.Bold,
            Width = 30,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        velSlider.ValueChanged += (_, _) => velValueText.Text = ((int)Math.Round(velSlider.Value)).ToString(CultureInfo.InvariantCulture);
        velWrap.Children.Add(velSlider);
        velWrap.Children.Add(velValueText);
        AddRow(rows3, "默认力度", "新建音符的力度 (1–127)", velWrap);

        snapCheck = new GlassSwitch { IsChecked = settings.Snap, Margin = new Thickness(0) };
        AddRow(rows3, "网格吸附", "创建或拖动音符时对齐网格", snapCheck);

        followCheck = new GlassSwitch { IsChecked = settings.Follow, Margin = new Thickness(0) };
        AddRow(rows3, "跟随播放头", "播放时自动滚动卷帘", followCheck);

        loopCheck = new GlassSwitch { IsChecked = settings.LoopDefault, Margin = new Thickness(0) };
        AddRow(rows3, "默认循环", "播放到结尾后从头开始", loopCheck);

        autoSaveCheck = new GlassSwitch { IsChecked = settings.AutoSave, Margin = new Thickness(0) };
        AddRow(rows3, "自动恢复", "意外退出后可恢复未保存的更改", autoSaveCheck);
        pages[3] = rows3;

        pageHost = new Border();
        // The bar sits in the window margin, so controls keep one right edge on every page.
        const double gutter = 14;
        pageScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, -gutter, 0),
            Content = pageHost
        };
        pageHost.Margin = new Thickness(0, 0, gutter, 0);
        pageScroll.ScrollChanged += (_, _) =>
            pageHost.Margin = new Thickness(0, 0, pageScroll.ExtentWidth > 0 ? gutter - (pageScroll.ActualWidth - pageScroll.ViewportWidth) : gutter, 0);
        rightDock.Children.Add(pageScroll);

        rightCard.Child = rightDock;
        shellGrid.Children.Add(rightCard);

        root.Children.Add(new FrostedPanel { IsHitTestVisible = false });
        root.Children.Add(shellGrid);
        Content = root;

        SyncPresetFromBoxes();
        UpdateSwatchSelection();
        SelectTab(0);

        resolutionCombo.SelectionChanged += (_, _) =>
        {
            if (syncingResolution) return;
            int idx = resolutionCombo.SelectedIndex;
            if (idx >= 0 && idx < AppSettings.ResolutionPresets.Length)
            {
                syncingResolution = true;
                var p = AppSettings.ResolutionPresets[idx];
                widthBox.Text = p.Width.ToString(CultureInfo.InvariantCulture);
                heightBox.Text = p.Height.ToString(CultureInfo.InvariantCulture);
                syncingResolution = false;
            }
        };
        widthBox.TextChanged += (_, _) => { if (!syncingResolution) SyncPresetFromBoxes(); };
        heightBox.TextChanged += (_, _) => { if (!syncingResolution) SyncPresetFromBoxes(); };

        themeCombo.SelectionChanged += (_, _) =>
        {
            if (syncingTheme || themeCombo.SelectedIndex < 0) return;
            settings.ThemeIndex = themeCombo.SelectedIndex;
            UpdateSwatchSelection();
            onApplyLive(false);
            WindowChrome.Apply(this, MainWindow.IsLightTheme);
            RefreshNavStyles();
        };
    }

    static async void PopulateHardwareSummary(StackPanel hwStack, MainWindow owner)
    {
        var wa = SystemParameters.WorkArea;
        double dpiScale = VisualTreeHelper.GetDpi(owner).PixelsPerDip;
        hwStack.Children.Add(new TextBlock { Text = "本机信息", FontSize = 14, FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 5) });
        // The first reading takes almost half a second, so the page opens without waiting for it.
        var hwSnap = await System.Threading.Tasks.Task.Run(DiagnosticsMonitor.Shared.SampleNow);
        string vramSummary = hwSnap.AdapterVramTotalMb >= 128 ? $"{hwSnap.AdapterVramTotalMb / 1024.0:0.0} GB 专用显存" : "共享显存架构";
        string ramSummary = hwSnap.SystemRamTotalGb > 0.5 ? $"{hwSnap.SystemRamTotalGb:0.0} GB 物理内存" : "已检测系统内存";
        string[] hwLines =
        [
            $"显卡适配器：{hwSnap.GpuName}  ({vramSummary})",
            $"桌面工作区：{(int)wa.Width} × {(int)wa.Height}  (DPI 缩放 {dpiScale * 100:0}% · DirectX Tier {RenderCapability.Tier >> 16})",
            $"处理器内存：{Environment.ProcessorCount} 逻辑核心  ·  {ramSummary}  ·  当前进程 {hwSnap.AppWorkingSetMb:0} MB"
        ];
        foreach (string line in hwLines)
        {
            var tb = new TextBlock { Text = line, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 2), TextWrapping = TextWrapping.Wrap };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            hwStack.Children.Add(tb);
            Motion.Enter(tb, 0);
        }
    }
    static void AddRow(StackPanel host, string title, string subtitle, FrameworkElement control, bool isFirst = false)
    {
        if (!isFirst)
        {
            var sep = new Border { Height = 1 };
            sep.SetResourceReference(Border.BackgroundProperty, "HairlineBrush");
            host.Children.Add(sep);
        }

        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 8) };
        control.VerticalAlignment = VerticalAlignment.Center;
        if (control is Control && string.IsNullOrEmpty(AutomationProperties.GetName(control)))
            AutomationProperties.SetName(control, title);
        DockPanel.SetDock(control, Dock.Right);
        row.Children.Add(control);

        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        labels.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.Medium });
        var sub = new TextBlock { Text = subtitle, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        labels.Children.Add(sub);
        row.Children.Add(labels);
        host.Children.Add(row);
    }

    void SelectTab(int index)
    {
        index = Math.Clamp(index, 0, pages.Length - 1);
        if (index == activeTab) return;
        int from = activeTab;
        activeTab = index;
        pageTitleText.Text = NavSpecs[activeTab].Title;
        pageSubtitleText.Text = NavSpecs[activeTab].Sub;
        pageHost.Child = pages[activeTab];
        pageScroll.ScrollToTop();
        RefreshNavStyles();
        PlaceNavMark(true);
        // Pages follow the order of the list beside them.
        Motion.Enter(pageHost, 0, index > from ? 14 : -14);
    }

    void PlaceNavMark(bool animate)
    {
        var button = navButtons[activeTab];
        if (button.ActualHeight < 1) return;
        navMark.Height = button.ActualHeight;
        Motion.To(navPlace, TranslateTransform.YProperty, button.TranslatePoint(default, navStack).Y, Spring.Snappy, animate && IsLoaded);
    }

    void RefreshNavStyles()
    {
        // A quiet fill, as in the voice library. The solid capsule belongs to the main action.
        bool contrast = SystemParameters.HighContrast;
        navMark.SetResourceReference(Border.BackgroundProperty, contrast ? "GlassAccentFill" : "StudioVoiceFill");
        for (int i = 0; i < navButtons.Length; i++)
        {
            bool selected = i == activeTab;
            navButtons[i].FontWeight = selected ? FontWeights.SemiBold : FontWeights.Medium;
            navButtons[i].SetResourceReference(ForegroundProperty, contrast && selected ? "OnAccentBrush" : "TextBrush");
        }
    }

    void UpdateSwatchSelection()
    {
        int sel = Math.Clamp(themeCombo.SelectedIndex, 0, themeSwatches.Length - 1);
        for (int i = 0; i < themeSwatches.Length; i++)
        {
            themeSwatches[i].BorderThickness = new Thickness(i == sel ? 2.5 : 1);
            if (i == sel) themeSwatches[i].SetResourceReference(Border.BorderBrushProperty, "TextBrush");
            else themeSwatches[i].SetResourceReference(Border.BorderBrushProperty, "ButtonRim");
        }
    }

    void SyncPresetFromBoxes()
    {
        syncingResolution = true;
        int match = AppSettings.ResolutionPresets.Length;
        if (int.TryParse(widthBox.Text, out int w) && int.TryParse(heightBox.Text, out int h))
        {
            for (int i = 0; i < AppSettings.ResolutionPresets.Length; i++)
            {
                if (AppSettings.ResolutionPresets[i].Width == w && AppSettings.ResolutionPresets[i].Height == h)
                {
                    match = i;
                    break;
                }
            }
        }
        resolutionCombo.SelectedIndex = match;
        syncingResolution = false;
    }

    (int Width, int Height) ParseTargetResolution()
    {
        int w = int.TryParse(widthBox.Text.Trim(), out int pw) ? Math.Clamp(pw, 820, 3840) : settings.WindowWidth;
        int h = int.TryParse(heightBox.Text.Trim(), out int ph) ? Math.Clamp(ph, 540, 2160) : settings.WindowHeight;
        return (w, h);
    }

    void ApplyCustomSizePreview()
    {
        var (w, h) = ParseTargetResolution();
        widthBox.Text = w.ToString(CultureInfo.InvariantCulture);
        heightBox.Text = h.ToString(CultureInfo.InvariantCulture);
        settings.WindowWidth = w;
        settings.WindowHeight = h;
        settings.Maximize = false;
        maxCheck.IsChecked = false;
        onApplyLive(true);
    }

    void ResetToDefaults()
    {
        syncingTheme = true;
        themeCombo.SelectedIndex = 0;
        syncingTheme = false;
        settings.ThemeIndex = 0;
        UpdateSwatchSelection();
        onApplyLive(false);
        WindowChrome.Apply(this, MainWindow.IsLightTheme);
        RefreshNavStyles();

        widthBox.Text = "1280";
        heightBox.Text = "800";
        SyncPresetFromBoxes();
        maxCheck.IsChecked = false;
        stageWindowModeCombo.SelectedIndex = 0;
        stageFpsCombo.SelectedIndex = 2;
        renderQualityCombo.SelectedIndex = 0;
        particleDensityCombo.SelectedIndex = 2;
        glassModeCombo.SelectedIndex = 0;
        glassGlowCombo.SelectedIndex = 1;
        stageWaterfallCheck.IsChecked = true;
        softwareRenderCheck.IsChecked = false;
        debugOverlayCheck.IsChecked = false;
        debugRefreshCombo.SelectedIndex = 1;
        gridCombo.SelectedIndex = 2;
        velSlider.Value = 100;
        snapCheck.IsChecked = true;
        followCheck.IsChecked = true;
        loopCheck.IsChecked = false;
        autoSaveCheck.IsChecked = true;
    }

    void CommitAndClose()
    {
        var (w, h) = ParseTargetResolution();
        bool sizeChanged = w != settings.WindowWidth || h != settings.WindowHeight || (maxCheck.IsChecked == true) != settings.Maximize;

        settings.ThemeIndex = Math.Clamp(themeCombo.SelectedIndex, 0, MainWindow.UiThemeNames.Length - 1);
        settings.WindowWidth = w;
        settings.WindowHeight = h;
        settings.Maximize = maxCheck.IsChecked == true;
        settings.StageWindowedMode = Math.Clamp(stageWindowModeCombo.SelectedIndex, 0, 1);

        settings.StageFpsIndex = Math.Clamp(stageFpsCombo.SelectedIndex, 0, 4);
        settings.RenderQualityIndex = Math.Clamp(renderQualityCombo.SelectedIndex, 0, 2);
        settings.ParticleDensityIndex = Math.Clamp(particleDensityCombo.SelectedIndex, 0, 3);
        settings.GlassModeIndex = Math.Clamp(glassModeCombo.SelectedIndex, 0, 2);
        settings.GlassGlowIndex = Math.Clamp(glassGlowCombo.SelectedIndex, 0, 2);
        settings.StageWaterfallDefault = stageWaterfallCheck.IsChecked == true;
        settings.SoftwareRender = softwareRenderCheck.IsChecked == true;

        settings.ShowDebugOverlay = debugOverlayCheck.IsChecked == true;
        settings.DebugRefreshIndex = Math.Clamp(debugRefreshCombo.SelectedIndex, 0, 2);

        settings.GridIndex = Math.Clamp(gridCombo.SelectedIndex, 0, 5);
        settings.DefaultVelocity = (int)Math.Round(velSlider.Value);
        settings.Snap = snapCheck.IsChecked == true;
        settings.Follow = followCheck.IsChecked == true;
        settings.LoopDefault = loopCheck.IsChecked == true;
        settings.AutoSave = autoSaveCheck.IsChecked == true;

        Saved = true;
        onApplyLive(sizeChanged);
        DialogResult = true;
        Close();
    }
}
