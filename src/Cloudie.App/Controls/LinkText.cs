using Cloudie.App.ViewModels;
using Cloudie.Core.Netease.Models;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;

namespace Cloudie.App.Controls;

/// <summary>A name that may lead somewhere: an artist or an album and the page it opens, or plain text when NetEase gave no id.</summary>
public sealed record TextLink(string Text, TrackListRequest? Target)
{
    public static IReadOnlyList<TextLink> ForArtists(Track? track) => track is null ? [] : ForCredits(track.Artists);

    /// <summary>The artists a song or an album is credited to. Its own name, not an overload: markup calls it too, and x:Bind tells functions apart by name.</summary>
    public static IReadOnlyList<TextLink> ForCredits(IEnumerable<ArtistRef>? artists) =>
        [.. (artists ?? []).Where(static a => a.Name.Length > 0)
            .Select(static a => new TextLink(a.Name, a.Id > 0 ? TrackListRequest.Artist(a.Id, a.Name) : null))];

    public static IReadOnlyList<TextLink> ForAlbum(Track? track) =>
        track?.Album is { Name.Length: > 0 } album ? [new TextLink(album.Name, TrackListRequest.ForAlbumOf(track))] : [];
}

/// <summary>
/// One line of names, each of which opens its page: the artists of a song ("A / B"), its album. It is laid out
/// as one line of text (<see cref="LinePanel"/>: the first name that does not fit is trimmed with an ellipsis),
/// but every name is its own target: under the pointer it is underlined and the pointer becomes a hand, and a
/// click goes to <see cref="MainWindow.Open"/>. A name that would lead to the page already showing stays plain.
///
/// The parts are TextBlocks, not buttons: a row of a long list carries two of these lines, and text is all a
/// row can afford. They take no keyboard focus; 查看歌手 and 查看专辑 in a row's menu serve the keyboard.
/// </summary>
public sealed partial class LinkText : LinePanel
{
    public static readonly DependencyProperty LinksProperty = DependencyProperty.Register(
        nameof(Links), typeof(IReadOnlyList<TextLink>), typeof(LinkText), new PropertyMetadata(null, (d, _) => ((LinkText)d).Rebuild()));

    /// <summary>The look of every part, e.g. SecondaryTextStyle.</summary>
    public static readonly DependencyProperty TextStyleProperty = DependencyProperty.Register(
        nameof(TextStyle), typeof(Style), typeof(LinkText), new PropertyMetadata(null, (d, _) => ((LinkText)d).ApplyLook()));

    public static readonly DependencyProperty FontSizeProperty = DependencyProperty.Register(
        nameof(FontSize), typeof(double), typeof(LinkText), new PropertyMetadata(double.NaN, (d, _) => ((LinkText)d).ApplyLook()));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(LinkText), new PropertyMetadata(null, (d, _) => ((LinkText)d).ApplyLook()));

    /// <summary>
    /// The slash alone; the air around it is a margin (<see cref="SeparatorGap"/>). A text block does not count a
    /// trailing space towards its width, not even a no-break one: " / " between two names came out as "A /B".
    /// </summary>
    private const string Separator = "/";
    /// <summary>A space's width in the UI font, as a share of the font size.</summary>
    private const double SeparatorGap = 0.28;
    private static readonly InputCursor Hand = InputSystemCursor.Create(InputSystemCursorShape.Hand);

    public IReadOnlyList<TextLink>? Links { get => (IReadOnlyList<TextLink>?)GetValue(LinksProperty); set => SetValue(LinksProperty, value); }
    public Style? TextStyle { get => (Style?)GetValue(TextStyleProperty); set => SetValue(TextStyleProperty, value); }
    /// <summary>Overrides the style's size; NaN leaves it alone.</summary>
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    /// <summary>Overrides the style's colour; null leaves it alone.</summary>
    public Brush? Foreground { get => (Brush?)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    /// <summary>
    /// Names sit at even places with separators between them. Rows are recycled all the time, so the parts are
    /// kept and given the new names rather than made afresh.
    /// </summary>
    private void Rebuild()
    {
        var links = Links ?? [];
        var wanted = links.Count == 0 ? 0 : links.Count * 2 - 1;
        while (Children.Count > wanted) Children.RemoveAt(Children.Count - 1);
        var grown = Children.Count < wanted;
        while (Children.Count < wanted) Children.Add(Children.Count % 2 == 0 ? NewName() : NewSeparator());
        for (var i = 0; i < links.Count; i++)
        {
            var name = (TextBlock)Children[i * 2];
            name.Text = links[i].Text;
            name.Tag = links[i].Target;
            name.IsHitTestVisible = links[i].Target is not null;
            name.TextDecorations = TextDecorations.None;
        }
        ProtectedCursor = null;
        if (grown) ApplyLook();
        InvalidateMeasure();
    }

    private TextBlock NewName()
    {
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        name.PointerEntered += Name_PointerEntered;
        name.PointerExited += Name_PointerLeft;
        name.PointerCanceled += Name_PointerLeft;
        name.PointerCaptureLost += Name_PointerLeft;
        name.PointerPressed += Name_PointerPressed;
        name.Tapped += Name_Tapped;
        return name;
    }

    private static TextBlock NewSeparator() => new() { Text = Separator, IsHitTestVisible = false };

    private void ApplyLook()
    {
        for (var i = 0; i < Children.Count; i++)
        {
            if (Children[i] is not TextBlock part) continue;
            part.Style = TextStyle;
            if (double.IsNaN(FontSize)) part.ClearValue(TextBlock.FontSizeProperty); else part.FontSize = FontSize;
            if (Foreground is null) part.ClearValue(TextBlock.ForegroundProperty); else part.Foreground = Foreground;
            // Separators sit at the odd places; the size is read back, wherever it came from.
            if (i % 2 == 1) part.Margin = new Thickness(part.FontSize * SeparatorGap, 0, part.FontSize * SeparatorGap, 0);
        }
        InvalidateMeasure();
    }

    // MARK: Pointer

    private void Name_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not TextBlock { Tag: TrackListRequest target } name) return;
        // On the artist's own page the artist's name leads nowhere: it stays text.
        if (App.MainWindow?.IsShowing(target) == true) return;
        name.TextDecorations = TextDecorations.Underline;
        ProtectedCursor = Hand;
    }

    private void Name_PointerLeft(object sender, PointerRoutedEventArgs e)
    {
        if (sender is TextBlock name) name.TextDecorations = TextDecorations.None;
        ProtectedCursor = null;
    }

    /// <summary>
    /// The press is taken here, so that what lies around the name does not answer it as well: the row would show
    /// itself pressed, and the player's song button would open the now-playing page on top of the navigation.
    /// </summary>
    private void Name_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is TextBlock { Tag: TrackListRequest } && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) e.Handled = true;
    }

    private void Name_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not TextBlock { Tag: TrackListRequest target } name) return;
        e.Handled = true;
        name.TextDecorations = TextDecorations.None;
        ProtectedCursor = null;
        App.MainWindow?.Open(target);
    }
}
