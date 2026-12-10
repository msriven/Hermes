using System.Windows.Input;
using Hermes.Interfaces;
using Xunit;

namespace Hermes.Tests;

public class AsyncLifecycleTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartNotificationFailureDoesNotLeaveCommandRunning(bool loadingIndicator)
    {
        int calls = 0;
        using var command = new AsyncDelegateCommand(() =>
        {
            calls++;
            return Task.CompletedTask;
        }).UseCommandManager(false);

        bool fail = true;
        void OnStart(bool running)
        {
            if (running && fail)
                throw new InvalidOperationException("Startup failed.");
        }

        if (loadingIndicator)
            command.WithLoadingIndicator(OnStart);
        else
            command.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(command.IsExecuting))
                    OnStart(command.IsExecuting);
            };

        await Assert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteAsync());
        Assert.False(command.IsExecuting);
        Assert.Equal(0, command.RunningCount);
        Assert.False(command.CancelCommand.CanExecute(null));

        fail = false;
        await command.ExecuteAsync();
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CancelPreviousInvokesCallbacksOutsideExecutionLock()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AsyncDelegateCommand<int> command = null!;
        command = new AsyncDelegateCommand<int>(async (value, token) =>
        {
            if (value != 1)
                return;
            using var registration = token.Register(() =>
            {
                // A different thread must be able to enter Cancel while this callback is executing.
                Task.Run(command.Cancel).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                release.TrySetResult();
            });
            await release.Task;
        }).UseCommandManager(false).WithConcurrency(ConcurrencyMode.CancelPrevious);

        using (command)
        {
            var oldRun = command.ExecuteAsync(1);
            try { await command.ExecuteAsync(2); }
            finally { release.TrySetResult(); }
            await oldRun;
            Assert.Equal(0, command.RunningCount);
        }
    }

    [Fact]
    public async Task ThrowingCancellationCallbackDoesNotLeaveEitherRunRegistered()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var command = new AsyncDelegateCommand<int>(async (value, token) =>
        {
            if (value != 1)
                return;
            using var registration = token.Register(() => throw new InvalidOperationException("Cancellation failed."));
            await release.Task;
        }).UseCommandManager(false).WithConcurrency(ConcurrencyMode.CancelPrevious);

        var oldRun = command.ExecuteAsync(1);
        await Assert.ThrowsAsync<AggregateException>(() => command.ExecuteAsync(2));
        release.SetResult();
        await oldRun;
        Assert.False(command.IsExecuting);
        await command.ExecuteAsync(3);
    }

    [Fact]
    public async Task PreCancelledInvocationSkipsHooksAndAction()
    {
        int calls = 0;
        Task Count() { calls++; return Task.CompletedTask; }
        using var command = new AsyncDelegateCommand(Count)
            .BeforeExecute(Count)
            .AfterExecute(Count)
            .UseCommandManager(false);

        await command.ExecuteAsync(new CancellationToken(canceled: true));

        Assert.Equal(0, calls);
        Assert.False(command.IsExecuting);
    }

    [Fact]
    public async Task CancellationBetweenAttemptsPreventsRetry()
    {
        using var source = new CancellationTokenSource();
        int attempts = 0;
        using var command = new AsyncDelegateCommand(() =>
        {
            attempts++;
            throw new InvalidOperationException();
        }).UseCommandManager(false).WithRetry(2, shouldRetry: _ =>
        {
            source.Cancel();
            return true;
        });

        await command.ExecuteAsync(source.Token);

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task TimeoutWaitsForOperationThatIgnoresCancellation()
    {
        var deadline = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var command = new AsyncDelegateCommand(async token =>
        {
            using var registration = token.Register(() => deadline.TrySetResult());
            await finish.Task;
        }).UseCommandManager(false).WithTimeout(TimeSpan.Zero);

        var run = command.ExecuteAsync();
        await deadline.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(run.IsCompleted);

        finish.SetResult();
        await Assert.ThrowsAsync<TimeoutException>(() => run);
    }
}

public class SchedulingTests
{
    [Fact]
    public async Task DebounceUsesMaxWaitAndStartsNewWindow()
    {
        var time = new ManualTimeProvider();
        using var debouncer = new Debouncer(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5), time);
        var first = debouncer.Schedule().Ready;
        time.Advance(TimeSpan.FromSeconds(2));
        var second = debouncer.Schedule().Ready;
        time.Advance(TimeSpan.FromSeconds(2));
        var latest = debouncer.Schedule().Ready;
        Assert.False(await first);
        Assert.False(await second);
        Assert.False(latest.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await latest);

        var next = debouncer.Schedule().Ready;
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(next.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.True(await next);
    }

    [Fact]
    public async Task CancelInvalidatesDebounceTicketAfterTimerHasFired()
    {
        var time = new ManualTimeProvider();
        using var debouncer = new Debouncer(TimeSpan.FromSeconds(1), null, time);
        var ticket = debouncer.Schedule();

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await ticket.Ready);
        Assert.True(debouncer.IsCurrent(ticket));
        debouncer.Cancel();
        Assert.False(debouncer.IsCurrent(ticket));
    }

    [Fact]
    public async Task CancelledTrailingSlotDoesNotMoveThrottleWindow()
    {
        var time = new ManualTimeProvider();
        using var throttle = new Throttler(TimeSpan.FromSeconds(5), true, time);
        using var cancel = new CancellationTokenSource();
        Assert.True(await throttle.WaitAsync());

        time.Advance(TimeSpan.FromSeconds(1));
        var trailing = throttle.WaitAsync(cancel.Token);
        cancel.Cancel();
        Assert.False(await trailing);

        time.Advance(TimeSpan.FromSeconds(4));
        Assert.True(await throttle.WaitAsync());
    }

    [Fact]
    public async Task ThrottleKeepsOriginalDeadlineForLatestTrailingCall()
    {
        var time = new ManualTimeProvider();
        using var throttle = new Throttler(TimeSpan.FromSeconds(5), true, time);
        Assert.True(await throttle.WaitAsync());
        time.Advance(TimeSpan.FromSeconds(1));
        var replaced = throttle.WaitAsync();
        time.Advance(TimeSpan.FromSeconds(3));
        var latest = throttle.WaitAsync();
        Assert.False(await replaced);
        Assert.False(latest.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await latest);
    }

    [Fact]
    public async Task CompositeUsesTimedInterfaceWhileDirectExecutionRemainsImmediate()
    {
        int calls = 0;
        using var child = new ThrottledAsyncDelegateCommand(() =>
        {
            calls++;
            return Task.CompletedTask;
        }, TimeSpan.FromMinutes(1)).UseCommandManager(false);
        using var parent = new AsyncSequentialCommand().UseCommandManager(false);
        parent.RegisterCommand(child);

        await parent.ExecuteAsync();
        await parent.ExecuteAsync();
        Assert.Equal(1, calls);
        await child.ExecuteAsync();
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CancellingDebouncedCommandCancelsAwaitedPendingInvocation()
    {
        using var command = new DebouncedAsyncDelegateCommand(
            () => throw new InvalidOperationException("Must not execute."), TimeSpan.FromMinutes(1));
        var pending = ((IAsyncCommand)command).ExecuteAsync(null);
        Assert.False(pending.IsCompleted);

        command.Cancel();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task NewSearchDiscardsOldResultBeforeTheDebounceWindowEnds()
    {
        var interval = TimeSpan.FromSeconds(2);
        var time = new ManualTimeProvider();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldResult = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var command = new AsyncResultCommand<string, string>((query, token) =>
        {
            if (query == "first")
            {
                started.SetResult(token);
                return oldResult.Task; // Simulates an API that ignores cancellation.
            }
            return Task.FromResult(query);
        }, debounceInterval: interval, timeProvider: time).UseCommandManager(false);

        var oldRun = command.ExecuteAsync("first");
        time.Advance(interval);
        var oldToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var newRun = command.ExecuteAsync("latest");
        Assert.True(oldToken.IsCancellationRequested);
        oldResult.SetResult("obsolete");
        await oldRun;
        Assert.False(command.HasResult);

        time.Advance(interval);
        await newRun.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(command.HasResult);
        Assert.Equal("latest", command.Result);
    }

    [Fact]
    public async Task LatestWinsIgnoresStaleProgress()
    {
        var oldReports = new TaskCompletionSource<IProgress<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var command = new AsyncProgressCommand<int, int>(async (value, progress, _) =>
        {
            if (value == 1)
            {
                oldReports.SetResult(progress);
                await finish.Task;
            }
            else
                progress.Report(value);
        }).UseCommandManager(false).WithConcurrency(ConcurrencyMode.LatestWins);

        var oldRun = Task.Run(() => command.ExecuteAsync(1));
        var oldProgress = await oldReports.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Run(() => command.ExecuteAsync(2));
        oldProgress.Report(99);
        finish.SetResult();
        await oldRun;

        Assert.Equal(2, command.Progress);
    }
}

public class UndoRecoveryTests
{
    [Fact]
    public void FailedGroupUndoCompensatesAndCanBeRetried()
    {
        var history = new UndoRedoManager();
        var values = new List<int>();
        bool fail = true;
        using (history.BeginGroup())
        {
            history.Execute(new DelegateOperation(() => values.Add(1), () =>
            {
                if (fail)
                    throw new InvalidOperationException();
                values.Remove(1);
            }));
            history.Execute(new DelegateOperation(() => values.Add(2), () => values.Remove(2)));
        }

        Assert.Throws<InvalidOperationException>(history.Undo);
        Assert.Equal(new[] { 1, 2 }, values);
        Assert.True(history.CanUndo);
        Assert.False(history.CanRedo);

        fail = false;
        history.Undo();
        Assert.Empty(values);
        history.Redo();
        Assert.Equal(new[] { 1, 2 }, values);
    }

    [Fact]
    public void FailedGroupRedoRollsBackAlreadyReappliedSteps()
    {
        var history = new UndoRedoManager();
        var values = new List<int>();
        bool fail = false;
        using (history.BeginGroup())
        {
            history.Execute(new DelegateOperation(() => values.Add(1), () => values.Remove(1)));
            history.Execute(new DelegateOperation(() =>
            {
                if (fail)
                    throw new InvalidOperationException();
                values.Add(2);
            }, () => values.Remove(2)));
        }
        history.Undo();
        fail = true;

        Assert.Throws<InvalidOperationException>(history.Redo);
        Assert.Empty(values);
        Assert.False(history.CanUndo);
        Assert.True(history.CanRedo);

        fail = false;
        history.Redo();
        Assert.Equal(new[] { 1, 2 }, values);
    }

    [Fact]
    public void FailedCompensationBlocksReplayUntilHistoryIsCleared()
    {
        var history = new UndoRedoManager();
        var fail = false;
        using (history.BeginGroup())
        {
            history.Execute(new DelegateOperation(() => { }, () => throw new InvalidOperationException("Undo failed.")));
            history.Execute(new DelegateOperation(() =>
            {
                if (fail)
                    throw new InvalidOperationException("Compensation failed.");
            }, () => { }));
        }
        fail = true;

        var failure = Assert.Throws<UndoRecoveryException>(history.Undo);
        Assert.Equal(2, failure.InnerExceptions.Count);
        Assert.True(history.IsRecoveryRequired);
        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);

        history.Clear();
        Assert.False(history.IsRecoveryRequired);
        Assert.Equal(0, history.UndoCount);
    }
}

internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _sync = new();
    private readonly List<ManualTimer> _timers = [];
    private long _timestamp;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref _timestamp);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        lock (_sync)
        {
            _timers.Add(timer);
            timer.Change(dueTime, period);
        }
        return timer;
    }

    public void Advance(TimeSpan amount)
    {
        ManualTimer[] ready;
        lock (_sync)
        {
            Interlocked.Add(ref _timestamp, amount.Ticks);
            ready = _timers.Where(timer => timer.Due <= _timestamp).ToArray();
            foreach (var timer in ready)
                timer.Due = null;
        }
        foreach (var timer in ready)
            timer.Tick();
    }

    private sealed class ManualTimer(ManualTimeProvider clock, TimerCallback callback, object? state) : ITimer
    {
        private bool _disposed;
        public long? Due { get; set; }
        public void Tick() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            lock (clock._sync)
            {
                if (_disposed)
                    return false;
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock._timestamp + dueTime.Ticks;
                return true;
            }
        }

        public void Dispose()
        {
            lock (clock._sync)
            {
                _disposed = true;
                clock._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
