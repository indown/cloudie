using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using Cloudie.App.Controls;
using Cloudie.App.Services;
using Cloudie.App.ViewModels;
using Cloudie.App.Views;
using Cloudie.Core.Settings;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;
using VirtualKey = Windows.System.VirtualKey;

namespace Cloudie.App;

public sealed partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; } = new();

    private const int MinWidth = 960;
    private const int MinHeight = 600;
    /// <summary>Where the sidebar ends: its 8 px inset on both sides plus SidebarWidth (Styles/Theme.xaml).</summary>
    private const double SidebarEdge = 256;
    /// <summary>The floating player and the notices keep this distance from the window edges and from the sidebar.</summary>
    private const double FloatInset = 12;
    /// <summary>How far a page has to scroll before content passing under the toolbar is fully faded.</summary>
    private const double TopEdgeRamp = 40;
    /// <summary>Where the now-playing page rests while hidden: a little below its place, from where it rises.</summary>
    private static readonly Vector3 NowPlayingRest = new(0, 56, 0);

    private readonly DispatcherQueueTimer _suggestTimer;
    private readonly DispatcherQueueTimer _placementTimer;
    private readonly DispatcherQueueTimer _nowPlayingTimer;
    private readonly DispatcherQueueTimer _playerSlideTimer;
    private NavigationEntry? _selectedEntry;
    /// <summary>The playlist row whose context menu is open; the menu is shared by all rows.</summary>
    private NavigationEntry? _menuEntry;
    private bool _suppressNavigation;
    private CancellationTokenSource? _suggestCts;
    private CancellationTokenSource? _ambientCts;
    /// <summary>The cover of the list on screen, when the page has one: it colours the backdrop instead of the playing song.</summary>
    private string? _pageArtwork;
    private Page? _watchedPage;
    private ScrollViewer? _pageScroller;
    private RectInt32[] _passthrough = [];
    private bool _regionsQueued;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleStrip);
        // Unpackaged, the taskbar and Alt+Tab would show the stock window icon without this.
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Cloudie.ico"));
        RestorePlacement();
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        // 跟随系统: when Windows switches theme the content follows, and so must the caption buttons.
        Root.ActualThemeChanged += (_, _) => PaintCaptionButtons();
        _suggestTimer = DispatcherQueue.CreateTimer();
        _suggestTimer.Interval = TimeSpan.FromMilliseconds(250);
        _suggestTimer.IsRepeating = false;
        _suggestTimer.Tick += (_, _) => _ = LoadSuggestionsAsync();
        _placementTimer = DispatcherQueue.CreateTimer();
        _placementTimer.Interval = TimeSpan.FromMilliseconds(500);
        _placementTimer.IsRepeating = false;
        _placementTimer.Tick += (_, _) => RememberPlacement();
        // Outlasts the fade-out of the now-playing page, which is then taken out of the tree.
        _nowPlayingTimer = DispatcherQueue.CreateTimer();
        _nowPlayingTimer.Interval = TimeSpan.FromMilliseconds(360);
        _nowPlayingTimer.IsRepeating = false;
        _nowPlayingTimer.Tick += (_, _) =>
        {
            if (!ViewModel.Player.ShowNowPlaying) NowPlaying.Visibility = Visibility.Collapsed;
        };
        _playerSlideTimer = DispatcherQueue.CreateTimer();
        _playerSlideTimer.Interval = TimeSpan.FromMilliseconds(500);
        _playerSlideTimer.IsRepeating = false;
        _playerSlideTimer.Tick += (_, _) => ElementCompositionPreview.GetElementVisual(PlayerHost).ImplicitAnimations = null;
        // The now-playing page waits below its place, transparent; PresentNowPlaying moves it in and out.
        NowPlaying.Opacity = 0;
        NowPlaying.Translation = NowPlayingRest;
        if (Motion.Enabled)
        {
            NowPlaying.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
            NowPlaying.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(340) };
        }
        AppWindow.Changed += (_, args) =>
        {
            if (!args.DidSizeChange && !args.DidPositionChange) return;
            _placementTimer.Stop();
            _placementTimer.Start();
        };
        Closed += (_, _) =>
        {
            _placementTimer.Stop();
            RememberPlacement();
            ViewModel.Player.SavePosition();
        };
        Root.Loaded += (_, _) =>
        {
            Root.XamlRoot.Changed += (_, _) => QueueRegions();   // another display, another scale
            LayoutToolbar();
            // Start with focus on the sidebar, and quietly: left to itself the first focus lands in the search field
            // (a caret, and Space types) or shows a focus rectangle before a single key was pressed.
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, FocusSidebar);
        };
        Root.SizeChanged += (_, _) => LayoutToolbar();
        Root.PreviewKeyDown += Root_PreviewKeyDown;
        // handledEventsToo: buttons and list rows mark the press handled, and the side buttons work over them too.
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Root_PointerPressed), handledEventsToo: true);
        foreach (var control in TitleBarControls) control.SizeChanged += (_, _) => QueueRegions();
        ViewModel.NavigateRequested += Navigate;
        ViewModel.MenuRebuilt += () =>
        {
            // Reloading the account replaces every row; keep the same destination highlighted.
            if (_selectedEntry is not { } previous) return;
            _selectedEntry = Find(previous.Kind, previous.Id);
            Select(_selectedEntry);
        };
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.Player.PropertyChanged += OnPlayerChanged;
        // Rows fade out where they leave the list, under the wordmark and above the account.
        ScrollEdgeFade.Attach(NavList);
        ViewModel.Load();
        _selectedEntry = Find(NavigationKind.Home, 0);
        Select(_selectedEntry);
        ContentFrame.Navigate(typeof(HomePage));
        _ = RefreshAmbientAsync();
    }

    // MARK: Window placement

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>AppWindow sizes are physical pixels; the limits above are meant in logical ones.</summary>
    private double Scale => GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;

    /// <summary>Last size and position, kept on a display that still exists; first run gets a sensible default.</summary>
    private void RestorePlacement()
    {
        var scale = Scale;
        var minWidth = (int)(MinWidth * scale);
        var minHeight = (int)(MinHeight * scale);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = minWidth;
            presenter.PreferredMinimumHeight = minHeight;
        }
        var saved = App.Services.Settings.WindowPlacement;
        if (saved is null)
        {
            AppWindow.Resize(new SizeInt32((int)(1280 * scale), (int)(820 * scale)));
            return;
        }
        var area = DisplayArea.GetFromRect(new RectInt32(saved.X, saved.Y, saved.Width, saved.Height), DisplayAreaFallback.Nearest).WorkArea;
        var fit = saved.FitInto(area.X, area.Y, area.Width, area.Height, minWidth, minHeight);
        AppWindow.MoveAndResize(new RectInt32(fit.X, fit.Y, fit.Width, fit.Height));
        if (saved.IsMaximized && AppWindow.Presenter is OverlappedPresenter overlapped) overlapped.Maximize();
    }

    /// <summary>Stores the normal bounds; while maximized or minimized only the flag changes.</summary>
    private void RememberPlacement()
    {
        var settings = App.Services.Settings;
        var state = (AppWindow.Presenter as OverlappedPresenter)?.State ?? OverlappedPresenterState.Restored;
        if (state != OverlappedPresenterState.Restored)
        {
            if (settings.WindowPlacement is { } previous) settings.WindowPlacement = previous with { IsMaximized = state == OverlappedPresenterState.Maximized };
            return;
        }
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        if (size.Width <= 0 || size.Height <= 0) return;
        settings.WindowPlacement = new WindowPlacement(position.X, position.Y, size.Width, size.Height, IsMaximized: false);
    }

    // MARK: Launched again

    private const int SW_RESTORE = 9;

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    /// <summary>
    /// Cloudie was launched while it is running: the window comes back instead of a second one opening. Out of the
    /// taskbar if it was minimized (maximized again if that is what it was), then in front of everything. The
    /// launching process has passed on its leave to take the foreground; where Windows refuses all the same, it
    /// flashes the taskbar button.
    /// </summary>
    public void BringToFront()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        SetForegroundWindow(hwnd);
    }

    // MARK: Theme

    public void ApplyTheme(AppTheme theme)
    {
        Root.RequestedTheme = theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        PaintCaptionButtons();
    }

    /// <summary>
    /// The minimise / maximise / close buttons are drawn by the shell in the Windows theme, not the app's: with
    /// 深色 chosen on a light system they came out dark on dark. Their colours follow the content's theme instead,
    /// and the now-playing page, which is dark in either theme, gets the light glyphs while it is up.
    /// </summary>
    private void PaintCaptionButtons()
    {
        var bar = AppWindow.TitleBar;
        var dark = ViewModel.Player.ShowNowPlaying || Root.ActualTheme == ElementTheme.Dark;
        var foreground = dark ? Colors.White : Color.FromArgb(255, 0x1C, 0x1C, 0x1E);
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = foreground;
        bar.ButtonHoverForegroundColor = foreground;
        bar.ButtonPressedForegroundColor = foreground;
        bar.ButtonInactiveForegroundColor = dark ? Color.FromArgb(0x80, 255, 255, 255) : Color.FromArgb(0x99, 0, 0, 0);
        bar.ButtonHoverBackgroundColor = dark ? Color.FromArgb(0x1A, 255, 255, 255) : Color.FromArgb(0x14, 0, 0, 0);
        bar.ButtonPressedBackgroundColor = dark ? Color.FromArgb(0x33, 255, 255, 255) : Color.FromArgb(0x26, 0, 0, 0);
    }

    // MARK: Caption strip
    //
    // TitleStrip, the top 48 px of the window, is the title bar: Windows drags the window by it and takes every
    // click in it, whatever XAML has drawn on top. The controls that live in that strip are handed back to XAML
    // as "passthrough" rectangles, in physical pixels, each time one of them moves, appears or disappears.

    private FrameworkElement[] TitleBarControls => [BackButton, InlineTitle, SearchBox, CollapseButton];

    /// <summary>The search field grows with the window; it stays in the middle of the content area, above the player.</summary>
    private void LayoutToolbar()
    {
        var room = Root.ActualWidth - SidebarEdge;
        if (room > 0) SearchBox.Width = Math.Clamp(room * 0.36, 220, 380);
        QueueRegions();
    }

    /// <summary>Once per burst of changes, and after the layout pass that goes with them.</summary>
    private void QueueRegions()
    {
        if (_regionsQueued) return;
        _regionsQueued = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _regionsQueued = false;
            UpdateTitleBarRegions();
        });
    }

    private void UpdateTitleBarRegions()
    {
        if (Root.XamlRoot is not { } xamlRoot) return;
        var scale = xamlRoot.RasterizationScale;
        var rects = new List<RectInt32>();
        foreach (var control in TitleBarControls)
        {
            if (!IsShown(control) || control.ActualWidth <= 0 || control.ActualHeight <= 0) continue;
            var bounds = control.TransformToVisual(null).TransformBounds(new Rect(0, 0, control.ActualWidth, control.ActualHeight));
            rects.Add(new RectInt32(
                (int)Math.Floor(bounds.X * scale), (int)Math.Floor(bounds.Y * scale),
                (int)Math.Ceiling(bounds.Width * scale), (int)Math.Ceiling(bounds.Height * scale)));
        }
        if (rects.SequenceEqual(_passthrough)) return;
        _passthrough = [.. rects];
        try
        {
            InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, _passthrough);
        }
        catch (Exception error)
        {
            App.Services.Log.Warn($"title bar regions: {error.Message}");
        }
    }

    /// <summary>Visible itself and inside nothing collapsed: a child keeps its last size when a parent is hidden.</summary>
    private bool IsShown(FrameworkElement element)
    {
        for (DependencyObject? node = element; node is not null && !ReferenceEquals(node, Root); node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: Visibility.Collapsed }) return false;
        }
        return true;
    }

    // MARK: Navigation

    public void Navigate(NavigationEntry entry)
    {
        var pageType = entry.Kind switch
        {
            NavigationKind.Home => typeof(HomePage),
            NavigationKind.DailySongs => typeof(TrackListPage),
            NavigationKind.Playlist => typeof(TrackListPage),
            NavigationKind.Fm => typeof(FmPage),
            NavigationKind.Search => typeof(SearchPage),
            NavigationKind.Settings => typeof(SettingsPage),
            _ => typeof(HomePage)
        };
        object? parameter = entry.Kind switch
        {
            NavigationKind.DailySongs => TrackListRequest.DailySongs(),
            NavigationKind.Playlist => TrackListRequest.Playlist(entry.Id, entry.Title),
            NavigationKind.Search => entry.Title,
            _ => null
        };
        ViewModel.Player.ShowNowPlaying = false;
        ContentFrame.Navigate(pageType, parameter);
    }

    /// <summary>
    /// Opens a list page for a name clicked anywhere in the window: an artist or an album in a song row, in the
    /// player, on the now-playing page (which gives way first). Asking for the page that is already there changes
    /// nothing, so an artist's name on the artist's own page does not put a second copy on the back stack.
    /// </summary>
    public void Open(TrackListRequest request)
    {
        ViewModel.Player.ShowNowPlaying = false;
        if (!Shows(request)) ContentFrame.Navigate(typeof(TrackListPage), request);
    }

    /// <summary>True while that list is the page in view: a link to it would lead nowhere.</summary>
    public bool IsShowing(TrackListRequest request) => !ViewModel.Player.ShowNowPlaying && Shows(request);

    private bool Shows(TrackListRequest request) =>
        ContentFrame.Content is TrackListPage { ViewModel.Request: { } shown } && shown.Kind == request.Kind && shown.Id == request.Id;

    private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressNavigation) return;
        if (NavList.SelectedItem is not NavigationEntry entry || entry.IsPassive) return;
        if (entry.Kind == NavigationKind.NewPlaylist)
        {
            _ = CreatePlaylistAsync();
            return;
        }
        // The list reports a selection made in code (Select) only once it has loaded, long after the suppression
        // is over: the row of the page that is already showing must not open that page a second time.
        var showing = _selectedEntry is { } current && current.Kind == entry.Kind && current.Id == entry.Id;
        _selectedEntry = entry;
        if (!showing) Navigate(entry);
    }

    /// <summary>
    /// Rows are recycled between kinds, so each is set up for what it shows now: headers and separators take
    /// neither pointer nor focus, playlists that can be edited get the shared context menu on the whole row.
    /// </summary>
    private void NavList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.ItemContainer is not ListViewItem row || args.Item is not NavigationEntry entry) return;
        row.IsEnabled = !entry.IsPassive;
        row.MinHeight = entry.Kind == NavigationKind.Separator ? 12 : 36;
        row.ContextFlyout = entry.CanEdit ? (MenuFlyout)Root.Resources["PlaylistMenu"] : null;
        AutomationProperties.SetName(row, entry.Title);
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.Player.ShowNowPlaying = false;
        if (ContentFrame.Content is not SettingsPage) ContentFrame.Navigate(typeof(SettingsPage));
    }

    private void Back_Click(object sender, RoutedEventArgs e) => GoBack();

    /// <summary>
    /// Back, from the toolbar button, Alt+Left, a keyboard's back key or the mouse's side button. With the
    /// now-playing page up, back is out of it: that page covers the one it would otherwise step away from.
    /// </summary>
    private void GoBack()
    {
        if (ViewModel.Player.ShowNowPlaying) ViewModel.Player.ShowNowPlaying = false;
        else if (ContentFrame.CanGoBack) ContentFrame.GoBack();
    }

    private void GoForward()
    {
        if (!ViewModel.Player.ShowNowPlaying && ContentFrame.CanGoForward) ContentFrame.GoForward();
    }

    /// <summary>
    /// The shortcuts made of arrow keys: Alt+Left / Alt+Right (and a keyboard's own back and forward keys) step
    /// through the pages, Ctrl+Left / Ctrl+Right through the queue. They are taken here, on the key's way down,
    /// before the control with focus sees it. An accelerator gets a key only if that control leaves it alone,
    /// and a slider takes every arrow whatever is held with it: with the volume or the scrubber focused (after a
    /// click on it) Ctrl+Right moved the slider one step and the song stayed. Text fields keep Ctrl+arrows for
    /// moving by words. A key held down acts once.
    /// </summary>
    private void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var left = e.Key == VirtualKey.Left;
        var right = e.Key == VirtualKey.Right;
        var alt = e.KeyStatus.IsMenuKeyDown;
        var ctrl = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        Action? action = null;
        if (e.Key == VirtualKey.GoBack || left && alt && !ctrl && !shift) action = GoBack;
        else if (e.Key == VirtualKey.GoForward || right && alt && !ctrl && !shift) action = GoForward;
        else if ((left || right) && ctrl && !alt && !shift && !IsTyping()) action = right ? SkipToNext : SkipToPrevious;
        if (action is null) return;
        e.Handled = true;
        if (!e.KeyStatus.WasKeyDown) action();
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void SkipToNext() => _ = ViewModel.Player.NextAsync();

    private void SkipToPrevious() => _ = ViewModel.Player.PreviousAsync();

    /// <summary>The side buttons of a mouse step back and forward, wherever the pointer is.</summary>
    private void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var buttons = e.GetCurrentPoint(Root).Properties;
        if (buttons.IsXButton1Pressed) GoBack();
        else if (buttons.IsXButton2Pressed) GoForward();
        else return;
        e.Handled = true;
    }

    private void Collapse_Click(object sender, RoutedEventArgs e) => ViewModel.Player.ShowNowPlaying = false;

    /// <summary>What the leaving page lent to the window goes back: its inline title and its colour.</summary>
    private void ContentFrame_Navigating(object sender, NavigatingCancelEventArgs e)
    {
        SetInlineTitle(null);
        _pageArtwork = null;
    }

    /// <summary>Keeps the sidebar highlight in step with the page, including after Back.</summary>
    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        BackButton.Visibility = ContentFrame.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
        SettingsSelection.Visibility = e.Content is SettingsPage ? Visibility.Visible : Visibility.Collapsed;
        var target = e.Content switch
        {
            HomePage => Find(NavigationKind.Home, 0),
            FmPage => Find(NavigationKind.Fm, 0),
            TrackListPage when e.Parameter is TrackListRequest request => request.Kind switch
            {
                TrackListKind.DailySongs => Find(NavigationKind.DailySongs, 0),
                TrackListKind.Playlist => Find(NavigationKind.Playlist, request.Id),
                _ => null
            },
            _ => null
        };
        // Settings, search, album and artist pages have no row: nothing stays highlighted.
        _selectedEntry = target;
        Select(target);
        WatchScroller(e.Content as Page);
        _ = RefreshAmbientAsync();
        QueueRegions();
    }

    /// <summary>
    /// Focus on the highlighted row (or the list). As pointer focus: programmatic focus draws the focus rectangle
    /// when nothing has been clicked yet, which is the case right after launch.
    /// </summary>
    private void FocusSidebar()
    {
        var row = NavList.SelectedItem is { } item ? NavList.ContainerFromItem(item) as Control : null;
        (row ?? NavList).Focus(FocusState.Pointer);
    }

    private NavigationEntry? Find(NavigationKind kind, long id) =>
        ViewModel.MenuItems.FirstOrDefault(m => m.Kind == kind && m.Id == id);

    /// <summary>Changes the highlighted row without navigating.</summary>
    private void Select(NavigationEntry? item)
    {
        if (ReferenceEquals(NavList.SelectedItem, item)) return;
        _suppressNavigation = true;
        try
        {
            NavList.SelectedItem = item;
        }
        finally
        {
            _suppressNavigation = false;
        }
    }

    // MARK: What pages lend to the window

    /// <summary>
    /// 紧凑标题: a list page whose header has scrolled out of view shows its name, and a way to play it, next to
    /// the back button; null takes it away again. The window clears it by itself when the page is left.
    /// </summary>
    public void SetInlineTitle(string? title, ICommand? play = null)
    {
        var show = title is { Length: > 0 };
        InlineTitleText.Text = title ?? string.Empty;
        InlineTitle.Command = show ? play : null;
        InlineTitle.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        QueueRegions();
    }

    /// <summary>The cover of the list on screen: the backdrop takes its colour from it for as long as the page stays.</summary>
    public void SetPageArtwork(string? coverUrl)
    {
        if (_pageArtwork == coverUrl) return;
        _pageArtwork = coverUrl;
        _ = RefreshAmbientAsync();
    }

    /// <summary>The backdrop's colour comes from the page's cover if it has one, otherwise from the song that is playing.</summary>
    private async Task RefreshAmbientAsync()
    {
        _ambientCts?.Cancel();
        var cts = _ambientCts = new CancellationTokenSource();
        var url = _pageArtwork ?? ViewModel.Player.CurrentTrack?.Album.PicUrl;
        if (string.IsNullOrEmpty(url))
        {
            Ambient.SetColor(null);
            return;
        }
        var colors = await ArtworkPalette.ExtractAsync(url, cts.Token);
        if (!cts.IsCancellationRequested) Ambient.SetColor(colors.Primary);
    }

    // MARK: Scroll edge

    /// <summary>
    /// Finds the scroller of the page that was just shown: the top edge effect follows its offset, and its
    /// scrollbar is kept clear of the caption buttons and the player (the scroller itself reaches the window
    /// edges, or nothing could scroll under the glass).
    /// </summary>
    private void WatchScroller(Page? page)
    {
        if (_pageScroller is not null) _pageScroller.ViewChanged -= PageScroller_ViewChanged;
        if (_watchedPage is not null) _watchedPage.Loaded -= WatchedPage_Loaded;
        _pageScroller = null;
        _watchedPage = page;
        UpdateTopEdge();
        if (page is null) return;
        if (page.IsLoaded) AttachScroller(page);
        else page.Loaded += WatchedPage_Loaded;
    }

    private void WatchedPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is Page page && ReferenceEquals(page, _watchedPage)) AttachScroller(page);
    }

    private void AttachScroller(Page page)
    {
        page.Loaded -= WatchedPage_Loaded;
        if (_pageScroller is not null) _pageScroller.ViewChanged -= PageScroller_ViewChanged;
        _pageScroller = page.FindDescendant<ScrollViewer>();
        if (_pageScroller is null) return;
        _pageScroller.ViewChanged += PageScroller_ViewChanged;
        if (FindVerticalScrollBar(_pageScroller) is { } bar) bar.Margin = new Thickness(0, 52, 0, 100);
        UpdateTopEdge();
    }

    private void PageScroller_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) => UpdateTopEdge();

    private void UpdateTopEdge() =>
        TopEdge.Opacity = _pageScroller is { } scroller ? Math.Clamp(scroller.VerticalOffset / TopEdgeRamp, 0, 1) : 0;

    /// <summary>The scroller's own bar, not one of a list nested in its content.</summary>
    private static ScrollBar? FindVerticalScrollBar(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollBar { Name: "VerticalScrollBar" } bar) return bar;
            if (child is ScrollContentPresenter) continue;
            if (FindVerticalScrollBar(child) is { } nested) return nested;
        }
        return null;
    }

    // MARK: Now playing

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerService.ShowNowPlaying):
                PresentNowPlaying();
                break;
            case nameof(PlayerService.CurrentTrack):
                _ = RefreshAmbientAsync();
                break;
        }
    }

    /// <summary>
    /// The now-playing page rises over the whole window and sinks away again. While it is up the toolbar is gone
    /// (its place in the caption strip goes back to dragging the window), the player moves to the middle of the
    /// window, and everything floating on the page is dark like the page itself.
    /// </summary>
    private void PresentNowPlaying()
    {
        var show = ViewModel.Player.ShowNowPlaying;
        _nowPlayingTimer.Stop();
        CollapseButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Toolbar.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        // While it fades out it is still there, in front of everything: it must not take the clicks meant for what reappears.
        NowPlaying.IsHitTestVisible = show;
        var theme = show ? ElementTheme.Dark : ElementTheme.Default;
        PlayerHost.RequestedTheme = theme;
        StatusToast.RequestedTheme = theme;
        UpdateToast.RequestedTheme = theme;
        if (show)
        {
            NowPlaying.Visibility = Visibility.Visible;
            // On the next tick: the transitions only run for an element that is already in the tree.
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!ViewModel.Player.ShowNowPlaying) return;
                NowPlaying.Opacity = 1;
                NowPlaying.Translation = Vector3.Zero;
            });
            // After the layout pass that gives the lyrics their rows: the page opens on the line being sung.
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (ViewModel.Player.ShowNowPlaying) NowPlaying.SyncLyrics();
            });
        }
        else
        {
            NowPlaying.Opacity = 0;
            NowPlaying.Translation = NowPlayingRest;
            _nowPlayingTimer.Start();
        }
        MoveFloating(centred: show);
        PaintCaptionButtons();
        QueueRegions();
    }

    /// <summary>The player and the notices sit in the middle of the content area, or of the window when the sidebar is covered.</summary>
    private void MoveFloating(bool centred)
    {
        var left = centred ? FloatInset : SidebarEdge + FloatInset;
        var player = new Thickness(left, 0, FloatInset, FloatInset);
        if (PlayerHost.Margin == player) return;
        if (Motion.Enabled && PlayerHost.IsLoaded) SlidePlayer();
        PlayerHost.Margin = player;
        StatusToast.Margin = new Thickness(left, 0, FloatInset, 104);
        UpdateToast.Margin = new Thickness(left, 56, FloatInset, 0);
    }

    /// <summary>
    /// Lets the player glide to its new place. The implicit animation is on only for the move: left on, the
    /// player would trail behind the window edge on every resize.
    /// </summary>
    private void SlidePlayer()
    {
        var visual = ElementCompositionPreview.GetElementVisual(PlayerHost);
        var compositor = visual.Compositor;
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.Target = "Offset";
        slide.InsertExpressionKeyFrame(1f, "this.FinalValue");
        slide.Duration = TimeSpan.FromMilliseconds(340);
        var animations = compositor.CreateImplicitAnimationCollection();
        animations["Offset"] = slide;
        visual.ImplicitAnimations = animations;
        _playerSlideTimer.Stop();
        _playerSlideTimer.Start();
    }

    // MARK: Notices

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A notice is read out when it appears or changes; the peer exists only while a screen reader is listening.
        if (e.PropertyName is nameof(MainViewModel.StatusMessage) or nameof(MainViewModel.IsStatusOpen) && ViewModel.IsStatusOpen)
        {
            FrameworkElementAutomationPeer.FromElement(StatusText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void StatusClose_Click(object sender, RoutedEventArgs e) => ViewModel.IsStatusOpen = false;

    private void UpdateClose_Click(object sender, RoutedEventArgs e) => ViewModel.IsUpdateOpen = false;

    // MARK: Playlist management

    /// <summary>"新建歌单" is a sidebar row: the previous highlight comes back unless a playlist was created.</summary>
    private async Task CreatePlaylistAsync()
    {
        var created = Content?.XamlRoot is { } root ? await PlaylistDialogs.CreateAsync(root) : null;
        if (created is null)
        {
            Select(_selectedEntry is { } previous ? Find(previous.Kind, previous.Id) : null);
            return;
        }
        // The account reloaded its playlists, so the new one already has a row.
        if (Find(NavigationKind.Playlist, created.Id) is { } entry) NavList.SelectedItem = entry;
        else Navigate(new NavigationEntry { Kind = NavigationKind.Playlist, Title = created.Name, Id = created.Id });
    }

    /// <summary>The menu is one object for all rows; the row it opened on is its Target.</summary>
    private void PlaylistMenu_Opening(object sender, object e) =>
        _menuEntry = (sender as MenuFlyout)?.Target is ListViewItem { Content: NavigationEntry entry } ? entry : null;

    private async void RenamePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (_menuEntry is not { } entry || Content?.XamlRoot is not { } root) return;
        var name = await PlaylistDialogs.RenameAsync(root, entry.Id, entry.Title);
        if (name is not null && ContentFrame.Content is TrackListPage page && page.ViewModel.PlaylistId == entry.Id) page.ViewModel.ApplyName(name);
    }

    private async void DeletePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (_menuEntry is not { } entry || Content?.XamlRoot is not { } root) return;
        if (!await PlaylistDialogs.DeleteAsync(root, entry.Id, entry.Title)) return;
        if (ContentFrame.Content is TrackListPage page && page.ViewModel.PlaylistId == entry.Id && Find(NavigationKind.Home, 0) is { } home)
        {
            NavList.SelectedItem = home;
        }
    }

    // MARK: Account

    private void AccountMenu_Opening(object sender, object e)
    {
        var loggedIn = App.Services.Account.IsLoggedIn;
        LoginItem.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
        LogoutItem.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Login_Click(object sender, RoutedEventArgs e) => await ShowLoginAsync();

    private async void Logout_Click(object sender, RoutedEventArgs e) => await App.Services.Account.LogoutAsync();

    /// <summary>Opens the QR sign-in dialog; the account service reloads itself once the phone confirms.</summary>
    public async Task ShowLoginAsync()
    {
        if (Content?.XamlRoot is not { } root) return;
        try
        {
            await new LoginDialog { XamlRoot = root }.ShowThemedAsync();
        }
        catch (Exception error)
        {
            App.Services.Log.Warn($"login dialog: {error.Message}");
        }
    }

    // MARK: Search

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _suggestTimer.Stop();
        _suggestCts?.Cancel();
        if (string.IsNullOrWhiteSpace(sender.Text))
        {
            sender.ItemsSource = null;
            return;
        }
        _suggestTimer.Start();
    }

    /// <summary>Runs a quarter second after the last keystroke; a stale reply is dropped.</summary>
    private async Task LoadSuggestionsAsync()
    {
        var text = SearchBox.Text;
        var cts = _suggestCts = new CancellationTokenSource();
        try
        {
            var suggestions = await App.Services.Api.GetSearchSuggestionsAsync(text, cts.Token);
            if (!cts.IsCancellationRequested && SearchBox.Text == text) SearchBox.ItemsSource = suggestions;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            App.Services.Log.Warn($"search suggest: {error.Message}");
        }
    }

    private void SearchBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string keyword) sender.Text = keyword;
    }

    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _suggestTimer.Stop();
        _suggestCts?.Cancel();
        var query = (args.ChosenSuggestion as string ?? args.QueryText)?.Trim();
        if (string.IsNullOrEmpty(query)) return;
        ViewModel.Player.ShowNowPlaying = false;
        ContentFrame.Navigate(typeof(SearchPage), query);
    }

    // MARK: Shortcuts

    private object? FocusedElement => Content is null ? null : FocusManager.GetFocusedElement(Content.XamlRoot);

    private bool IsTyping() => FocusedElement is TextBox or PasswordBox or RichEditBox;

    /// <summary>
    /// Space must keep typing in text boxes and activating whatever control has keyboard focus. A sidebar row is
    /// such a control (Space opens it); a song row is not, so Space still pauses after a click in a list.
    /// </summary>
    private bool SpaceBelongsToFocus() =>
        FocusedElement is TextBox or PasswordBox or RichEditBox or ButtonBase or Slider or ToggleSwitch or ComboBox or GridViewItem
        || FocusedElement is ListViewItem row && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(row), NavList);

    private void PlayPause_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (SpaceBelongsToFocus()) return;
        ViewModel.Player.TogglePlayPause();
        args.Handled = true;
    }

    /// <summary>
    /// True while the focus is in the window's own tree, where <see cref="Root_PreviewKeyDown"/> sees every key
    /// first. A flyout, a menu or a dialog is a tree of its own: keys pressed there never pass through Root.
    /// </summary>
    private bool FocusIsInContent()
    {
        for (var node = FocusedElement as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, Root)) return true;
        }
        return false;
    }

    // Ctrl+Right / Ctrl+Left as accelerators serve the focus that is outside the window's tree (the open queue):
    // inside it Root_PreviewKeyDown has dealt with the key, and the two must not both skip a song.

    private void Next_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsTyping() || FocusIsInContent()) return;
        SkipToNext();
        args.Handled = true;
    }

    private void Previous_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsTyping() || FocusIsInContent()) return;
        SkipToPrevious();
        args.Handled = true;
    }

    private void Lyrics_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!ViewModel.Player.HasCurrentTrack) return;
        ViewModel.Player.ShowNowPlaying = !ViewModel.Player.ShowNowPlaying;
        args.Handled = true;
    }

    private void Search_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (ViewModel.Player.ShowNowPlaying)
        {
            // The field is not there while the now-playing page covers the toolbar: bring it back first, focus it once it is laid out.
            ViewModel.Player.ShowNowPlaying = false;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => SearchBox.Focus(FocusState.Keyboard));
        }
        else
        {
            SearchBox.Focus(FocusState.Keyboard);
        }
        args.Handled = true;
    }

    private void Escape_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!ViewModel.Player.ShowNowPlaying) return;
        ViewModel.Player.ShowNowPlaying = false;
        args.Handled = true;
    }
}
