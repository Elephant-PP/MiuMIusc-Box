using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MusicBox.App;

// Layout always changes at once, so hit targets and measurements are never in between.
// What moves is only the picture: each element starts where it was and springs to its new place.
public partial class MainWindow
{
    static readonly Spring PaneSpring = new(.38, 1);
    readonly TranslateTransform rollPlace = new(), guidePlace = new();
    Image? leavingLibrary;

    void ToggleLibrary()
    {
        bool opening = LibraryPane.Visibility == Visibility.Collapsed;
        bool animate = Motion.Enabled && IsLoaded;
        var pane = (leavingLibrary ?? (UIElement)LibraryPane).RenderTransform as TranslateTransform;
        double paneOffset = pane == null ? 0 : Motion.Current(pane, TranslateTransform.XProperty);
        double paneSpeed = pane == null ? 0 : Motion.Velocity(pane, TranslateTransform.XProperty);
        double paneWidth = LibraryPane.ActualWidth;
        if (leavingLibrary != null)
        {
            // Reopened while it was still leaving: carry on from there.
            WorkspaceGrid.Children.Remove(leavingLibrary);
            leavingLibrary = null;
        }
        else if (opening) paneOffset = double.NegativeInfinity;
        var picture = animate && !opening ? Motion.Snapshot(LibraryPane) : null;

        // Controls keep their size and glide. Plain surfaces, whose right edge stays put, grow from it.
        FrameworkElement[] gliding = [ProjectIdentity, StatusGlass, HeaderTools, ArrangementGuide,
            (FrameworkElement)ActiveTrackText.Parent, PitchTools, PlayingTint, PlayingTrack, StatusDock, HoverTransport];
        FrameworkElement[] growing = [ScoreSurface, Overview, LaneScrollViewer, (FrameworkElement)Keys.Parent];
        var places = Array.ConvertAll(gliding, e => animate && e.IsVisible ? e.TranslatePoint(default, WorkspaceGrid).X : double.NaN);
        var widths = Array.ConvertAll(growing, e => animate && e.IsVisible ? e.ActualWidth : double.NaN);
        bool moveRoll = animate && RollFrame.IsVisible;
        double editorLeft = moveRoll ? EditorPane.TranslatePoint(default, WorkspaceGrid).X : 0;
        // Its width is held for this layout pass, so the notes are not drawn again only to be thrown away.
        if (moveRoll) RollFrame.Width = RollFrame.ActualWidth;
        else RestRoll();

        if (!opening) expandedLibraryWidth = LibraryColumn.Width;
        LibraryColumn.MinWidth = opening ? expandedLibraryMinWidth : 0;
        LibraryColumn.Width = opening ? expandedLibraryWidth : new GridLength(0);
        DividerColumn.Width = new GridLength(opening ? 5 : 0);
        LibraryPane.Visibility = LibraryDivider.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
        string action = opening ? "收起音轨栏" : "展开音轨栏";
        SidebarButton.ToolTip = action;
        System.Windows.Automation.AutomationProperties.SetName(SidebarButton, action);
        if (!animate) return;

        UpdateLayout();
        for (int i = 0; i < gliding.Length; i++)
            if (gliding[i].IsVisible && !double.IsNaN(places[i]))
                Motion.Travel(gliding[i], places[i] - gliding[i].TranslatePoint(default, WorkspaceGrid).X, 0, PaneSpring);
        for (int i = 0; i < growing.Length; i++)
        {
            var surface = growing[i];
            if (!surface.IsVisible || double.IsNaN(widths[i]) || surface.ActualWidth < 1) continue;
            if (surface.RenderTransform is not ScaleTransform { IsFrozen: false } width)
            {
                surface.RenderTransform = width = new ScaleTransform();
                surface.RenderTransformOrigin = new Point(1, .5);
            }
            Motion.Carry(surface);
            Motion.To(width, ScaleTransform.ScaleXProperty, 1, PaneSpring,
                jump: width.ScaleX * (widths[i] / surface.ActualWidth - 1), settled: () => Motion.Release(surface));
        }
        if (moveRoll) MoveRoll(EditorPane.TranslatePoint(default, WorkspaceGrid).X - editorLeft);

        double away = -(opening ? LibraryPane.ActualWidth : paneWidth) - WorkspaceGrid.Margin.Left;
        if (opening)
        {
            Motion.Travel(LibraryPane, Math.Max(away, paneOffset), 0, PaneSpring, paneSpeed);
            return;
        }
        if (LibraryPane.RenderTransform is TranslateTransform rest)
            Motion.To(rest, TranslateTransform.XProperty, 0, PaneSpring, animate: false);
        if (picture == null) return;
        var leaving = new TranslateTransform(paneOffset, 0);
        picture.RenderTransform = leaving;
        picture.HorizontalAlignment = HorizontalAlignment.Left;
        picture.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumnSpan(picture, 3);
        Grid.SetRowSpan(picture, 4);
        WorkspaceGrid.Children.Insert(0, picture);
        leavingLibrary = picture;
        Motion.To(leaving, TranslateTransform.XProperty, away, PaneSpring, kick: paneSpeed, settled: () =>
        {
            WorkspaceGrid.Children.Remove(picture);
            if (leavingLibrary == picture) leavingLibrary = null;
        });
    }

    // The roll's frame cuts off whatever leaves it. While the sidebar pushes in, the roll therefore keeps
    // its old width and slides along, with its far end behind the frame. It takes the new width once it has
    // arrived, where both look the same.
    void MoveRoll(double shift)
    {
        double held = RollFrame.Margin.Left, rest = Math.Max(0, shift), jump = held - shift + rest;
        RollFrame.Margin = new Thickness(-rest, 0, 0, 0);
        RollFrame.ClearValue(WidthProperty);
        PianoRoll.RenderTransform = rollPlace;
        EmptyScoreGuide.RenderTransform = guidePlace;
        // The guide is centred, so it moves half as far.
        Motion.To(guidePlace, TranslateTransform.XProperty, rest / 2, PaneSpring, jump: jump / 2);
        Motion.To(rollPlace, TranslateTransform.XProperty, rest, PaneSpring, jump: jump, settled: RestRoll);
    }

    void RestRoll()
    {
        RollFrame.Margin = default;
        Motion.To(guidePlace, TranslateTransform.XProperty, 0, PaneSpring, animate: false);
        Motion.To(rollPlace, TranslateTransform.XProperty, 0, PaneSpring, animate: false);
    }

    string[] shownTracks = [];

    // Track rows are reused or rebuilt in place. A row that now holds another
    // position's track travels from there, and a new one fades in.
    void MoveTrackRows(double scroll)
    {
        int count = project.Tracks.Count;
        bool same = shownTracks.Length == count;
        for (int i = 0; same && i < count; i++) same = shownTracks[i] == project.Tracks[i].Id;
        if (same) return;
        var before = shownTracks;
        shownTracks = project.Tracks.Select(t => t.Id).ToArray();
        // Nothing in common means another project, not an edit.
        if (!Motion.Enabled || !IsLoaded || !shownTracks.Any(before.Contains)) return;
        var first = (Border)TrackList.Children[0];
        double pitch = first.Height + first.Margin.Bottom;
        if (scroll == 0) scroll = TrackScrollViewer.VerticalOffset;
        int top = Math.Max(0, (int)(scroll / pitch) - 1);
        int bottom = Math.Min(count, (int)((scroll + TrackScrollViewer.ViewportHeight) / pitch) + 2);
        for (int i = top; i < bottom; i++)
        {
            int from = Array.IndexOf(before, shownTracks[i]);
            if (from == i) continue;
            foreach (var row in new[] { TrackList.Children[i], LaneList.Children[i] })
                if (from < 0) Motion.Enter(row, 0, -12);
                else Motion.Travel(row, 0, (from - i) * pitch, Spring.Snappy);
        }
    }

    // A theme repaints everything at once. Cross-fade the open windows instead of flashing them.
    void SwitchTheme(int index)
    {
        Action change = () => ApplyUiTheme(index);
        if (IsLoaded && index != currentThemeIndex)
        {
            foreach (Window child in OwnedWindows)
                if (child is not StageWindow && child.Content is Grid view)
                {
                    var rest = change;
                    change = () => Motion.Dissolve(view, rest);
                }
            Motion.Dissolve(RootGrid, change);
        }
        else change();
    }
}
