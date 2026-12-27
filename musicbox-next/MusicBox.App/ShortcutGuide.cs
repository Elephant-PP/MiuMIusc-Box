using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MusicBox.App;

/// <summary>快捷键指南（F1）：按用途分组，左边是作用，右边是要按的键。</summary>
public sealed class ShortcutGuide : Window
{
    sealed record Section(string Title, Glyph Icon, string Colour, params (string What, string Keys)[] Rows);

    internal static IEnumerable<string> AllKeys => Columns.SelectMany(c => c).SelectMany(s => s.Rows).Select(r => r.Keys);

    static readonly Section[][] Columns =
    [
        [
            new("播放", Glyph.Play, "#0088FF",
                ("播放 / 暂停", "空格"), ("回到开头", "Home"), ("调速、快进 5 秒与音量", "悬停播放键")),
            new("时间轴与音轨", Glyph.Arrange, "#F08A24",
                ("预览位置，松开定位", "左键拖动"), ("取消拖动", "Esc")),
            new("工程", Glyph.Folder, "#30B350",
                ("新建", "Ctrl+N"), ("打开", "Ctrl+O"), ("保存", "Ctrl+S"),
                ("撤销", "Ctrl+Z"), ("重做", "Ctrl+Y"), ("首选项", "Ctrl+,")),
            new("视图", Glyph.Display, "#6155F5",
                ("切换多轨编曲与钢琴卷帘", "E"), ("展开 / 收起力度栏", "V"), ("性能监视器", "F3"), ("全屏演出舞台", "F11"))
        ],
        [
            new("编辑音符", Glyph.Notes, "#FF2D55",
                ("全选", "Ctrl+A"), ("取消选择", "Esc"), ("复制", "Ctrl+C"), ("粘贴", "Ctrl+V"), ("就地复制", "Ctrl+D"), ("删除", "Delete"),
                ("移动音符", "←↑↓→"), ("移八度", "Shift+↑ / ↓"), ("增减力度", "+ / - / Alt+滚轮"), ("量化对齐", "Q")),
            new("卷帘画布", Glyph.Keys, "#0A9FB0",
                ("纵向滚动", "滚轮"), ("横向滚动", "Shift+滚轮"), ("横向缩放", "Ctrl+滚轮"), ("平移画布", "中键拖动"), ("框选音符", "Shift+左键拖动")),
            new("演奏键盘", Glyph.Piano, "#7D7D85",
                ("选音", "← / →"), ("试奏，开启写入后录入音符", "Enter"))
        ]
    ];

    public ShortcutGuide(MainWindow owner)
    {
        Owner = owner;
        Icon = owner.Icon;
        Title = "快捷键指南 · MiuMiusc Box";
        Width = Math.Min(776, SystemParameters.WorkArea.Width - 24);
        MaxHeight = SystemParameters.WorkArea.Height - 16;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = owner.FontFamily;
        FontWeight = FontWeights.Medium;
        FontSize = 13;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        SetResourceReference(BackgroundProperty, "StudioEditorFill");
        SetResourceReference(ForegroundProperty, "TextBrush");
        WindowChrome.ShowWhenDrawn(this);
        WindowChrome.Apply(this, MainWindow.IsLightTheme);

        var done = new Button
        {
            Content = "完成", IsDefault = true, IsCancel = true, Padding = new Thickness(18, 5, 18, 5), Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        done.SetResourceReference(StyleProperty, "PrimaryButton");
        done.Click += (_, _) => Close();
        Loaded += (_, _) => done.Focus();
        DockPanel.SetDock(done, Dock.Right);

        var tip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
        tip.Children.Add(Muted("随时按"));
        tip.Children.Add(new KeyCaps { Keys = "F1", Size = 18, Margin = new Thickness(6, 2, 6, 0) });
        tip.Children.Add(Muted("打开这里"));
        var heading = new StackPanel();
        heading.Children.Add(new TextBlock { Text = "快捷键", FontSize = 22, FontWeight = FontWeights.Bold });
        heading.Children.Add(tip);
        var header = new DockPanel { Margin = new Thickness(26, 18, 24, 12) };
        header.Children.Add(done);
        header.Children.Add(heading);
        DockPanel.SetDock(header, Dock.Top);

        var columns = new Grid { Margin = new Thickness(22, 0, 22, 22) };
        // The cards are a shade darker than the menus, so white keys stand out on them.
        columns.Resources["KeyFace"] = KeyCaps.Tones(MainWindow.IsLightTheme, SystemParameters.HighContrast).Face;
        for (int i = 0; i < Columns.Length; i++)
        {
            columns.ColumnDefinitions.Add(new ColumnDefinition());
            var column = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 6, 0, i == 0 ? 6 : 0, 0) };
            foreach (var section in Columns[i]) column.Children.Add(Card(section, column.Children.Count > 0));
            Grid.SetColumn(column, i);
            columns.Children.Add(column);
        }

        var body = new DockPanel();
        body.Children.Add(header);
        body.Children.Add(new ScrollViewer
        {
            Content = columns,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
            Focusable = false
        });
        var root = new Grid();
        root.Children.Add(new FrostedPanel { IsHitTestVisible = false });
        root.Children.Add(body);
        Content = root;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.F1) { e.Handled = true; Close(); } };
    }

    static TextBlock Muted(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        block.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return block;
    }

    static Border Card(Section section, bool below)
    {
        bool contrast = SystemParameters.HighContrast;
        var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
        title.Children.Add(new Tile
        {
            Width = 22, Height = 22, Radius = 5.5, Margin = new Thickness(0, 0, 9, 0),
            Fill = contrast ? SystemColors.WindowTextBrush : (Brush)new BrushConverter().ConvertFromInvariantString(section.Colour)!,
            Child = new Symbol { Glyph = section.Icon, Size = 14, Foreground = contrast ? SystemColors.WindowBrush : Brushes.White }
        });
        title.Children.Add(new TextBlock { Text = section.Title, FontSize = 14, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });

        var rows = new StackPanel();
        rows.Children.Add(title);
        foreach (var (what, keys) in section.Rows)
        {
            var row = new DockPanel { Height = 28 };
            var caps = new KeyCaps { Keys = keys, Size = 21, Margin = new Thickness(0, 3, 0, 0) };
            DockPanel.SetDock(caps, Dock.Right);
            row.Children.Add(caps);
            row.Children.Add(new TextBlock
            {
                Text = what, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 10, 0)
            });
            rows.Children.Add(row);
        }
        var card = new Border { Child = rows, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 11, 14, 8), Margin = new Thickness(0, below ? 12 : 0, 0, 0) };
        card.SetResourceReference(Border.BackgroundProperty, "StudioVoiceFill");
        return card;
    }
}
