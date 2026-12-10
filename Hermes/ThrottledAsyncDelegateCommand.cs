namespace Hermes;

/*
    // Async work at most once per second; extra calls are dropped
    SyncCommand = new ThrottledAsyncDelegateCommand(
        async ct => await _service.SyncAsync(ct),
        TimeSpan.FromSeconds(1));

    // The LAST dropped call is executed when the interval ends
    SaveDraftCommand = new ThrottledAsyncDelegateCommand<string>(
        async (text, ct) => await _drafts.SaveAsync(text, ct),
        TimeSpan.FromSeconds(2),
        executeTrailing: true);
 */

/// <summary>
/// ASYNC THROTTLE - starts the async action no more than once per interval.
/// The first call starts immediately; calls inside the interval are dropped
/// (or the last of them starts at the end of the interval when <c>executeTrailing</c> is true).
/// CanExecute (including the concurrency mode rule) is checked when the call actually starts,
/// so with the default <see cref="ConcurrencyMode.DisableWhileRunning"/> a call that arrives while the
/// previous run is still executing is skipped. All async features (timeout, retry, CancelCommand,
/// IsExecuting, ...) are inherited from <see cref="AsyncDelegateCommand"/>.
/// </summary>
public class ThrottledAsyncDelegateCommand : AsyncDelegateCommand
{
    private readonly Throttler _throttler;
    private Action<object?>? _invoke;

    public ThrottledAsyncDelegateCommand(Func<Task> executeMethod, TimeSpan throttleInterval, bool executeTrailing = false)
        : base(executeMethod)
    {
        _throttler = new Throttler(throttleInterval, executeTrailing);
    }

    public ThrottledAsyncDelegateCommand(Func<CancellationToken, Task> executeMethod, TimeSpan throttleInterval, bool executeTrailing = false)
        : base(executeMethod)
    {
        _throttler = new Throttler(throttleInterval, executeTrailing);
    }

    public ThrottledAsyncDelegateCommand(Func<Task> executeMethod, Func<bool> canExecuteMethod, TimeSpan throttleInterval, bool executeTrailing = false)
        : base(executeMethod, canExecuteMethod)
    {
        _throttler = new Throttler(throttleInterval, executeTrailing);
    }

    public ThrottledAsyncDelegateCommand(Func<CancellationToken, Task> executeMethod, Func<bool> canExecuteMethod, TimeSpan throttleInterval, bool executeTrailing = false)
        : base(executeMethod, canExecuteMethod)
    {
        _throttler = new Throttler(throttleInterval, executeTrailing);
    }

    /// <summary>Applies throttle and awaits the selected invocation. Dropped calls complete without executing.</summary>
    public async Task ScheduleAsync(CancellationToken cancellationToken = default)
    {
        if (await _throttler.WaitAsync(cancellationToken))
            await ExecuteAsync(cancellationToken);
    }

    public override void Cancel()
    {
        _throttler.Cancel();
        base.Cancel();
    }

    protected override void Execute(object? parameter)
        => _throttler.Invoke(parameter, _invoke ??= ExecuteThrottled);

    private void ExecuteThrottled(object? parameter)
    {
        if (!IsDisposed && CanExecute(parameter))
            base.Execute(parameter);
    }

    protected override Task ExecuteUntypedAsync(object? parameter, CancellationToken cancellationToken)
        => ScheduleAsync(cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _throttler.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// ASYNC THROTTLE with a typed parameter.
/// </summary>
public class ThrottledAsyncDelegateCommand<T> : AsyncDelegateCommand<T>
{
    private readonly Throttler _throttler;
    private Action<object?>? _invoke;

    public ThrottledAsyncDelegateCommand(Func<T, Task> executeMethod, TimeSpan throttleInterval, bool executeTrailing = false)
        : base(executeMethod)
    {
        _throttler = new Throttler(throttleInterval, executeTrailing);
    }

    public ThrottledAsyncDelegateCommand(Func<T, CancellationToken, Task> executeMethod, TimeSpan throttleInterval, bool executeTrailing = false)
        : base(executeMethod)
    {
        _throttler = new Throttler(throttleInterval, executeTrailing);
    }

    public ThrottledAsyncDelegateCommand(Func<T, Task> executeMethod, Func<T, bool> canExecuteMethod, TimeSpan throttleInterval, bool executeTrailing = false)
        : base(executeMethod, canExecuteMethod)
    {
        _throttler = new Throttler(throttleInterval, executeTrailing);
    }

    public ThrottledAsyncDelegateCommand(Func<T, CancellationToken, Task> executeMethod, Func<T, bool> canExecuteMethod, TimeSpan throttleInterval, bool executeTrailing = false)
        : base(executeMethod, canExecuteMethod)
    {
        _throttler = new Throttler(throttleInterval, executeTrailing);
    }

    /// <summary>Applies throttle and awaits the selected invocation. Dropped calls complete without executing.</summary>
    public async Task ScheduleAsync(T parameter, CancellationToken cancellationToken = default)
    {
        if (await _throttler.WaitAsync(cancellationToken))
            await ExecuteAsync(parameter, cancellationToken);
    }

    public override void Cancel()
    {
        _throttler.Cancel();
        base.Cancel();
    }

    protected override void Execute(object? parameter)
        => _throttler.Invoke(parameter, _invoke ??= ExecuteThrottled);

    private void ExecuteThrottled(object? parameter)
    {
        if (!IsDisposed && CanExecute(parameter))
            base.Execute(parameter);
    }

    protected override Task ExecuteUntypedAsync(object? parameter, CancellationToken cancellationToken)
        => ScheduleAsync(CommandParameter.Cast<T>(parameter), cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _throttler.Dispose();
        base.Dispose(disposing);
    }
}
