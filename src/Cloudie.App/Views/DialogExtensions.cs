using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Cloudie.App.Views;

internal static class DialogExtensions
{
    /// <summary>
    /// Shows a dialog in the app's theme. A dialog is not a child of the window's content, where the theme
    /// chosen in settings is applied, so left to itself it follows Windows: a white dialog over the app set to
    /// 深色 on a light system. It takes the theme the content actually has.
    /// </summary>
    public static IAsyncOperation<ContentDialogResult> ShowThemedAsync(this ContentDialog dialog)
    {
        if (dialog.XamlRoot?.Content is FrameworkElement content) dialog.RequestedTheme = content.ActualTheme;
        return dialog.ShowAsync();
    }
}
