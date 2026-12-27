using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using MusicBox.Audio;

namespace MusicBox.App;

public partial class GroupVoiceWindow : Window
{
    sealed record Choice(string Id, string Label, string Category, bool Applied)
    {
        // Only rows that scroll into view ask for their artwork.
        public Glyph Glyph => StudioInstruments.VoiceGlyph(Id) ?? Glyph.None;
        public ImageSource? Icon => Glyph == Glyph.None ? McBlockArt.GetIcon(Id) : null;
    }
    readonly ListCollectionView results;
    ScrollViewer? resultsScroll;
    const string All = "全部分类";

    public string? ChosenId => (Choices.SelectedItem as Choice)?.Id;

    public GroupVoiceWindow(MainWindow owner, string appliedId, string trackName, Action<string> audition)
    {
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        WindowChrome.ShowWhenDrawn(this);
        WindowChrome.Apply(this, MainWindow.IsLightTheme);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        var options = MainWindow.GroupVoices.Where(v => v.Id != "mixed")
            .Select(v => new Choice(v.Id, v.Label, CategoryOf(v.Id), v.Id == appliedId)).ToList();
        var applied = options.Find(v => v.Applied);
        AppliedName.Text = $"当前使用 · {MainWindow.GroupVoiceLabel(appliedId)}";
        AppliedName.ToolTip = AppliedName.Text;
        TrackCaption.Text = $"试听音轨 · {trackName}";
        TrackCaption.ToolTip = TrackCaption.Text;
        ListenButton.ToolTip = $"用「{trackName}」试听所选音色 (空格)";
        CategoryBox.ItemsSource = new[] { All }.Concat(options.Select(v => v.Category).Distinct());
        CategoryBox.SelectedIndex = 0;
        results = new ListCollectionView(options);
        results.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Choice.Category)));
        results.Filter = Matches;
        Choices.ItemsSource = results;
        Choices.SelectedItem = applied;
        SearchBox.TextChanged += (_, _) => FilterChanged();
        SearchBox.PreviewKeyDown += FocusResults;
        ClearSearchButton.Click += (_, _) => { SearchBox.Clear(); SearchBox.Focus(); };
        ResetFiltersButton.Click += (_, _) =>
        {
            SearchBox.Clear();
            CategoryBox.SelectedIndex = 0;
            SearchBox.Focus();
        };
        CategoryBox.SelectionChanged += (_, _) => FilterChanged();
        Choices.SelectionChanged += (_, _) => UpdateActions();
        void PreviewChoice()
        {
            if (ChosenId is string id) audition(id);
        }
        ListenButton.Click += (_, _) => PreviewChoice();
        ApplyButton.Click += (_, _) => Accept();
        Choices.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            if (e.Key == Key.Enter) { e.Handled = true; Accept(); }
            if (e.Key == Key.Space)
            {
                e.Handled = true;
                if (!e.IsRepeat) PreviewChoice();
            }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
            }
        };
        Choices.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(Choices, source) is ListBoxItem { IsSelected: true })
                Accept();
        };
        PickerRoot.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 540;
            bool focusCategory = Categories.IsKeyboardFocusWithin || CategoryBox.IsKeyboardFocusWithin;
            Sidebar.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            CategoryBox.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
            TrackCaption.Visibility = e.NewSize.Width < 420 ? Visibility.Collapsed : Visibility.Visible;
            if (focusCategory)
            {
                if (compact) CategoryBox.Focus();
                else Categories.Focus();
            }
        };
        Choices.SizeChanged += (_, e) =>
        {
            // Keep a visible selection in view when shrinking, without undoing a manual scroll.
            if (e.NewSize.Height >= e.PreviousSize.Height || Choices.SelectedIndex < 0 ||
                Choices.ItemContainerGenerator.ContainerFromIndex(Choices.SelectedIndex) is not ListBoxItem row) return;
            double bottom = row.TranslatePoint(default, Choices).Y + row.ActualHeight;
            if (bottom > e.NewSize.Height && bottom <= e.PreviousSize.Height + 1)
                row.BringIntoView();
        };
        Loaded += (_, _) =>
        {
            PositionResults();
            SearchBox.Focus();
        };
        UpdateActions();
    }

    void PositionResults()
    {
        // Align the first visible row and leave nearby voices on both sides of the selection.
        if (Choices.ItemContainerGenerator.ContainerFromIndex(Math.Max(0, Choices.SelectedIndex)) is ListBoxItem row && row.ActualHeight > 0)
        {
            for (var parent = VisualTreeHelper.GetParent(row); parent != null; parent = VisualTreeHelper.GetParent(parent))
            {
                if (parent is not ScrollViewer scroll) continue;
                resultsScroll = scroll;
                double top = row.TranslatePoint(default, scroll).Y + scroll.VerticalOffset;
                double rowsAbove = Math.Max(0, Math.Round((scroll.ViewportHeight / row.ActualHeight - 1) / 2));
                scroll.ScrollToVerticalOffset(Math.Max(0, top - rowsAbove * row.ActualHeight));
                return;
            }
        }
        if (Choices.SelectedItem != null) Choices.ScrollIntoView(Choices.SelectedItem);
    }

    static string CategoryOf(string id) => id.Split(':')[0] switch
    {
        "preset" => "配器方案",
        "nbs" => "音符盒乐器",
        "synth" => "合成乐器",
        "hw" => "硬件音源",
        "fl" when id != "fl:studio" => AudioEngine.HasRecordings ? "采样乐器" : "内置乐器",
        _ => "音源模式"
    };

    bool Matches(object value)
    {
        var choice = (Choice)value;
        var query = SearchBox.Text.Trim();
        return (Equals(CategoryBox.SelectedItem, All) || Equals(CategoryBox.SelectedItem, choice.Category)) &&
            (choice.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             choice.Id.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    void FocusResults(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down || Keyboard.Modifiers != ModifierKeys.None || results.IsEmpty) return;
        if (Choices.SelectedIndex < 0) Choices.SelectedIndex = 0;
        Choices.ScrollIntoView(Choices.SelectedItem);
        Choices.UpdateLayout();
        if (Choices.ItemContainerGenerator.ContainerFromItem(Choices.SelectedItem) is ListBoxItem item)
            item.Focus();
        else
            Choices.Focus();
        e.Handled = true;
    }

    void FilterChanged()
    {
        results.Refresh();
        resultsScroll?.ScrollToTop();
        if (results.Count == 1) Choices.SelectedIndex = 0;
        EmptyMessage.Visibility = results.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        UpdateActions();
    }

    void UpdateActions() => ListenButton.IsEnabled = ApplyButton.IsEnabled = ChosenId != null;

    void Accept()
    {
        if (ChosenId != null) DialogResult = true;
    }
}
