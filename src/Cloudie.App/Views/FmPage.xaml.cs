using System.ComponentModel;
using Cloudie.App.Controls;
using Cloudie.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cloudie.App.Views;

/// <summary>私人 FM: one song at a time with "不喜欢", like, play/pause and next.</summary>
public sealed partial class FmPage : Page, INotifyPropertyChanged
{
    public PlayerService Player { get; } = App.Services.Player;
    private readonly AccountService _account = App.Services.Account;

    public event PropertyChangedEventHandler? PropertyChanged;

    public FmPage()
    {
        InitializeComponent();
        // Subscribed while on screen only: the page is built anew for every visit, the services live as long as the
        // app and would keep every one of those pages.
        Loaded += (_, _) =>
        {
            Player.PropertyChanged += OnPlayerChanged;
            _account.LikedSongsChanged += OnLikedSongsChanged;
            foreach (var name in new[] { nameof(IsActive), nameof(IsIdle), nameof(LikeGlyph), nameof(PlayGlyph), nameof(ArtistLinks), nameof(AlbumLinks) }) Raise(name);
        };
        Unloaded += (_, _) =>
        {
            Player.PropertyChanged -= OnPlayerChanged;
            _account.LikedSongsChanged -= OnLikedSongsChanged;
        };
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerService.IsFm):
            case nameof(PlayerService.CurrentTrack):
                // 开始收听 is gone the moment FM starts, and the focus it had would fall to the next control in line,
                // which is 不喜欢: one more Enter or Space, meant for nothing in particular, would have told NetEase
                // so. The focus goes to play / pause instead, once the buttons have been laid out.
                var startFocus = StartButton.FocusState;
                Raise(nameof(IsActive));
                Raise(nameof(IsIdle));
                Raise(nameof(LikeGlyph));
                Raise(nameof(ArtistLinks));
                Raise(nameof(AlbumLinks));
                if (startFocus != FocusState.Unfocused && IsActive)
                {
                    DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => PlayPauseButton.Focus(startFocus));
                }
                break;
            case nameof(PlayerService.IsPlaying):
                Raise(nameof(PlayGlyph));
                break;
        }
    }

    private void OnLikedSongsChanged(object? sender, EventArgs e) => Raise(nameof(LikeGlyph));

    public bool IsActive => Player.IsFm && Player.HasCurrentTrack;
    public bool IsIdle => !IsActive;
    public IReadOnlyList<TextLink> ArtistLinks => TextLink.ForArtists(Player.CurrentTrack);
    public IReadOnlyList<TextLink> AlbumLinks => TextLink.ForAlbum(Player.CurrentTrack);
    public string PlayGlyph => Player.IsPlaying ? "" : "";
    public string LikeGlyph => Player.CurrentTrack is { } track && _account.IsLiked(track.Id) ? "" : "";

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void Start_Click(object sender, RoutedEventArgs e) => _ = Player.StartFmAsync();
    private void Trash_Click(object sender, RoutedEventArgs e) => _ = Player.TrashFmAsync();
    private void PlayPause_Click(object sender, RoutedEventArgs e) => Player.TogglePlayPause();
    private void Next_Click(object sender, RoutedEventArgs e) => _ = Player.NextAsync();

    private async void Like_Click(object sender, RoutedEventArgs e)
    {
        if (Player.CurrentTrack is not { } track || !_account.IsLoggedIn) return;
        try
        {
            await _account.ToggleLikeAsync(track);
        }
        catch (Exception error)
        {
            App.Services.Status.Show("操作失败：" + error.Message);
        }
    }
}
