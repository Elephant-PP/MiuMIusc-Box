using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MusicBox.App;

/// <summary>
/// Apple Liquid Glass 风格 F3 实时性能与硬件资源调试表单列表（支持主界面悬浮玻璃卡片与全屏演出舞台 HUD 双端渲染）。
/// </summary>
public sealed class DebugOverlayPanel : FrostedPanel
{
    public sealed record RuntimeContext(
        int ViewportWidth,
        int ViewportHeight,
        double DpiScale,
        string TargetFpsLabel,
        int TrackCount,
        int NoteCount,
        bool IsPlaying,
        float PeakL,
        float PeakR,
        string StageInfo);

    static readonly Typeface CjkTypeface = StudioType.Label;
    static readonly Typeface MonoTypeface = StudioType.Label;

    static readonly LinearGradientBrush StageCardFill = Freeze(new LinearGradientBrush(
        Color.FromArgb(214, 36, 36, 38), Color.FromArgb(228, 26, 26, 28), 90));
    static readonly LinearGradientBrush StageCardRim = Freeze(new LinearGradientBrush(
        Color.FromArgb(90, 255, 255, 255), Color.FromArgb(28, 255, 255, 255), 90));
    static readonly Pen StageCardPen = Freeze(new Pen(StageCardRim, 1.05));
    static readonly Pen StageCrestPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(46, 255, 255, 255))), 0.8));
    static readonly Pen StageRowLinePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(28, 255, 255, 255))), 0.75));
    static readonly SolidColorBrush BarBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)));
    static readonly SolidColorBrush GreenMeter = Freeze(new SolidColorBrush(Color.FromRgb(52, 215, 116)));
    static readonly SolidColorBrush BlueMeter = Freeze(new SolidColorBrush(Color.FromRgb(82, 182, 255)));
    static readonly SolidColorBrush VioletMeter = Freeze(new SolidColorBrush(Color.FromRgb(191, 90, 242)));
    static readonly SolidColorBrush AmberMeter = Freeze(new SolidColorBrush(Color.FromRgb(255, 184, 72)));
    static readonly SolidColorBrush LabelTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(161, 161, 166)));

    static T Freeze<T>(T f) where T : Freezable { if (f.CanFreeze) f.Freeze(); return f; }

    readonly Ellipse statusDot;
    readonly Border[] meterBars = new Border[4];
    readonly TextBlock[] meterTexts = new TextBlock[4];
    readonly TextBlock[] rowValues;
    string lastSummaryReport = "";

    static readonly string[] RowLabels =
    [
        "当前帧数 (FPS)",
        "渲染管线与耗时",
        "画面分辨率 / 缩放",
        "显卡适配器 (GPU)",
        "CPU 占用 (进程 / 系统)",
        "GPU 占用 (进程 / 总计)",
        "显存占用 (VRAM)",
        "内存占用 (物理 RAM)",
        "托管堆与 GC 回收",
        "音频与工程负载"
    ];

    public int RowCount => RowLabels.Length;

    public DebugOverlayPanel(Action onCloseRequested)
    {
        Width = 424;
        CornerRadius = new CornerRadius(16);
        Padding = new Thickness(14, 11, 14, 12);
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, "GlassRim");
        if (Application.Current?.TryFindResource("LiquidElevationShadow") is System.Windows.Media.Effects.Effect shadow)
            Effect = shadow;
        AutomationProperties.SetName(this, "性能监视器");

        var rootGrid = new Grid();
        var stack = new StackPanel();

        // 1. 顶部标题栏 + 复制与关闭按钮
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var copyBtn = new Button
        {
            Content = "复制",
            FontSize = 11,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 5, 0),
            ToolTip = "复制当前性能与硬件诊断快照到剪贴板"
        };
        copyBtn.Click += (_, _) =>
        {
            try { if (!string.IsNullOrEmpty(lastSummaryReport)) Clipboard.SetText(lastSummaryReport); }
            catch { }
        };
        var closeBtn = new Button
        {
            Content = "关闭",
            FontSize = 11,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0),
            ToolTip = "关闭 (F3)"
        };
        closeBtn.Click += (_, _) => onCloseRequested();
        rightBtns.Children.Add(copyBtn);
        rightBtns.Children.Add(closeBtn);
        DockPanel.SetDock(rightBtns, Dock.Right);
        header.Children.Add(rightBtns);

        var titleWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        statusDot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = GreenMeter,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var titleText = new TextBlock
        {
            Text = "性能监视器",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleWrap.Children.Add(statusDot);
        titleWrap.Children.Add(titleText);
        header.Children.Add(titleWrap);
        stack.Children.Add(header);

        // 2. 四联液态玻璃实时负载微表盘 (FPS / CPU / GPU / VRAM)
        var gaugeGrid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 8) };
        string[] gaugeNames = ["FPS", "CPU", "GPU", "VRAM"];
        Brush[] gaugeColors = [GreenMeter, BlueMeter, VioletMeter, AmberMeter];
        for (int g = 0; g < 4; g++)
        {
            var cell = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(6, 4, 6, 5),
                Margin = new Thickness(g == 0 ? 0 : 3, 0, g == 3 ? 0 : 3, 0),
                BorderThickness = new Thickness(0.8)
            };
            cell.SetResourceReference(BackgroundProperty, "LcdRecessedFill");
            cell.SetResourceReference(BorderBrushProperty, "LcdRim");

            var gs = new StackPanel();
            var topLine = new DockPanel();
            var valTxt = new TextBlock
            {
                Text = "--",
                FontFamily = StudioType.Family,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(valTxt, Dock.Right);
            var capTxt = new TextBlock { Text = gaugeNames[g], FontSize = 10 };
            capTxt.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            topLine.Children.Add(valTxt);
            topLine.Children.Add(capTxt);
            gs.Children.Add(topLine);

            var trackBar = new Border
            {
                Height = 3.5,
                CornerRadius = new CornerRadius(1.75),
                Margin = new Thickness(0, 4, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(36, 128, 144, 176))
            };
            var fillBar = new Border
            {
                Height = 3.5,
                Width = 10,
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(1.75),
                Background = gaugeColors[g]
            };
            trackBar.Child = fillBar;
            gs.Children.Add(trackBar);
            cell.Child = gs;

            meterBars[g] = fillBar;
            meterTexts[g] = valTxt;
            gaugeGrid.Children.Add(cell);
        }
        stack.Children.Add(gaugeGrid);

        // 3. 结构化双列调试表单列表
        var tableBorder = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(9, 4, 9, 4),
            BorderThickness = new Thickness(0.8)
        };
        tableBorder.SetResourceReference(BackgroundProperty, "LcdRecessedFill");
        tableBorder.SetResourceReference(BorderBrushProperty, "LcdRim");

        var rowsStack = new StackPanel();
        rowValues = new TextBlock[RowLabels.Length];
        for (int i = 0; i < RowLabels.Length; i++)
        {
            if (i > 0)
            {
                var sep = new Border { Height = 0.75, Opacity = 0.45, Margin = new Thickness(0, 1, 0, 1) };
                sep.SetResourceReference(BackgroundProperty, "PanelRim");
                rowsStack.Children.Add(sep);
            }
            var rowGrid = new Grid { Margin = new Thickness(0, 3.2, 0, 3.2) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var lbl = new TextBlock
            {
                Text = RowLabels[i],
                FontSize = 11.0,
                VerticalAlignment = VerticalAlignment.Center
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");

            var val = new TextBlock
            {
                Text = "—",
                FontSize = 10.8,
                FontFamily = StudioType.Family,
                FontWeight = i == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Right,
                TextAlignment = TextAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(val, 1);

            rowGrid.Children.Add(lbl);
            rowGrid.Children.Add(val);
            rowsStack.Children.Add(rowGrid);
            rowValues[i] = val;
        }
        tableBorder.Child = rowsStack;
        stack.Children.Add(tableBorder);

        rootGrid.Children.Add(stack);
        Child = rootGrid;
    }

    public static string[] FormatFormValues(TelemetrySnapshot snap, RuntimeContext ctx)
    {
        string fpsLine = $"{snap.Fps:0.0} FPS ({snap.FrameTimeMs:0.0} ms · 1%Low {snap.OnePercentLowFps:0})";
        string pipeMode = snap.IsSoftwareRender ? "WPF 软件光栅化" : $"DirectX Tier {snap.RenderTier} (GPU)";
        string renderLine = $"{pipeMode} · {snap.LastRenderMs:0.00} ms";
        int physW = (int)Math.Round(ctx.ViewportWidth * ctx.DpiScale);
        int physH = (int)Math.Round(ctx.ViewportHeight * ctx.DpiScale);
        string resLine = $"{ctx.ViewportWidth}×{ctx.ViewportHeight} ({physW}×{physH} · {ctx.DpiScale * 100:0}% · {ctx.TargetFpsLabel})";
        string gpuName = string.IsNullOrWhiteSpace(snap.GpuName) ? "DirectX Adapter" : snap.GpuName;
        string cpuLine = $"{snap.AppCpuPercent:0.0}% / {snap.SystemCpuPercent:0.0}% ({Environment.ProcessorCount} 线程)";
        string gpuLine = $"{snap.AppGpuPercent:0.0}% / {snap.SystemGpuPercent:0.0}%";

        string vramLine;
        if (snap.AdapterVramTotalMb >= 128)
        {
            double usedGb = snap.AdapterVramUsedMb / 1024.0;
            double totGb = snap.AdapterVramTotalMb / 1024.0;
            double pct = Math.Clamp(snap.AdapterVramUsedMb * 100.0 / Math.Max(1.0, snap.AdapterVramTotalMb), 0, 100);
            vramLine = $"进程 {snap.AppVramMb:0} MB · 总 {usedGb:0.00}/{totGb:0.0} GB ({pct:0}%)";
        }
        else
        {
            vramLine = $"进程 {snap.AppVramMb:0} MB · 共享 {snap.SharedVramUsedMb:0} MB";
        }

        string ramLine = snap.SystemRamTotalGb > 0.5
            ? $"工作集 {snap.AppWorkingSetMb:0} MB · 系统 {snap.SystemRamUsedGb:0.0}/{snap.SystemRamTotalGb:0.0} GB"
            : $"工作集 {snap.AppWorkingSetMb:0} MB · 私有 {snap.AppPrivateMb:0} MB";

        string gcLine = $"{snap.ManagedHeapMb:0.0} MB (G0:{snap.GcGen0} · G1:{snap.GcGen1} · G2:{snap.GcGen2})";
        double dbL = ctx.PeakL > 1e-4f ? 20.0 * Math.Log10(ctx.PeakL) : -60.0;
        double dbR = ctx.PeakR > 1e-4f ? 20.0 * Math.Log10(ctx.PeakR) : -60.0;
        string audioState = ctx.IsPlaying ? $"播放中 {Math.Max(dbL, dbR):0.0} dB" : "待机";
        string audioLine = $"{audioState} · {ctx.TrackCount} 轨 / {ctx.NoteCount} 音符" + (string.IsNullOrEmpty(ctx.StageInfo) ? "" : $" · {ctx.StageInfo}");

        return [fpsLine, renderLine, resLine, gpuName, cpuLine, gpuLine, vramLine, ramLine, gcLine, audioLine];
    }

    public void UpdateTelemetry(TelemetrySnapshot snap, RuntimeContext ctx)
    {
        var values = FormatFormValues(snap, ctx);
        statusDot.Fill = snap.Fps >= 45 && !snap.IsSoftwareRender ? GreenMeter : AmberMeter;

        const double maxBarW = 78.0;
        meterTexts[0].Text = $"{snap.Fps:0}";
        meterBars[0].Width = Math.Clamp(snap.Fps / 60.0, 0.06, 1.0) * maxBarW;

        meterTexts[1].Text = $"{snap.SystemCpuPercent:0}%";
        meterBars[1].Width = Math.Clamp(snap.SystemCpuPercent / 100.0, 0.05, 1.0) * maxBarW;

        meterTexts[2].Text = $"{snap.SystemGpuPercent:0}%";
        meterBars[2].Width = Math.Clamp(snap.SystemGpuPercent / 100.0, 0.05, 1.0) * maxBarW;

        double vramRatio = snap.AdapterVramTotalMb >= 128
            ? snap.AdapterVramUsedMb / snap.AdapterVramTotalMb
            : Math.Min(1.0, snap.AppVramMb / 1024.0);
        meterTexts[3].Text = snap.AdapterVramTotalMb >= 128 ? $"{vramRatio * 100:0}%" : $"{snap.AppVramMb:0}M";
        meterBars[3].Width = Math.Clamp(vramRatio, 0.05, 1.0) * maxBarW;

        var sb = new StringBuilder();
        sb.AppendLine("=== MiuMiusc Box · 实时性能与硬件诊断表单 ===");
        for (int i = 0; i < values.Length && i < rowValues.Length; i++)
        {
            rowValues[i].Text = values[i];
            rowValues[i].ToolTip = values[i];
            sb.AppendLine($"{RowLabels[i]}: {values[i]}");
        }
        lastSummaryReport = sb.ToString();
    }

    /// <summary>在全屏演出舞台的最高 HUD 层直接绘制零布局开销的 Apple Liquid Glass F3 调试表单列表。</summary>
    public static Rect DrawStageOverlay(DrawingContext dc, double x, double y, TelemetrySnapshot snap, RuntimeContext ctx, double dpi)
    {
        var values = FormatFormValues(snap, ctx);
        const double cardW = 386.0;
        const double rowH = 20.5;
        double cardH = 66.0 + values.Length * rowH;
        var cardRect = new Rect(x, y, cardW, cardH);

        dc.DrawRoundedRectangle(StageCardFill, StageCardPen, cardRect, 16, 16);
        dc.DrawLine(StageCrestPen, new Point(x + 16, y + 1.0), new Point(x + cardW - 16, y + 1.0));

        // 标题行
        Point dotPt = new(x + 16, y + 17);
        var dotBrush = snap.Fps >= 45 ? GreenMeter : AmberMeter;
        dc.DrawEllipse(dotBrush, null, dotPt, 4.0, 4.0);
        var titleFt = new FormattedText("性能监视器", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, CjkTypeface, 12.2, Brushes.White, dpi);
        dc.DrawText(titleFt, new Point(x + 26, y + 9));

        var hintFt = new FormattedText("按 F3 隐藏", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, CjkTypeface, 10.2, LabelTextBrush, dpi);
        dc.DrawText(hintFt, new Point(x + cardW - hintFt.Width - 14, y + 10.5));

        // 4 段实时负载光柱 (FPS / CPU / GPU / VRAM)
        double vramRatio = snap.AdapterVramTotalMb >= 128
            ? snap.AdapterVramUsedMb / snap.AdapterVramTotalMb
            : Math.Min(1.0, snap.AppVramMb / 1024.0);
        (string Tag, string Txt, double Ratio, Brush Color)[] gauges =
        [
            ("FPS", $"{snap.Fps:0}", Math.Clamp(snap.Fps / 60.0, 0.05, 1.0), GreenMeter),
            ("CPU", $"{snap.SystemCpuPercent:0}%", Math.Clamp(snap.SystemCpuPercent / 100.0, 0.05, 1.0), BlueMeter),
            ("GPU", $"{snap.SystemGpuPercent:0}%", Math.Clamp(snap.SystemGpuPercent / 100.0, 0.05, 1.0), VioletMeter),
            ("VRAM", snap.AdapterVramTotalMb >= 128 ? $"{vramRatio * 100:0}%" : $"{snap.AppVramMb:0}M", Math.Clamp(vramRatio, 0.05, 1.0), AmberMeter)
        ];
        double gw = (cardW - 28 - 18) / 4.0;
        double gy = y + 31;
        for (int g = 0; g < 4; g++)
        {
            double gx = x + 14 + g * (gw + 6);
            var gFt = new FormattedText($"{gauges[g].Tag} {gauges[g].Txt}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, MonoTypeface, 9.8, Brushes.White, dpi);
            dc.DrawText(gFt, new Point(gx, gy));
            dc.DrawRoundedRectangle(BarBgBrush, null, new Rect(gx, gy + 13.5, gw, 3.2), 1.6, 1.6);
            dc.DrawRoundedRectangle(gauges[g].Color, null, new Rect(gx, gy + 13.5, gw * gauges[g].Ratio, 3.2), 1.6, 1.6);
        }

        // 10 行结构化表单列表
        double tableTop = y + 56;
        for (int i = 0; i < values.Length; i++)
        {
            double ry = tableTop + i * rowH;
            dc.DrawLine(StageRowLinePen, new Point(x + 12, ry), new Point(x + cardW - 12, ry));

            var lblFt = new FormattedText(RowLabels[i], CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, CjkTypeface, 10.5, LabelTextBrush, dpi);
            dc.DrawText(lblFt, new Point(x + 13, ry + 3));

            var valFt = new FormattedText(values[i], CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, CjkTypeface, 10.5, i == 0 ? GreenMeter : Brushes.White, dpi)
            {
                MaxTextWidth = cardW - 150,
                MaxLineCount = 1,
                TextAlignment = TextAlignment.Right,
                Trimming = TextTrimming.CharacterEllipsis
            };
            dc.DrawText(valFt, new Point(x + 137, ry + 3));
        }
        return cardRect;
    }
}
