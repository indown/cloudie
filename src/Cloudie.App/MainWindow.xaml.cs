using System.Runtime.InteropServices;
using Cloudie.App.Controls;
using Cloudie.App.ViewModels;
using Cloudie.App.Views;
using Cloudie.Core.Settings;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.Graphics;
using Windows.UI;

namespace Cloudie.App;

public sealed partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; } = new();

    private const int MinWidth = 960;
    private const int MinHeight = 600;

    private readonly DispatcherQueueTimer _suggestTimer;
    private readonly DispatcherQueueTimer _placementTimer;
    private NavigationEntry? _selectedEntry;
    private bool _suppressNavigation;
    private CancellationTokenSource? _suggestCts;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        // Unpackaged, the taskbar and Alt+Tab would show the stock window icon without this.
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Cloudie.ico"));
        RestorePlacement();
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        // 跟随系统: when Windows switches theme the content follows, and so must the caption buttons.
        if (Content is FrameworkElement content) content.ActualThemeChanged += (sender, _) => PaintCaptionButtons(sender.ActualTheme);
        _suggestTimer = DispatcherQueue.CreateTimer();
        _suggestTimer.Interval = TimeSpan.FromMilliseconds(250);
        _suggestTimer.IsRepeating = false;
        _suggestTimer.Tick += (_, _) => _ = LoadSuggestionsAsync();
        _placementTimer = DispatcherQueue.CreateTimer();
        _placementTimer.Interval = TimeSpan.FromMilliseconds(500);
        _placementTimer.IsRepeating = false;
        _placementTimer.Tick += (_, _) => RememberPlacement();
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
        ViewModel.NavigateRequested += Navigate;
        ViewModel.MenuRebuilt += () =>
        {
            // Reloading the account replaces every row; keep the same destination highlighted.
            if (_selectedEntry is { } previous) Select(Find(previous.Kind, previous.Id));
        };
        ViewModel.Load();
        _selectedEntry = Find(NavigationKind.Home, 0);
        Select(_selectedEntry);
        ContentFrame.Navigate(typeof(HomePage));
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

    public void ApplyTheme(AppTheme theme)
    {
        if (Content is FrameworkElement root)
        {
            root.RequestedTheme = theme switch
            {
                AppTheme.Light => ElementTheme.Light,
                AppTheme.Dark => ElementTheme.Dark,
                _ => ElementTheme.Default
            };
            PaintCaptionButtons(root.ActualTheme);
        }
    }

    /// <summary>
    /// The minimise / maximise / close buttons are drawn by the shell in the Windows theme, not the app's: with
    /// 深色 chosen on a light system they came out dark on dark. Their colours follow the content's theme instead.
    /// </summary>
    private void PaintCaptionButtons(ElementTheme theme)
    {
        var bar = AppWindow.TitleBar;
        var dark = theme == ElementTheme.Dark;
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

    private void Navigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_suppressNavigation) return;
        if (args.IsSettingsSelected)
        {
            _selectedEntry = null;
            ViewModel.Player.ShowNowPlaying = false;
            ContentFrame.Navigate(typeof(SettingsPage));
            return;
        }
        if (args.SelectedItem is not NavigationEntry entry || entry.Kind is NavigationKind.Header or NavigationKind.Separator) return;
        if (entry.Kind == NavigationKind.NewPlaylist)
        {
            _ = CreatePlaylistAsync();
            return;
        }
        _selectedEntry = entry;
        Navigate(entry);
    }

    private void Navigation_BackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args)
    {
        if (ViewModel.Player.ShowNowPlaying)
        {
            ViewModel.Player.ShowNowPlaying = false;
            return;
        }
        if (ContentFrame.CanGoBack) ContentFrame.GoBack();
    }

    /// <summary>Keeps the sidebar highlight in step with the page, including after Back.</summary>
    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        Navigation.IsBackEnabled = ContentFrame.CanGoBack;
        object? target = e.Content switch
        {
            SettingsPage => Navigation.SettingsItem,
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
        // Search, album and artist pages have no row: nothing stays highlighted.
        if (target is NavigationEntry entry) _selectedEntry = entry;
        else if (target is null) _selectedEntry = null;
        Select(target);
    }

    private NavigationEntry? Find(NavigationKind kind, long id) =>
        ViewModel.MenuItems.FirstOrDefault(m => m.Kind == kind && m.Id == id);

    /// <summary>Changes the highlighted row without navigating.</summary>
    private void Select(object? item)
    {
        if (ReferenceEquals(Navigation.SelectedItem, item)) return;
        _suppressNavigation = true;
        try
        {
            Navigation.SelectedItem = item;
        }
        finally
        {
            _suppressNavigation = false;
        }
    }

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
        if (Find(NavigationKind.Playlist, created.Id) is { } entry) Navigation.SelectedItem = entry;
        else Navigate(new NavigationEntry { Kind = NavigationKind.Playlist, Title = created.Name, Id = created.Id });
    }

    private async void RenamePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not NavigationEntry entry || Content?.XamlRoot is not { } root) return;
        var name = await PlaylistDialogs.RenameAsync(root, entry.Id, entry.Title);
        if (name is not null && ContentFrame.Content is TrackListPage page && page.ViewModel.PlaylistId == entry.Id) page.ViewModel.ApplyName(name);
    }

    private async void DeletePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not NavigationEntry entry || Content?.XamlRoot is not { } root) return;
        if (!await PlaylistDialogs.DeleteAsync(root, entry.Id, entry.Title)) return;
        if (ContentFrame.Content is TrackListPage page && page.ViewModel.PlaylistId == entry.Id && Find(NavigationKind.Home, 0) is { } home)
        {
            Navigation.SelectedItem = home;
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
            await new LoginDialog { XamlRoot = root }.ShowAsync();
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

    /// <summary>Space must keep typing in text boxes and activating whatever control has keyboard focus.</summary>
    private bool SpaceBelongsToFocus() =>
        FocusedElement is TextBox or PasswordBox or RichEditBox or ButtonBase or Slider or ToggleSwitch or ComboBox
            or GridViewItem or NavigationViewItemBase;

    private void PlayPause_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (SpaceBelongsToFocus()) return;
        ViewModel.Player.TogglePlayPause();
        args.Handled = true;
    }

    private void Next_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsTyping()) return;
        _ = ViewModel.Player.NextAsync();
        args.Handled = true;
    }

    private void Previous_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsTyping()) return;
        _ = ViewModel.Player.PreviousAsync();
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
        SearchBox.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    private void Escape_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!ViewModel.Player.ShowNowPlaying) return;
        ViewModel.Player.ShowNowPlaying = false;
        args.Handled = true;
    }
}
