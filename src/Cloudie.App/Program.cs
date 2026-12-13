using System.Runtime.InteropServices;
using Cloudie.App.Services;
using Cloudie.Core.Instancing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Cloudie.App;

/// <summary>
/// The entry point, written by hand (DISABLE_XAML_GENERATED_MAIN in the project file) so that a second launch is
/// settled before anything else happens: the Cloudie that is already running is asked to bring its window forward,
/// and this process leaves without having read or written a file in the data directory. WinUI apps start as many
/// times as they are launched unless they do this themselves. See <see cref="SingleInstance"/>.
/// </summary>
public static class Program
{
    /// <summary>How long a launch keeps asking a running Cloudie that is still starting up, or still on its way out.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private const uint ASFW_ANY = 0xFFFFFFFF;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);

    [STAThread]
    private static void Main()
    {
        using var instance = Settle(out var leave);
        if (leave) return;
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App(instance);
        });
    }

    /// <summary>
    /// Decides whether this process is the one that runs. Returns its hold on the data directory when it is;
    /// <paramref name="leave"/> is true when another Cloudie has it and this launch is over. Windows lets only the
    /// process the user has just started bring a window to the front, so that leave is passed on before asking.
    /// A guard that cannot be set up must not keep the app from starting: it runs unguarded (null, not leaving).
    /// </summary>
    private static SingleInstance? Settle(out bool leave)
    {
        leave = false;
        try
        {
            var instance = SingleInstance.AcquireOrHandOver(AppPaths.DataDirectory, Patience, out var handedOver,
                beforeAsking: static () => AllowSetForegroundWindow(ASFW_ANY));
            if (instance is not null) return instance;
            leave = true;
            if (!handedOver) EarlyLog().Warn("another Cloudie holds the data directory but did not answer; this launch gives up");
            return null;
        }
        catch (Exception error)
        {
            EarlyLog().Warn($"single instance: {error.Message}; running unguarded");
            return null;
        }
    }

    /// <summary>The log before the services exist; it appends to the same file.</summary>
    private static LogService EarlyLog()
    {
        AppPaths.Ensure();
        return new LogService(AppPaths.LogFile);
    }
}
