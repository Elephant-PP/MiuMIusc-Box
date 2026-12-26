using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MusicBox.App;

public partial class MainWindow
{
    readonly DispatcherTimer transportDismiss = new() { Interval = TimeSpan.FromMilliseconds(380) };
    bool fitEditorOnOpen = true;
    bool transportExpanded, keyboardTransport;
    Grid? openFlyout;
    Button? flyoutSource;

    void WireArrangement()
    {
        WireTimeline(Overview);
        Overview.SizeChanged += (_, _) => CancelScrub();
        WireStudio();
        WireHoverMenus();
        OptionsButton.Click += (_, _) => ToggleFlyout(OptionsPanel, OptionsButton, ImportButton);
        OutputButton.Click += (_, _) => ToggleFlyout(OutputPanel, OutputButton, LoopCheck);
        ForwardButton.Click += (_, _) =>
        {
            audio.Seek(Math.Min(audio.Duration, audio.Position + 5));
            UpdateClock();
            if (EditorPane.IsVisible) PianoRoll.RevealTick(PianoRoll.Playhead);
        };
        foreach (var command in new[] { ImportButton, ExportButton, PrefsButton, DebugButton, HelpButton })
            command.Click += (_, _) => CloseFlyout(true);

        PreviewMouseDown += (_, _) =>
        {
            keyboardTransport = false;
            CancelMenuTimer();
            if (openFlyout != null && !openFlyout.IsMouseOver && flyoutSource?.IsMouseOver != true)
                CloseFlyout(false);
        };
        Deactivated += (_, _) =>
        {
            CancelScrub();
            CancelMenuTimer();
            if (!ThemeBox.IsDropDownOpen) CloseFlyout(false);
            ScheduleCollapse();
        };
        TopGlass.SizeChanged += (_, change) =>
        {
            if (transportExpanded && change.PreviousSize.Width > 0 && Math.Abs(change.PreviousSize.Width - RestingTransport) < 1)
                RevealTransport(true);
            FitStatus();
        };
        TransportDeck.SizeChanged += (_, _) => FitStatus();
        // Beside the open bar a narrow window has room for a few letters at most. Show none instead.
        void FitStatus() => StatusText.Opacity =
            TransportDeck.ActualWidth - TopGlass.ActualWidth - KeyboardToggle.ActualWidth < 100 ? 0 : 1;
        // Use the same one-shot timer for both dwell and departure. Crossing
        // the corner on the way to a key should not open the playback tools, and
        // neither should reaching for the volume, which is always at hand.
        HoverTransport.MouseEnter += (_, _) => { if (transportExpanded) transportDismiss.Stop(); };
        PlayTools.MouseEnter += (_, _) =>
        {
            transportDismiss.Stop();
            if (transportExpanded || Mouse.Captured != null) return;
            transportDismiss.Interval = TimeSpan.FromMilliseconds(170);
            transportDismiss.Start();
        };
        HoverTransport.MouseLeave += (_, _) => ScheduleCollapse();
        HoverTransport.GotKeyboardFocus += (_, _) =>
        {
            if (!Keyboard.IsKeyDown(Key.Tab) && HoverTransport.IsMouseOver) return;
            keyboardTransport = true;
            SetTransportExpanded(true);
        };
        HoverTransport.LostKeyboardFocus += (_, _) => ScheduleCollapse();
        PlayTools.PreviewTouchDown += (_, _) => SetTransportExpanded(true);
        transportDismiss.Tick += (_, _) =>
        {
            transportDismiss.Stop();
            if (!transportExpanded)
            {
                if (PlayTools.IsMouseOver && IsActive && Mouse.Captured == null) SetTransportExpanded(true);
                return;
            }
            if (HoverTransport.IsMouseOver || openFlyout == OutputPanel ||
                (keyboardTransport && HoverTransport.IsKeyboardFocusWithin) || HoverTransport.IsMouseCaptureWithin) return;
            SetTransportExpanded(false);
        };
        HoverTransport.LostMouseCapture += (_, _) => ScheduleCollapse();
        Closed += (_, _) => { transportDismiss.Stop(); CancelMenuTimer(); };

        TrackScrollViewer.ScrollChanged += (_, e) =>
        {
            if (e.OriginalSource == TrackScrollViewer && ArrangementPane.IsVisible && e.VerticalChange != 0 &&
                Math.Abs(LaneScrollViewer.VerticalOffset - e.VerticalOffset) > 0.5)
                LaneScrollViewer.ScrollToVerticalOffset(e.VerticalOffset);
        };
        LaneScrollViewer.ScrollChanged += (_, e) =>
        {
            if (e.OriginalSource != LaneScrollViewer || !ArrangementPane.IsVisible) return;
            LaneScrollbar.Maximum = LaneScrollViewer.ScrollableHeight;
            LaneScrollbar.ViewportSize = LaneScrollbar.LargeChange = e.ViewportHeight;
            LaneScrollbar.Value = e.VerticalOffset;
            LaneScrollbar.Visibility = LaneScrollbar.Maximum > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (LibraryPane.IsVisible && Math.Abs(TrackScrollViewer.VerticalOffset - e.VerticalOffset) > 0.5)
                TrackScrollViewer.ScrollToVerticalOffset(e.VerticalOffset);
            UpdateVisibleLanes();
        };
        LaneScrollbar.Scroll += (_, e) => LaneScrollViewer.ScrollToVerticalOffset(e.NewValue);
        ArrangementPane.IsVisibleChanged += (_, _) =>
        {
            if (ArrangementPane.IsVisible) UpdateVisibleLanes();
        };
    }

    TrackLaneView CreateLane(int index)
    {
        var lane = new TrackLaneView { Margin = new Thickness(0, 0, 0, 8) };
        lane.SetResourceReference(FocusVisualStyleProperty, "ScoreKeyFocus");
        lane.SetInViewport(false);
        lane.GotKeyboardFocus += (_, _) => SelectTrack(index);
        lane.PreviewMouseLeftButtonDown += (_, _) => SelectTrack(index);
        WireTimeline(lane);
        lane.SeekRequested += tick =>
        {
            SelectTrack(index);
            SeekArrangement(tick);
        };
        lane.EditRequested += () =>
        {
            SelectTrack(index);
            SetEditorMode(true);
        };
        lane.MouseRightButtonUp += (_, e) =>
        {
            SelectTrack(index);
            ShowTrackMenu(lane, index);
            e.Handled = true;
        };
        return lane;
    }

    int firstVisibleLane, lastVisibleLane;

    void UpdateVisibleLanes()
    {
        if (LaneList.Children.Count == 0) return;
        var lane = (TrackLaneView)LaneList.Children[0];
        double row = lane.Height + lane.Margin.Bottom;
        double top = LaneScrollViewer.VerticalOffset;
        int count = LaneList.Children.Count;
        int first = Math.Min(count, Math.Max(0, (int)(top / row) - 2));
        int last = Math.Min(count, 3 + (int)((top + LaneScrollViewer.ViewportHeight) / row));
        for (int i = firstVisibleLane; i < Math.Min(count, lastVisibleLane); i++)
            if (i < first || i >= last) ((TrackLaneView)LaneList.Children[i]).SetInViewport(false);
        firstVisibleLane = first;
        lastVisibleLane = last;
        for (int i = first; i < last; i++)
        {
            var visible = (TrackLaneView)LaneList.Children[i];
            visible.SetInViewport(true);
            visible.SetPlayhead(Overview.Value);
        }
    }

    void FitNewDocument()
    {
        fitEditorOnOpen = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            PianoRoll.Fit();
            PianoRoll.RevealTick(PianoRoll.Playhead);
        });
    }

    void SetEditorMode(bool editing)
    {
        CancelScrub();
        ArrangementPane.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        EditorPane.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        LayoutKeyboard();
        // The views sit side by side, in the order of the switch above them.
        Motion.Enter(editing ? EditorPane : ArrangementPane, editing ? 16 : -16, large: true);
        if (editing) StopPreview();
        SetModeIndicator(editing, animate: true);
        if (editing)
        {
            if (fitEditorOnOpen) FitNewDocument();
            else PianoRoll.RevealTick(PianoRoll.Playhead);
            PianoRoll.InvalidateVisual();
            PianoRoll.Focus();
        }
        else
        {
            PianoRoll.Selected.Clear();
            UpdateStatus();
            if (LibraryPane.IsVisible) LaneScrollViewer.ScrollToVerticalOffset(TrackScrollViewer.VerticalOffset);
            if (activeTrack < LaneList.Children.Count) LaneList.Children[activeTrack].Focus();
        }
    }

    void ScheduleCollapse()
    {
        transportDismiss.Stop();
        if (transportExpanded)
        {
            transportDismiss.Interval = TimeSpan.FromMilliseconds(380);
            transportDismiss.Start();
        }
    }

    void SetTransportExpanded(bool expand)
    {
        transportDismiss.Stop();
        if (expand == transportExpanded) return;
        transportExpanded = expand;
        if (!expand) keyboardTransport = false;
        if (expand)
        {
            if (TopGlass.Inset > 0) RevealTransport(true);
            AnimateSurface(TransportExtras, true, new Point(1, 0.5));
            return;
        }
        // The bar only shrinks once its cover has closed. Until then the glass keeps its width.
        AnimateSurface(TransportExtras, false, new Point(1, 0.5), collapse: false);
        RevealTransport(false);
    }

    // Reveal the glass from its resting end. Only its left edge moves, so the volume, the
    // play button and the shared backdrop stay where they are during the transition.
    // 0 shows volume and play alone and 1 the whole bar.
    static readonly DependencyProperty TransportRevealProperty = DependencyProperty.Register("TransportReveal",
        typeof(double), typeof(MainWindow), new PropertyMetadata(1d, (d, e) => ((MainWindow)d).UncoverTransport((double)e.NewValue)));

    double RestingTransport => TopGlass.ActualWidth - TransportExtras.DesiredSize.Width;

    void UncoverTransport(double shown) =>
        TopGlass.Inset = Motion.Enabled ? TransportExtras.DesiredSize.Width * (1 - Math.Clamp(shown, 0, 1)) : 0;

    void RevealTransport(bool opening)
    {
        bool fromRest = opening && TopGlass.Inset == 0;
        // The property may already be 0. Cover the new width before it is drawn for the first time.
        if (fromRest) UncoverTransport(0);
        Motion.To(this, TransportRevealProperty, opening ? 1 : 0, new Spring(opening ? .34 : .26, opening ? .9 : 1),
            TransportExtras.IsVisible, from: fromRest ? 0 : null,
            settled: () =>
            {
                if (transportExpanded) return;
                TransportExtras.Visibility = Visibility.Collapsed;
                TopGlass.Inset = 0;
            });
    }

    // Hover is a preview. A click pins it and transfers keyboard focus.
    // A single delayed action covers the gap between a trigger and its panel.
    readonly DispatcherTimer menuTimer = new();
    bool previewMenu;
    Button? pendingMenu;

    void WireHoverMenus()
    {
        void Wire(Button source, Grid panel)
        {
            source.MouseEnter += (_, e) =>
            {
                if (e.StylusDevice != null || !IsActive || Mouse.Captured != null ||
                    e.LeftButton != MouseButtonState.Released || ThemeBox.IsDropDownOpen ||
                    openFlyout != null && !previewMenu) return;
                CancelMenuTimer();
                if (openFlyout != panel) DelayMenu(source);
            };
            source.MouseLeave += (_, _) =>
            {
                if (pendingMenu == source) CancelMenuTimer();
                if (previewMenu && pendingMenu == null) DelayMenu(null);
            };
            panel.MouseEnter += (_, _) => { if (openFlyout == panel) CancelMenuTimer(); };
            panel.MouseLeave += (_, _) => { if (previewMenu && openFlyout == panel && pendingMenu == null) DelayMenu(null); };
            panel.LostMouseCapture += (_, _) =>
            {
                if (previewMenu && openFlyout == panel && pendingMenu == null && !panel.IsMouseOver) DelayMenu(null);
            };
        }
        Wire(FileButton, FilePanel);
        Wire(OptionsButton, OptionsPanel);
        Wire(OutputButton, OutputPanel);
        ThemeBox.DropDownClosed += (_, _) =>
        {
            if (previewMenu && openFlyout == OptionsPanel) DelayMenu(null);
        };
        menuTimer.Tick += (_, _) =>
        {
            var source = pendingMenu;
            CancelMenuTimer();
            if (openFlyout != null && !previewMenu || ThemeBox.IsDropDownOpen ||
                openFlyout?.IsMouseCaptureWithin == true) return;
            if (source == null)
            {
                if (previewMenu && openFlyout?.IsMouseOver != true && flyoutSource?.IsMouseOver != true)
                    CloseFlyout(openFlyout?.IsKeyboardFocusWithin == true);
                return;
            }
            if (!IsActive || !source.IsMouseOver || !source.IsEnabled || Mouse.Captured != null) return;
            if (source == FileButton) ShowFileRoot();
            OpenFlyout(source == FileButton ? FilePanel : source == OptionsButton ? OptionsPanel : OutputPanel, source, true);
        };
    }

    void DelayMenu(Button? source)
    {
        menuTimer.Stop();
        pendingMenu = source;
        menuTimer.Interval = TimeSpan.FromMilliseconds(source == null ? 340 : previewMenu ? 180 : 270);
        menuTimer.Start();
    }

    void CancelMenuTimer()
    {
        menuTimer.Stop();
        pendingMenu = null;
    }

    void OpenFlyout(Grid panel, Button source, bool previewOnly)
    {
        // Adjacent triggers share the same popup area. Retire the previous
        // panel before sampling the backdrop for the next one.
        CloseFlyout(false, immediate: true);
        if (panel == FilePanel) ShowFileRoot();
        previewMenu = previewOnly;
        openFlyout = panel;
        flyoutSource = source;
        source.SetResourceReference(BackgroundProperty, "StudioVoiceFill");
        ToolTipService.SetIsEnabled(source, false);
        if (panel == OutputPanel)
        {
            // The bar gives up controls in a narrow window, so its panel looks for the button.
            double centre = source.TranslatePoint(new Point(source.ActualWidth / 2, 0), RootGrid).X;
            panel.Margin = new Thickness(0, 0, Math.Max(12, RootGrid.ActualWidth - centre - panel.Width / 2), panel.Margin.Bottom);
        }
        AnimateSurface(panel, true, panel.RenderTransformOrigin);
    }

    void ToggleFlyout(Grid panel, Button source, Control initialFocus)
    {
        CancelMenuTimer();
        if (openFlyout == panel && !previewMenu) { CloseFlyout(true); return; }
        if (openFlyout != panel) OpenFlyout(panel, source, false);
        previewMenu = false;
        if (!initialFocus.IsVisible) panel.UpdateLayout();
        initialFocus.Focus();
    }

    void CloseFlyout(bool restoreFocus, bool immediate = false)
    {
        CancelMenuTimer();
        if (openFlyout == null) return;
        if (previewMenu && !openFlyout.IsKeyboardFocusWithin) restoreFocus = false;
        previewMenu = false;
        var panel = openFlyout;
        var source = flyoutSource!;
        openFlyout = null;
        flyoutSource = null;
        source.ClearValue(BackgroundProperty);
        source.ClearValue(ToolTipService.IsEnabledProperty);
        if (restoreFocus) source.Focus();
        if (immediate) panel.Visibility = Visibility.Collapsed;
        else AnimateSurface(panel, false, panel.RenderTransformOrigin);
        if (panel == OutputPanel) ScheduleCollapse();
    }

    // Animate the composited surface, never the workspace's measured width, on each frame.
    // It springs out of its button and leaves quickly, from wherever it is at that moment.
    static void AnimateSurface(FrameworkElement surface, bool opening, Point origin, bool collapse = true)
    {
        bool visible = surface.Visibility == Visibility.Visible;
        surface.IsHitTestVisible = opening;
        surface.IsEnabled = opening;
        surface.Visibility = Visibility.Visible;
        surface.RenderTransformOrigin = origin;
        if (surface.RenderTransform is not ScaleTransform { IsFrozen: false } scale)
            surface.RenderTransform = scale = new ScaleTransform();
        var spring = opening ? new Spring(.32, .78) : new Spring(.24, 1);
        double small = opening ? .72 : .86;
        Motion.To(scale, ScaleTransform.ScaleXProperty, opening ? 1 : small, spring, from: visible ? null : small);
        Motion.To(scale, ScaleTransform.ScaleYProperty, opening ? 1 : small, spring, from: visible ? null : small);
        Motion.Fade(surface, opening ? 1 : 0, opening ? 130 : 140, from: visible ? null : 0, settled: () =>
        {
            if (!opening && collapse) surface.Visibility = Visibility.Collapsed;
        });
    }

    bool HandleArrangementShortcut(KeyEventArgs e, bool ctrl, bool shift)
    {
        CancelMenuTimer();
        if (previewMenu && openFlyout?.IsKeyboardFocusWithin != true)
        {
            CloseFlyout(false);
            if (e.Key == Key.Escape) { e.Handled = true; return true; }
        }
        if (openFlyout == null && preview != null && e.Key is Key.Space or Key.Escape)
        {
            StopPreview();
            e.Handled = true;
            return true;
        }
        if (openFlyout != null)
        {
            if (openFlyout == FilePanel && NavigateFileMenu(e.Key))
            {
                e.Handled = true;
                return true;
            }
            if (e.Key == Key.Escape && !ThemeBox.IsDropDownOpen)
            {
                CloseFlyout(true);
                e.Handled = true;
            }
            return true;
        }
        if (e.Key == Key.Escape && transportExpanded)
        {
            if (HoverTransport.IsKeyboardFocusWithin) (EditorPane.IsVisible ? EditorButton : ArrangementButton).Focus();
            SetTransportExpanded(false);
            e.Handled = true;
            return true;
        }
        if (Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem or Slider) return false;
        if (!ctrl && !shift && Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.E)
        {
            if (!e.IsRepeat) SetEditorMode(!EditorPane.IsVisible);
            e.Handled = true;
            return true;
        }
        // A toolbar is a single Tab stop. Let WPF cycle focus inside it before
        // applying the piano roll shortcuts to any selected notes.
        if (ModeSelect.IsKeyboardFocusWithin && e.Key is Key.Left or Key.Right or Key.Space or Key.Enter)
        {
            if (Keyboard.Modifiers == ModifierKeys.None)
            {
                var target = e.Key switch
                {
                    Key.Left => ArrangementButton,
                    Key.Right => EditorButton,
                    _ => EditorButton.IsKeyboardFocused ? EditorButton : ArrangementButton
                };
                target.IsChecked = true;
                target.Focus();
                e.Handled = true;
            }
            return true;
        }
        if (Keyboard.FocusedElement is Button { Parent: StackPanel group } &&
            KeyboardNavigation.GetDirectionalNavigation(group) == KeyboardNavigationMode.Cycle &&
            e.Key is Key.Left or Key.Right) return true;
        if (Keyboard.FocusedElement is ScoreOverview && e.Key is Key.Left or Key.Right or Key.Home or Key.End) return true;
        if (Keyboard.FocusedElement is PerformanceKeyboard && e.Key is Key.Left or Key.Right or Key.Enter) return true;
        if (Keyboard.FocusedElement is TrackLaneView && e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.Enter)
            return true;
        // Always reveal a new note selection before the user can edit or delete it.
        if (!EditorPane.IsVisible && ((ctrl && e.Key == Key.A) ||
            (e.Key == Key.V && (!ctrl || clipboard.Count > 0)))) SetEditorMode(true);
        return false;
    }
}
