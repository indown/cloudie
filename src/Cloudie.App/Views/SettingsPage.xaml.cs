using Cloudie.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Cloudie.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; } = new();

    public SettingsPage()
    {
        InitializeComponent();
        Unloaded += (_, _) => ViewModel.Detach();
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new LoginDialog { XamlRoot = XamlRoot };
        await dialog.ShowThemedAsync();
        ViewModel.Refresh();
    }

    private async void AddServer_Click(object sender, RoutedEventArgs e)
    {
        if (await SubsonicServerDialog.PromptAsync(XamlRoot) is { } added) ViewModel.SaveServer(added);
    }

    /// <summary>
    /// 更多 on a server row: 编辑, 上移 and 删除 as a menu under the button. The row rides in the button's Tag: the
    /// expander's ItemsRepeater does not set DataContext on an x:Bind template, so the data context is empty here.
    /// </summary>
    private void ServerMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SubsonicServerViewModel row } button) return;
        var edit = new MenuFlyoutItem { Text = "编辑", Icon = new FontIcon { Glyph = "\uE70F" } };
        edit.Click += async (_, _) =>
        {
            if (await SubsonicServerDialog.PromptAsync(XamlRoot, row.Server) is { } edited) ViewModel.SaveServer(edited);
        };
        // Click rather than Command: a command would switch the item back on, and the first server cannot move up.
        var moveUp = new MenuFlyoutItem { Text = "上移", Icon = new FontIcon { Glyph = "\uE74A" }, IsEnabled = row.CanMoveUp };
        moveUp.Click += (_, _) => row.MoveUpCommand.Execute(null);
        var remove = new MenuFlyoutItem { Text = "删除", Icon = new FontIcon { Glyph = "\uE74D" } };
        remove.Click += (_, _) => row.RemoveCommand.Execute(null);
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(edit);
        menu.Items.Add(moveUp);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(remove);
        menu.ShowAt(button);
    }

    private async void SourceLogin_Click(object sender, RoutedEventArgs e)
    {
        var dialog = LoginDialog.ForSourceAccount();
        dialog.XamlRoot = XamlRoot;
        await dialog.ShowThemedAsync();
        ViewModel.RefreshSourceAccount();
    }
}
