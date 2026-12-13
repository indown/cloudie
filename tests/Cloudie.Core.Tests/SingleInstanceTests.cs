using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using Cloudie.Core.Instancing;

namespace Cloudie.Core.Tests;

/// <summary>Two <see cref="SingleInstance"/> users in one process stand in for two launches of the app.</summary>
public sealed class SingleInstanceTests
{
    /// <summary>Only the path matters; nothing is ever created there.</summary>
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cloudie-instance-tests", Guid.NewGuid().ToString("N"));

    /// <summary>Far more than anything here should take: a test that would hang fails instead.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    /// <summary>
    /// A launch waits on its own thread, as the real one waits on its process's main thread. On pool threads a
    /// few launches at once would hold every worker of a small machine and starve the very pipe work they wait for.
    /// </summary>
    private static Task<(SingleInstance? Instance, bool HandedOver)> Launch(string directory, TimeSpan patience, Action? beforeAsking = null) =>
        Task.Factory.StartNew(() =>
        {
            var instance = SingleInstance.AcquireOrHandOver(directory, patience, out var handedOver, beforeAsking);
            return (instance, handedOver);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).WaitAsync(Limit);

    /// <summary>
    /// Asks until one question has got through, and returns the answer to that one; <paramref name="heard"/> is how
    /// many the listener has had so far. A single try can come back as a no without having reached anybody: the
    /// listener opens its pipe, and returns to it after each caller, on pool threads, and the wait for it is short
    /// by design (a real launch looks at the mutex and tries again).
    /// </summary>
    private async Task<bool> Ask(Func<int> heard)
    {
        var before = heard();
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var answer = await SingleInstance.AskToComeForwardAsync(_dir).WaitAsync(Limit);
            if (heard() > before) return answer;
            Assert.True(waited.Elapsed < Limit, "the question never reached the instance");
            await Task.Delay(10);
        }
    }

    [Fact]
    public void The_first_launch_takes_the_data_directory_and_a_second_is_turned_away()
    {
        using var first = SingleInstance.TryAcquire(_dir);

        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryAcquire(_dir));
        Assert.Null(SingleInstance.TryAcquire(_dir));
    }

    [Fact]
    public void The_directory_is_free_again_once_the_first_has_gone()
    {
        SingleInstance.TryAcquire(_dir)!.Dispose();

        using var next = SingleInstance.TryAcquire(_dir);

        Assert.NotNull(next);
    }

    [Fact]
    public void Another_data_directory_is_another_instance()
    {
        using var first = SingleInstance.TryAcquire(_dir);
        using var other = SingleInstance.TryAcquire(_dir + "-other");

        Assert.NotNull(first);
        Assert.NotNull(other);
        Assert.NotEqual(first.Name, other.Name);
    }

    [Fact]
    public void The_same_directory_written_another_way_is_the_same_instance()
    {
        using var first = SingleInstance.TryAcquire(_dir);

        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryAcquire(_dir + Path.DirectorySeparatorChar));
        Assert.Null(SingleInstance.TryAcquire(Path.Combine(_dir, "cache", "..")));
        // Windows paths do not tell upper from lower case; elsewhere they are different folders.
        using var shouting = SingleInstance.TryAcquire(_dir.ToUpperInvariant());
        Assert.Equal(OperatingSystem.IsWindows(), shouting is null);
    }

    [Fact]
    public async Task A_second_launch_asks_the_first_to_come_forward_and_hears_that_it_did()
    {
        using var first = SingleInstance.TryAcquire(_dir)!;
        var asked = 0;
        first.Listen(() => Interlocked.Increment(ref asked) > 0);

        Assert.True(await Ask(() => asked));
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task An_instance_with_no_window_to_show_says_so()
    {
        using var first = SingleInstance.TryAcquire(_dir)!;
        var asked = 0;
        first.Listen(() => Interlocked.Increment(ref asked) < 0);

        Assert.False(await Ask(() => asked));
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task Asking_when_nobody_listens_is_a_no_rather_than_an_error()
    {
        // Nobody holds the directory at all.
        Assert.False(await SingleInstance.AskToComeForwardAsync(_dir).WaitAsync(Limit));

        // Somebody holds it but does not answer launches (yet).
        using var first = SingleInstance.TryAcquire(_dir)!;
        Assert.False(await SingleInstance.AskToComeForwardAsync(_dir).WaitAsync(Limit));
    }

    [Fact]
    public async Task Every_launch_is_answered_not_only_the_first()
    {
        using var first = SingleInstance.TryAcquire(_dir)!;
        var asked = 0;
        first.Listen(() => Interlocked.Increment(ref asked) > 0);

        for (var i = 0; i < 5; i++) Assert.True(await Ask(() => asked));
        Assert.Equal(5, asked);
    }

    [Fact]
    public async Task Launches_that_ask_at_the_same_moment_are_all_answered()
    {
        using var first = SingleInstance.TryAcquire(_dir)!;
        var asked = 0;
        first.Listen(() => Interlocked.Increment(ref asked) > 0);

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Launch(_dir, Limit))).WaitAsync(Limit);

        Assert.All(answers, answer => Assert.True(answer is { Instance: null, HandedOver: true }));
        Assert.Equal(4, asked);
    }

    [Fact]
    public async Task A_caller_that_hangs_up_without_asking_does_not_cost_the_next_launch_its_answer()
    {
        using var first = SingleInstance.TryAcquire(_dir)!;
        var asked = 0;
        first.Listen(() => Interlocked.Increment(ref asked) > 0);

        await Stranger(first.Name, says: null);
        await Stranger(first.Name, says: "not the question"u8.ToArray());

        Assert.True(await Launch(_dir, Limit) is { Instance: null, HandedOver: true });
        Assert.Equal(1, asked);
    }

    /// <summary>Connects to the pipe as something that is not a launch, says its piece (or nothing) and hangs up.</summary>
    private static async Task Stranger(string pipeName, byte[]? says)
    {
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var limit = new CancellationTokenSource(Limit);
        await pipe.ConnectAsync(limit.Token);
        if (says is null) return;
        try
        {
            await pipe.WriteAsync(says, limit.Token);
        }
        catch (IOException)
        {
            // The listener hangs up at the first wrong byte; on Windows the rest of the write then fails.
        }
    }

    [Fact]
    public async Task A_window_callback_that_throws_reads_as_no_and_is_reported()
    {
        using var first = SingleInstance.TryAcquire(_dir)!;
        var reported = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        first.ListenFailed += error => reported.TrySetResult(error);
        var asked = 0;
        first.Listen(() => Interlocked.Increment(ref asked) == 1 ? throw new InvalidOperationException("no window") : true);

        Assert.False(await Ask(() => asked));
        Assert.Equal("no window", (await reported.Task.WaitAsync(Limit)).Message);

        Assert.True(await Ask(() => asked));
    }

    [Fact]
    public async Task A_launch_with_nobody_running_becomes_the_instance()
    {
        var hooked = 0;

        var (instance, handedOver) = await Launch(_dir, Limit, () => hooked++);

        using (instance)
        {
            Assert.NotNull(instance);
            Assert.False(handedOver);
            Assert.Equal(0, hooked);
            Assert.Null(SingleInstance.TryAcquire(_dir));
        }
    }

    [Fact]
    public async Task A_launch_that_finds_one_running_hands_over_and_has_nothing_left_to_do()
    {
        using var first = SingleInstance.TryAcquire(_dir)!;
        var steps = new ConcurrentQueue<string>();
        first.Listen(() =>
        {
            steps.Enqueue("asked");
            return true;
        });

        var (instance, handedOver) = await Launch(_dir, Limit, () => steps.Enqueue("leave given"));

        Assert.Null(instance);
        Assert.True(handedOver);
        // Leave to take the foreground comes before the question, never after, and the first yes ends the launch.
        var seen = steps.ToArray();
        Assert.Equal(["leave given", "asked"], seen[^2..]);
        Assert.Single(seen, "asked");
    }

    [Fact]
    public async Task A_launch_keeps_asking_while_the_running_one_is_still_starting()
    {
        using var first = SingleInstance.TryAcquire(_dir)!;
        var asked = 0;
        var hooked = 0;

        // The mutex is taken first and the pipe a little later, and the window later still.
        var launch = Launch(_dir, Limit, () => hooked++);
        await Task.Delay(300);
        first.Listen(() => Interlocked.Increment(ref asked) >= 3);
        var (instance, handedOver) = await launch;

        Assert.Null(instance);
        Assert.True(handedOver);
        Assert.Equal(3, asked);
        Assert.True(hooked >= 3, $"hooked {hooked} times");
    }

    [Fact]
    public async Task A_launch_takes_over_from_an_instance_that_was_closing()
    {
        var first = SingleInstance.TryAcquire(_dir)!;
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Listen(() =>
        {
            asked.TrySetResult();
            return false;   // the window has closed; the process is on its way out
        });

        var launch = Launch(_dir, Limit);
        await asked.Task.WaitAsync(Limit);
        first.Dispose();
        var (instance, handedOver) = await launch;

        using (instance)
        {
            Assert.NotNull(instance);
            Assert.False(handedOver);
        }
    }

    [Fact]
    public async Task A_launch_gives_up_on_an_instance_that_never_answers()
    {
        using var first = SingleInstance.TryAcquire(_dir)!;   // holds the directory, answers nobody
        var patience = TimeSpan.FromMilliseconds(600);
        var waited = Stopwatch.StartNew();

        var (instance, handedOver) = await Launch(_dir, patience);

        Assert.Null(instance);
        Assert.False(handedOver);
        Assert.True(waited.Elapsed >= patience, $"gave up after {waited.ElapsedMilliseconds} ms");
        Assert.True(waited.Elapsed < TimeSpan.FromSeconds(5), $"took {waited.ElapsedMilliseconds} ms to give up");
    }

    [Fact]
    public void Listening_twice_or_after_the_end_is_refused()
    {
        var first = SingleInstance.TryAcquire(_dir)!;
        first.Listen(() => true);

        Assert.Throws<InvalidOperationException>(() => first.Listen(() => true));
        first.Dispose();
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.Listen(() => true));
    }
}
