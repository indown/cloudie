using Cloudie.App.Services;
using Cloudie.Core.Instancing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Cloudie.App;

public partial class App : Application
{
    /// <summary>The single service container; views and view-models resolve their dependencies here.</summary>
    public static AppServices Services { get; private set; } = null!;

    public static MainWindow? MainWindow { get; private set; }

    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    /// <summary>True from the moment the main window exists until it closes; read by <see cref="ComeForward"/> on a pool thread.</summary>
    private volatile bool _windowOpen;

    /// <param name="instance">This process's hold on the data directory (see <see cref="Program"/>); null when the guard could not be set up.</param>
    public App(SingleInstance? instance)
    {
        InitializeComponent();
        Services = AppServices.Create();
        UnhandledException += (_, e) =>
        {
            Services.Log.Error($"Unhandled: {e.Exception}");
            e.Handled = true;
        };
        if (instance is not null)
        {
            instance.ListenFailed += error => Services.Log.Warn($"single instance: {error.Message}");
            instance.Listen(ComeForward);
        }
    }

    /// <summary>
    /// Cloudie was launched again and that launch asks for the window. False while there is none to show, which is
    /// before <see cref="OnLaunched"/> has made it and after it closed: the launch then asks again, or runs itself
    /// once this process is gone.
    /// </summary>
    private bool ComeForward() =>
        _windowOpen && _ui.TryEnqueue(() =>
        {
            if (!_windowOpen || MainWindow is not { } window) return;
            Services.Log.Info("launched again: the window comes forward");
            window.BringToFront();
        });

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Services.Log.Info($"Cloudie {AppInfo.VersionText} starting");
        var theme = Services.Settings.Theme;
        Services.Player.RestoreQueue();
        // Started before the window so the home page can wait for it and load signed in the first time.
        _ = Services.Account.RestoreAsync();
        _ = RestoreSourceAccountAsync();
        MainWindow = new MainWindow();
        MainWindow.Closed += (_, _) => _windowOpen = false;
        _windowOpen = true;
        MainWindow.ApplyTheme(theme);
        MainWindow.Activate();
        if (Services.AudioCacheNotice is { } notice) Services.Status.Show(notice);
        if (Services.Settings.CheckUpdates) CheckForUpdatesLater(MainWindow);
    }

    /// <summary>音源账号 is restored alongside; nothing waits for it, since a stored cookie is usable right away.</summary>
    private static async Task RestoreSourceAccountAsync()
    {
        try
        {
            await Services.SourceAccount.RestoreAsync();
        }
        catch (Exception error)
        {
            Services.Log.Warn($"恢复音源账号失败: {error.Message}");
        }
    }

    /// <summary>A few seconds after launch, so the first screen is not competing with a network call.</summary>
    private static async void CheckForUpdatesLater(MainWindow window)
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        await window.ViewModel.CheckForUpdatesAsync();
    }
}
