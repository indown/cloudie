using System.Diagnostics.CodeAnalysis;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace Cloudie.App.Controls;

/// <summary>
/// The scroll edge effect for a list with no flat colour behind it: one that scrolls inside a glass surface
/// (the sidebar, the queue), or over the cover on the now-playing page (the lyrics). A page dissolves into the
/// window colour where it passes under the toolbar; here there is no such colour to dissolve into, and WinUI
/// has no opacity mask, so the rows do it themselves: the more of a row lies beyond the top or bottom edge of
/// the list, the fainter it is drawn. A row that is cut in half is a ghost rather than half a line of text
/// against whatever sits above the list.
/// </summary>
internal sealed class ScrollEdgeFade
{
    private static readonly AccessibilitySettings Accessibility = new();

    private readonly ListViewBase _list;
    private readonly double _topInset;
    private ScrollViewer? _scroller;
    private bool _queued;

    private ScrollEdgeFade(ListViewBase list, double topInset)
    {
        _list = list;
        _topInset = topInset;
        // Loaded comes again every time a flyout that holds the list opens; the scroller stays the same one.
        list.Loaded += (_, _) => Queue();
        list.SizeChanged += (_, _) => Queue();
        // Rows are recycled: one that comes back for another item still has the opacity it left with.
        list.ContainerContentChanging += (_, _) => Queue();
        if (list.IsLoaded) Queue();
    }

    /// <param name="topInset">
    /// Moves the top edge down by this much: rows are gone before they reach what floats over the top of the
    /// list (the caption strip over the lyrics), not only where the list itself ends.
    /// </param>
    public static ScrollEdgeFade Attach(ListViewBase list, double topInset = 0) => new(list, topInset);

    /// <summary>The list's scroller exists once its template has been applied, which a collapsed list has not had yet.</summary>
    [MemberNotNullWhen(true, nameof(_scroller))]
    private bool Hooked()
    {
        if (_scroller is not null) return true;
        if (_list.FindDescendant<ScrollViewer>() is not { } scroller) return false;
        _scroller = scroller;
        scroller.ViewChanged += (_, _) => Apply();
        return true;
    }

    /// <summary>Once per burst of changes, and after the layout pass that goes with them.</summary>
    private void Queue()
    {
        if (_queued) return;
        _queued = true;
        _list.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _queued = false;
            Apply();
        });
    }

    private void Apply()
    {
        if (!Hooked() || _list.ItemsPanelRoot is not { } panel) return;
        var viewport = _scroller.ViewportHeight;
        // A contrast theme is chosen for legibility: nothing is thinned out there.
        var plain = viewport <= 0 || HighContrast;
        foreach (var child in panel.Children)
        {
            if (child is not SelectorItem row || row.ActualHeight <= 0) continue;
            var opacity = 1.0;
            if (!plain)
            {
                var top = row.TransformToVisual(_scroller).TransformPoint(new Point(0, 0)).Y;
                var beyond = Math.Max(_topInset - top, top + row.ActualHeight - viewport);
                if (beyond > 0) opacity = Ease(1 - Math.Min(1, beyond / row.ActualHeight));
            }
            if (row.Opacity != opacity) row.Opacity = opacity;
        }
    }

    /// <summary>
    /// Much steeper than the share of the row still in view: when the edge reaches a row's text (a little over a
    /// quarter of the row gone) the row is down to about a third, and with half of it gone to an eighth.
    /// </summary>
    private static double Ease(double shown) => shown * shown * shown;

    private static bool HighContrast
    {
        get
        {
            try { return Accessibility.HighContrast; }
            catch { return false; }
        }
    }
}
