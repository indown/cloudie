using System.ComponentModel;
using Cloudie.App.Controls;
using Cloudie.App.Services;
using Cloudie.App.ViewModels;
using Cloudie.Core.Netease.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Windows.UI;

namespace Cloudie.App.Views;

/// <summary>Playlist, album, artist and daily-recommendation pages share this layout.</summary>
public sealed partial class TrackListPage : Page
{
    public TrackListViewModel ViewModel { get; } = new();

    private bool _compactShown;
    /// <summary>Set when the page is left: a late scroll event must not put its title back into the window's toolbar.</summary>
    private bool _left;
    private ScrollViewer? _stripScroller;
    private double? _stripTarget;
    private CancellationTokenSource? _heroCts;
    private Color? _heroColor;
    /// <summary>What Shift+wheel moves the album strip per notch: one card (CoverCard Size 120 plus its 8 px host margin).</summary>
    private const double AlbumCardWidth = 128;
    /// <summary>The toolbar strip at the top of the window, which the header scrolls under.</summary>
    private const double ToolbarHeight = 48;

    public TrackListPage()
    {
        InitializeComponent();
        List.PlayRequested += row => ViewModel.PlayRowCommand.Execute(row);
        List.PlayNextRequested += row => ViewModel.PlayNextCommand.Execute(row);
        List.LikeRequested += row => ViewModel.ToggleLikeCommand.Execute(row);
        List.RemoveRequested += row => ViewModel.RemoveRowCommand.Execute(row);
        List.HeartModeRequested += row => ViewModel.StartHeartModeFromCommand.Execute(row);
        List.NavigateRequested += request => Frame.Navigate(typeof(TrackListPage), request);
        // handledEventsToo: the strip's own ScrollViewer has already marked the wheel handled by the time it gets here.
        Albums.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(Albums_PointerWheelChanged), handledEventsToo: true);
        // The title counts as gone when the block it sits in has passed under the toolbar.
        List.Scrolled += offset => ShowCompactTitle(offset > List.Padding.Top + TitleBlock.ActualHeight - ToolbarHeight - 12);
        ViewModel.PropertyChanged += OnViewModelChanged;
        ActualThemeChanged += (_, _) => PaintHero(animate: false);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TrackListViewModel.CoverUrl):
                _ = ColourFromCoverAsync();
                break;
            case nameof(TrackListViewModel.Title) when _compactShown && !_left:
                App.MainWindow?.SetInlineTitle(ViewModel.Title, ViewModel.PlayAllCommand);
                break;
        }
    }

    /// <summary>
    /// 紧凑标题: once the title block has scrolled out of view, the window's toolbar shows the list's name with a
    /// play button beside the back button, so a long list keeps both; back at the top it goes away again.
    /// </summary>
    private void ShowCompactTitle(bool show)
    {
        if (_left || show == _compactShown) return;
        _compactShown = show;
        App.MainWindow?.SetInlineTitle(show ? ViewModel.Title : null, ViewModel.PlayAllCommand);
    }

    // MARK: Colour

    /// <summary>
    /// The list's cover gives the page its colour: a wash behind the header that scrolls away with it (PaintHero),
    /// and the window's backdrop for as long as the page is on screen.
    /// </summary>
    private async Task ColourFromCoverAsync()
    {
        _heroCts?.Cancel();
        var cts = _heroCts = new CancellationTokenSource();
        var url = ViewModel.CoverUrl;
        if (!_left) App.MainWindow?.SetPageArtwork(url);
        if (string.IsNullOrEmpty(url))
        {
            _heroColor = null;
            PaintHero(animate: true);
            return;
        }
        var colors = await ArtworkPalette.ExtractAsync(url, cts.Token);
        if (cts.IsCancellationRequested) return;
        _heroColor = colors.Primary;
        PaintHero(animate: true);
    }

    /// <summary>Strongest at the top of the window, gone a little below the header; lighter on a light theme, where colour carries further.</summary>
    private void PaintHero(bool animate)
    {
        var color = _heroColor ?? Color.FromArgb(255, 128, 128, 128);
        var strength = _heroColor is null ? 0.0 : ActualTheme == ElementTheme.Light ? 0.3 : 0.55;
        Paint(HeroTop, color, strength, animate);
        Paint(HeroMiddle, color, strength * 0.45, animate);
        Paint(HeroBottom, color, 0, animate);
    }

    private static void Paint(GradientStop stop, Color color, double alpha, bool animate)
    {
        var target = Color.FromArgb((byte)Math.Round(255 * alpha), color.R, color.G, color.B);
        if (!animate || !Motion.Enabled)
        {
            stop.Color = target;
            return;
        }
        var animation = new ColorAnimation { To = target, Duration = new Duration(TimeSpan.FromMilliseconds(500)), EnableDependentAnimation = true };
        Storyboard.SetTarget(animation, stop);
        Storyboard.SetTargetProperty(animation, "Color");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    // MARK: Album strip

    /// <summary>
    /// The album strip swallows the mouse wheel (a nested ScrollViewer does not chain it to the page, and the
    /// classic ScrollViewer knows no Shift+wheel), so the page deals with it: a plain wheel scrolls the song
    /// list, Shift+wheel scrolls the strip sideways. A sideways (tilt) wheel is left to the strip.
    /// </summary>
    private void Albums_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsHorizontalMouseWheel) return;
        if (e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift)) ScrollStripByWheel(properties.MouseWheelDelta);
        else List.ScrollByWheel(properties.MouseWheelDelta);
    }

    /// <summary>One card per notch; wheel up goes left, as Shift+wheel does elsewhere in Windows. Quick notches add up.</summary>
    private void ScrollStripByWheel(int delta)
    {
        if (_stripScroller is null)
        {
            _stripScroller = Albums.FindDescendant<ScrollViewer>();
            if (_stripScroller is null) return;
            _stripScroller.ViewChanged += (_, e) =>
            {
                if (!e.IsIntermediate) _stripTarget = null;
            };
        }
        var from = _stripTarget ?? _stripScroller.HorizontalOffset;
        var target = Math.Clamp(from - delta / 120.0 * AlbumCardWidth, 0, _stripScroller.ScrollableWidth);
        _stripTarget = target;
        _stripScroller.ChangeView(target, null, null, disableAnimation: false);
    }

    // MARK: Navigation

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is TrackListRequest request) await ViewModel.LoadAsync(request);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _left = true;
        _heroCts?.Cancel();
        ViewModel.Detach();
    }

    private void Album_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AlbumSummary album) Frame.Navigate(typeof(TrackListPage), TrackListRequest.Album(album.Id, album.Name));
    }

    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        var name = await PlaylistDialogs.RenameAsync(XamlRoot, ViewModel.PlaylistId, ViewModel.Title);
        if (name is not null) ViewModel.ApplyName(name);
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (!await PlaylistDialogs.DeleteAsync(XamlRoot, ViewModel.PlaylistId, ViewModel.Title)) return;
        if (Frame.CanGoBack) Frame.GoBack();
        else Frame.Navigate(typeof(HomePage));
    }
}
