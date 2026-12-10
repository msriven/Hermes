namespace Hermes;

/// <summary>One replaceable timer ticket. Its owner serializes scheduling and elapsed-state updates.</summary>
internal sealed class InvocationTimer(TimeProvider time, Action elapsed, Action? cancelled = null) : IDisposable
{
    private ITimer? _timer;
    private TaskCompletionSource<bool>? _pending;
    private long _started;
    private TimeSpan _delay;

    public object Sync { get; } = new();
    public TimeProvider Time { get; } = time;
    public bool IsDisposed { get; private set; }

    public Task<bool> Schedule(TimeSpan delay, CancellationToken token, bool keepDeadline = false)
    {
        bool reuseDeadline = keepDeadline && _pending is not null;
        _pending?.TrySetResult(false);
        if (delay <= TimeSpan.Zero)
        {
            Cancel();
            elapsed();
            return Task.FromResult(true);
        }

        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _timer ??= Time.CreateTimer(static state => ((InvocationTimer)state!).Tick(), this,
            Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _pending = pending;
        if (!reuseDeadline)
        {
            _started = Time.GetTimestamp();
            _delay = delay;
            _timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
        return token.CanBeCanceled ? AwaitWithCancellationAsync(pending, token) : pending.Task;
    }

    private async Task<bool> AwaitWithCancellationAsync(TaskCompletionSource<bool> pending, CancellationToken token)
    {
        try { return await pending.Task.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            lock (Sync)
            {
                if (ReferenceEquals(_pending, pending))
                {
                    Cancel();
                    cancelled?.Invoke();
                }
            }
            return false;
        }
    }

    private void Tick()
    {
        lock (Sync)
        {
            if (_pending is not { } pending)
                return;

            // A callback queued before Change can still arrive after a replacement.
            var remaining = _delay - Time.GetElapsedTime(_started);
            if (remaining > TimeSpan.Zero)
            {
                _timer!.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }

            _pending = null;
            elapsed();
            pending.TrySetResult(true);
        }
    }

    public void Cancel()
    {
        _pending?.TrySetResult(false);
        _pending = null;
        _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        lock (Sync)
        {
            if (IsDisposed)
                return;
            IsDisposed = true;
            Cancel();
            _timer?.Dispose();
        }
    }
}
