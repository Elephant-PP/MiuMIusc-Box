using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace MusicBox.App;

/// <summary>为系统标题栏设置应用主题，并显示与编辑器一致的模态对话框。</summary>
public static class WindowChrome
{
    const int UseImmersiveDarkMode = 20;
    const int WindowCornerPreference = 33;
    const int CaptionColor = 35;
    const int TextColor = 36;
    const int SystemDefault = -1;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // Match the top edge of the actual content. The WPF glass is drawn inside
    // the window, so a second desktop acrylic layer would only tint its caption.
    static int Caption(Brush? brush)
    {
        Color top = brush switch
        {
            SolidColorBrush fill => fill.Color,
            LinearGradientBrush { GradientStops.Count: > 0 } field => field.GradientStops[0].Color,
            _ => Colors.Transparent
        };
        return top.A == 255 ? top.R | (top.G << 8) | (top.B << 16) : SystemDefault;
    }

    public static void Apply(Window window, bool lightMode)
    {
        void ApplyToHandle(object? sender, EventArgs args)
        {
            window.SourceInitialized -= ApplyToHandle;
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero || window.WindowStyle == WindowStyle.None) return;
            bool contrast = SystemParameters.HighContrast;
            int dark = lightMode || contrast ? 0 : 1;
            DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int));
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;

            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(handle, WindowCornerPreference, ref round, sizeof(int));
            Brush background = window is MainWindow main ? main.ContentLayer.Background : window.Background;
            int caption = contrast ? SystemDefault : Caption(background);
            int text = contrast ? SystemDefault : Caption(window.Foreground);
            DwmSetWindowAttribute(handle, CaptionColor, ref caption, sizeof(int));
            DwmSetWindowAttribute(handle, TextColor, ref text, sizeof(int));
        }

        if (new WindowInteropHelper(window).Handle == IntPtr.Zero)
            window.SourceInitialized += ApplyToHandle;
        else
            ApplyToHandle(window, EventArgs.Empty);
    }

    public static void ShowAlert(Window? owner, string message, string title = "MiuMiusc Box")
    {
        ShowConfirm(owner, message, title, false, true);
    }

    public static MessageBoxResult ShowConfirm(Window? owner, string message, string title = "MiuMiusc Box", bool allowCancel = false, bool okOnly = false)
    {
        // Closing with Escape, Alt+F4 or the native close button must never discard a project.
        var result = okOnly ? MessageBoxResult.OK : allowCancel ? MessageBoxResult.Cancel : MessageBoxResult.No;
        bool savePrompt = allowCancel && !okOnly;
        var parent = owner is { IsVisible: true } ? owner : null;
        string surface = MainWindow.IsLightTheme ? "StudioSidebarFill" : "StudioEditorFill";
        var background = Application.Current?.TryFindResource(surface) as SolidColorBrush ?? SystemColors.WindowBrush;
        var dlg = new Window
        {
            Title = title,
            Width = Math.Min(420, SystemParameters.WorkArea.Width),
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = parent == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Owner = parent,
            ShowInTaskbar = parent == null,
            Background = background,
            Foreground = Application.Current?.TryFindResource("TextBrush") as Brush ?? SystemColors.WindowTextBrush,
            FontFamily = StudioType.Family,
            FontWeight = FontWeights.Medium,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };
        Apply(dlg, MainWindow.IsLightTheme);

        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = savePrompt ? 16 : 14,
            FontWeight = savePrompt ? FontWeights.Bold : FontWeights.Medium,
            TextWrapping = TextWrapping.Wrap
        });
        if (savePrompt)
        {
            var detail = new TextBlock
            {
                Text = "未保存的修改将丢失。",
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            content.Children.Add(detail);
        }

        // Only the message scrolls. Long paths, project names and help text never
        // push the choices below the work area.
        var messageRow = new DockPanel { Margin = new Thickness(20, 20, 20, 0) };
        if (savePrompt) messageRow.Children.Add(CreateSaveIcon());
        var messageView = new ScrollViewer
        {
            Content = content,
            MaxHeight = Math.Min(420, Math.Max(60, SystemParameters.WorkArea.Height - (savePrompt ? 250 : 155))),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            PanningMode = PanningMode.VerticalOnly,
            IsTabStop = false
        };
        messageRow.Children.Add(messageView);

        var buttons = new UniformGrid
        {
            Rows = savePrompt ? 3 : 1,
            MaxWidth = okOnly ? 120 : savePrompt ? double.PositiveInfinity : 240,
            HorizontalAlignment = savePrompt ? HorizontalAlignment.Stretch : HorizontalAlignment.Right,
            Margin = new Thickness(16, 20, 16, 20)
        };
        KeyboardNavigation.SetTabNavigation(buttons, KeyboardNavigationMode.Cycle);
        void AddChoice(string text, MessageBoxResult answer, bool primary = false)
        {
            var button = new Button
            {
                Content = text,
                IsDefault = savePrompt ? answer == MessageBoxResult.Cancel : primary,
                MinHeight = savePrompt ? 40 : 36,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = savePrompt ? new Thickness(4) : new Thickness(4, 0, 4, 0),
                FontWeight = FontWeights.Bold,
                FontSize = 14
            };
            if (!savePrompt) button.MinWidth = 96;
            if (primary) button.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
            if (savePrompt && answer == MessageBoxResult.No)
                button.SetResourceReference(Control.ForegroundProperty, "DangerBrush");
            if (button.IsDefault) dlg.Loaded += (_, _) => button.Focus();
            button.Click += (_, _) => { result = answer; dlg.Close(); };
            buttons.Children.Add(button);
        }
        if (okOnly) AddChoice("确定", MessageBoxResult.OK, true);
        else if (savePrompt)
        {
            AddChoice("保存", MessageBoxResult.Yes, true);
            AddChoice("不保存", MessageBoxResult.No);
            AddChoice("取消", MessageBoxResult.Cancel);
        }
        else
        {
            AddChoice("否", MessageBoxResult.No);
            AddChoice("是", MessageBoxResult.Yes, true);
        }

        var root = new StackPanel();
        root.Children.Add(messageRow);
        root.Children.Add(buttons);
        dlg.Content = new FrostedPanel { Child = root };
        dlg.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; dlg.Close(); return; }
            if (messageView.ScrollableHeight <= 0) return;
            switch (e.Key)
            {
                case Key.PageDown: messageView.PageDown(); break;
                case Key.PageUp: messageView.PageUp(); break;
                case Key.Home: messageView.ScrollToTop(); break;
                case Key.End: messageView.ScrollToBottom(); break;
                default: return;
            }
            e.Handled = true;
        };
        dlg.ShowDialog();
        return result;
    }

    static Tile CreateSaveIcon()
    {
        var note = new Symbol { Glyph = Glyph.Score, Size = 28 };
        note.SetResourceReference(Symbol.ForegroundProperty,
            SystemParameters.HighContrast ? SystemColors.ControlTextBrushKey : "AccentBrush");
        var icon = new Tile
        {
            Width = 46, Height = 46, Radius = 11.5,
            Margin = new Thickness(0, 2, 16, 0),
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Child = note
        };
        icon.SetResourceReference(Tile.FillProperty, "StudioVoiceFill");
        return icon;
    }
}
