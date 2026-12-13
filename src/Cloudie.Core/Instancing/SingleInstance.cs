using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Cloudie.Core.Instancing;

/// <summary>
/// One running Cloudie per data directory. Two processes over the same folder each keep their own copy of the
/// settings, the cookies and the cache index and write whole files back, so the later writer undoes the other; a
/// second launch must not get that far. It finds the first through a named mutex (held by whoever has the
/// directory), asks it over a named pipe to bring its window forward, and leaves. The answer matters: an instance
/// that is still starting, or already closing, says no, and the launch asks again until the window does come
/// forward or the mutex is free and it can run itself (<see cref="AcquireOrHandOver"/>).
/// Both names derive from the data directory, so every copy of the program that would share the files is covered
/// (a debug build beside a release one), and two Windows users never meet in the machine-wide pipe namespace.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const byte Request = (byte)'?';
    private const byte Shown = (byte)'+';
    private const byte NotShown = (byte)'-';

    /// <summary>How long a launch waits for the pipe to be there; an instance on its way out has none, and the mutex is tried again instead.</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(250);
    /// <summary>How long question and answer may take once connected, on either side.</summary>
    private static readonly TimeSpan ExchangeTimeout = TimeSpan.FromSeconds(2);
    /// <summary>The pause between two attempts of a launch that got a no.</summary>
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(150);
    /// <summary>The pause after the pipe could not be opened for listening.</summary>
    private static readonly TimeSpan ListenRetryDelay = TimeSpan.FromSeconds(1);
    /// <summary>The pause after a caller vanished, so a stream of those cannot spin the listener.</summary>
    private static readonly TimeSpan CallerGoneDelay = TimeSpan.FromMilliseconds(20);

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _stop = new();
    private Task? _serving;
    private int _disposed;

    private SingleInstance(string name, Mutex mutex)
    {
        Name = name;
        _mutex = mutex;
    }

    /// <summary>What the mutex and the pipe are called: "Cloudie-" and a hash of the data directory.</summary>
    public string Name { get; }

    /// <summary>
    /// The pipe could not be opened for listening (said once, until it works again), or the window callback threw;
    /// raised on a pool thread.
    /// </summary>
    public event Action<Exception>? ListenFailed;

    /// <summary>Makes this process the instance for <paramref name="dataDirectory"/>; null when another process is.</summary>
    public static SingleInstance? TryAcquire(string dataDirectory)
    {
        var name = NameFor(dataDirectory);
        Mutex mutex;
        bool createdNew;
        try
        {
            // Never owned, only kept open: the name exists for as long as the process that made it, and goes with
            // it however it ends. It is this user's alone, in whichever session: so is the data directory.
            mutex = new Mutex(initiallyOwned: false, name, new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false }, out createdNew);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            // It is there, made by a process this one may not touch (run as administrator, say): taken all the same.
            return null;
        }
        if (createdNew) return new SingleInstance(name, mutex);
        mutex.Dispose();
        return null;
    }

    /// <summary>
    /// Starts answering later launches. <paramref name="comeForward"/> is called on a pool thread for each one and
    /// says whether the window was told to come forward; false (nothing to show yet, or not any more) sends the
    /// launch back to trying.
    /// </summary>
    public void Listen(Func<bool> comeForward)
    {
        ArgumentNullException.ThrowIfNull(comeForward);
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (_serving is not null) throw new InvalidOperationException("Already listening.");
        _serving = Task.Run(() => ServeAsync(comeForward, _stop.Token));
    }

    /// <summary>
    /// Asks the instance that holds <paramref name="dataDirectory"/> to bring its window forward. True only when it
    /// answered that it did; nobody listening, a no and a timeout all read false.
    /// </summary>
    public static async Task<bool> AskToComeForwardAsync(string dataDirectory, CancellationToken cancellationToken = default)
    {
        try
        {
            var pipe = new NamedPipeClientStream(".", NameFor(dataDirectory), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await using (pipe.ConfigureAwait(false))
            {
                await pipe.ConnectAsync((int)ConnectTimeout.TotalMilliseconds, cancellationToken).ConfigureAwait(false);
                using var hurry = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                hurry.CancelAfter(ExchangeTimeout);
                var message = new[] { Request };
                await pipe.WriteAsync(message, hurry.Token).ConfigureAwait(false);
                return await pipe.ReadAsync(message, hurry.Token).ConfigureAwait(false) == 1 && message[0] == Shown;
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested
                                      && error is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// What a launch does first: become the instance, or hand over to the one that is. Returns the instance when
    /// this process is it now. Returns null when the running one brought its window forward
    /// (<paramref name="handedOver"/> true) or held on without answering for all of <paramref name="patience"/>
    /// (false); either way this process has nothing left to do. <paramref name="beforeAsking"/> runs before each
    /// question, for what the running instance needs from the newcomer (on Windows, leave to take the foreground).
    /// </summary>
    public static SingleInstance? AcquireOrHandOver(string dataDirectory, TimeSpan patience, out bool handedOver, Action? beforeAsking = null)
    {
        handedOver = false;
        var waited = Stopwatch.StartNew();
        while (true)
        {
            if (TryAcquire(dataDirectory) is { } instance) return instance;
            beforeAsking?.Invoke();
            if (AskToComeForwardAsync(dataDirectory).GetAwaiter().GetResult())
            {
                handedOver = true;
                return null;
            }
            if (waited.Elapsed >= patience) return null;
            Thread.Sleep(RetryDelay);
        }
    }

    /// <summary>Stops answering, then gives the data directory up.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        // The pipe is gone before the mutex is: nobody is told "shown" by an instance that has let go.
        _serving?.Wait(ExchangeTimeout);
        _mutex.Dispose();
    }

    // MARK: Internals

    private static string NameFor(string dataDirectory)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory));
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        return "Cloudie-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)), 0, 8);
    }

    /// <summary>
    /// Answers one launch at a time on a pipe that stays open between them, so launches that arrive together queue
    /// up instead of finding nobody home. Never throws; ends when <paramref name="stop"/> is cancelled.
    /// </summary>
    private async Task ServeAsync(Func<bool> comeForward, CancellationToken stop)
    {
        var failing = false;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                failing = false;
                await using (pipe.ConfigureAwait(false))
                {
                    try
                    {
                        while (true)
                        {
                            await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                            await AnswerAsync(pipe, comeForward, stop).ConfigureAwait(false);
                            pipe.Disconnect();
                        }
                    }
                    catch (IOException)
                    {
                        // A caller that hung up before it was picked up leaves the pipe unable to wait again;
                        // nothing else is wrong, and a fresh pipe takes over.
                        await Task.Delay(CallerGoneDelay, stop).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                if (!failing) Report(error);
                failing = true;
                try
                {
                    await Task.Delay(ListenRetryDelay, stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private async Task AnswerAsync(NamedPipeServerStream pipe, Func<bool> comeForward, CancellationToken stop)
    {
        using var hurry = CancellationTokenSource.CreateLinkedTokenSource(stop);
        hurry.CancelAfter(ExchangeTimeout);
        try
        {
            var message = new byte[1];
            if (await pipe.ReadAsync(message, hurry.Token).ConfigureAwait(false) != 1 || message[0] != Request) return;
            message[0] = Ask(comeForward) ? Shown : NotShown;
            await pipe.WriteAsync(message, hurry.Token).ConfigureAwait(false);
            // Closing a pipe can drop what the other end has not read yet, so the launch hangs up first.
            await pipe.ReadAsync(message, hurry.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            // That launch went away mid-question, or never asked; the next one is served all the same.
        }
    }

    private bool Ask(Func<bool> comeForward)
    {
        try
        {
            return comeForward();
        }
        catch (Exception error)
        {
            Report(error);
            return false;
        }
    }

    private void Report(Exception error)
    {
        try
        {
            ListenFailed?.Invoke(error);
        }
        catch
        {
            // A subscriber that throws must not end the listening.
        }
    }
}
