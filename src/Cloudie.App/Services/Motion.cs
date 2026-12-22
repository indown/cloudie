using Windows.UI.ViewManagement;

namespace Cloudie.App.Services;

/// <summary>
/// Windows' "animation effects" switch (Settings → Accessibility → Visual effects). The stock control animations
/// follow it by themselves; the app's own (the now-playing page sliding up, the player moving over, colours
/// drifting with the cover) ask here and jump to the end state when it is off.
/// </summary>
public static class Motion
{
    private static readonly UISettings Settings = new();

    public static bool Enabled
    {
        get
        {
            try { return Settings.AnimationsEnabled; }
            catch { return true; }
        }
    }

    /// <summary><paramref name="milliseconds"/> when animations are on, otherwise (almost) nothing.</summary>
    public static TimeSpan Duration(double milliseconds) => TimeSpan.FromMilliseconds(Enabled ? milliseconds : 1);
}
