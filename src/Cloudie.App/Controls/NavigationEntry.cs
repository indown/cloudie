using Cloudie.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Cloudie.App.Controls;

public enum NavigationKind { Header, Separator, Home, DailySongs, Fm, Playlist, NewPlaylist, Search, Settings }

/// <summary>One row of the sidebar: a fixed destination, a header, or one of the account's playlists.</summary>
public sealed class NavigationEntry
{
    public required NavigationKind Kind { get; init; }
    public required string Title { get; init; }
    public string Glyph { get; init; } = "\uE8FD";
    /// <summary>A playlist's cover, shown in place of the glyph; rows without one keep their icon.</summary>
    public string? CoverUrl { get; init; }
    public long Id { get; init; }
    /// <summary>One of the account's own playlists other than "我喜欢的音乐": it can be renamed or deleted.</summary>
    public bool CanEdit { get; init; }

    public bool HasCover => CoverUrl is { Length: > 0 };

    /// <summary>The cover as the sidebar draws it (24 px), asked for at twice that so it stays sharp at 150 % and 200 %.</summary>
    public ImageSource? Cover => CoverCache.Get(CoverUrl, 48);

    /// <summary>A section header or a separator: shown in the list, but neither selectable nor focusable.</summary>
    public bool IsPassive => Kind is NavigationKind.Header or NavigationKind.Separator;

    public static NavigationEntry Header(string title) => new() { Kind = NavigationKind.Header, Title = title };
    public static NavigationEntry Separator() => new() { Kind = NavigationKind.Separator, Title = string.Empty };

    /// <summary>What UI Automation reads for the row when nothing else names it.</summary>
    public override string ToString() => Title;
}

public sealed partial class NavigationItemTemplateSelector : DataTemplateSelector
{
    public DataTemplate? ItemTemplate { get; set; }
    /// <summary>A row that leads with a cover instead of a glyph.</summary>
    public DataTemplate? CoverTemplate { get; set; }
    public DataTemplate? HeaderTemplate { get; set; }
    public DataTemplate? SeparatorTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item is NavigationEntry entry
        ? entry.Kind switch
        {
            NavigationKind.Header => HeaderTemplate,
            NavigationKind.Separator => SeparatorTemplate,
            _ => entry.HasCover ? CoverTemplate ?? ItemTemplate : ItemTemplate
        }
        : ItemTemplate;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
