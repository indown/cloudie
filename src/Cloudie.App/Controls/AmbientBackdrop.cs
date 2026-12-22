using System.Numerics;
using Cloudie.App.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Cloudie.App.Controls;

/// <summary>
/// The bottom of the content layer: two soft glows in one colour (the cover of what is playing, or of the list
/// on screen) over the window colour. Glass shows what is behind it, and behind the sidebar there is mostly
/// nothing but background, so this is what the glass has to pick up; it is kept faint enough to read text on.
/// Drawn with composition gradient brushes, whose stops animate on the compositor when the colour changes.
/// </summary>
public sealed partial class AmbientBackdrop : Grid
{
    /// <summary>The gold of the icon, for when nothing is playing.</summary>
    public static readonly Color Resting = Color.FromArgb(255, 0xC9, 0x8A, 0x2B);

    private static readonly AccessibilitySettings Accessibility = new();

    private readonly Compositor _compositor;
    private readonly Glow _lead;
    private readonly Glow _trail;
    private Color _color = Resting;
    private bool _drawn;

    private sealed record Glow(CompositionColorGradientStop Core, CompositionColorGradientStop Middle, CompositionColorGradientStop Edge);

    public AmbientBackdrop()
    {
        IsHitTestVisible = false;
        _compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
        var root = _compositor.CreateContainerVisual();
        root.RelativeSizeAdjustment = Vector2.One;
        // One glow behind the top of the sidebar and the page header, a weaker one in the opposite corner.
        _lead = AddGlow(root, new Vector2(0.06f, -0.05f), new Vector2(0.68f, 0.9f));
        _trail = AddGlow(root, new Vector2(1.02f, 1.05f), new Vector2(0.6f, 0.75f));
        ElementCompositionPreview.SetElementChildVisual(this, root);
        Loaded += (_, _) => Apply(animate: false);
        ActualThemeChanged += (_, _) => Apply(animate: false);
    }

    /// <summary>Drifts to a new colour; null goes back to the resting gold.</summary>
    public void SetColor(Color? color)
    {
        var next = color ?? Resting;
        if (_drawn && next == _color) return;
        _color = next;
        Apply(animate: _drawn);
    }

    private Glow AddGlow(ContainerVisual root, Vector2 center, Vector2 radius)
    {
        var brush = _compositor.CreateRadialGradientBrush();
        brush.EllipseCenter = center;
        brush.EllipseRadius = radius;
        var clear = Color.FromArgb(0, _color.R, _color.G, _color.B);
        var glow = new Glow(_compositor.CreateColorGradientStop(0f, clear), _compositor.CreateColorGradientStop(0.5f, clear), _compositor.CreateColorGradientStop(1f, clear));
        brush.ColorStops.Add(glow.Core);
        brush.ColorStops.Add(glow.Middle);
        brush.ColorStops.Add(glow.Edge);
        var sprite = _compositor.CreateSpriteVisual();
        sprite.RelativeSizeAdjustment = Vector2.One;
        sprite.Brush = brush;
        root.Children.InsertAtTop(sprite);
        return glow;
    }

    private void Apply(bool animate)
    {
        _drawn = true;
        // On white the same colour reads stronger than on near-black; with a contrast theme there is no glow at all.
        var strength = HighContrast ? 0.0 : ActualTheme == ElementTheme.Light ? 0.18 : 0.36;
        Paint(_lead, strength, animate);
        Paint(_trail, strength * 0.55, animate);
    }

    private void Paint(Glow glow, double strength, bool animate)
    {
        Set(glow.Core, strength, animate);
        Set(glow.Middle, strength * 0.42, animate);
        Set(glow.Edge, 0, animate);
    }

    private void Set(CompositionColorGradientStop stop, double alpha, bool animate)
    {
        var target = Color.FromArgb((byte)Math.Round(255 * alpha), _color.R, _color.G, _color.B);
        if (!animate || !Motion.Enabled)
        {
            stop.StopAnimation("Color");
            stop.Color = target;
            return;
        }
        var drift = _compositor.CreateColorKeyFrameAnimation();
        drift.InsertKeyFrame(1f, target);
        drift.Duration = TimeSpan.FromMilliseconds(900);
        stop.StartAnimation("Color", drift);
    }

    private static bool HighContrast
    {
        get
        {
            try { return Accessibility.HighContrast; }
            catch { return false; }
        }
    }
}
