
namespace Hermes;

/*
    SearchCommand = new DebouncedDelegateCommand(PerformSearch, TimeSpan.FromMilliseconds(500));

    // Even if the user keeps typing, run at least every 2 seconds
    SearchCommand = new DebouncedDelegateCommand(
        PerformSearch, TimeSpan.FromMilliseconds(500), maxWait: TimeSpan.FromSeconds(2));

    // Async: debounce + cancel the previous request
    SearchCommand = new DebouncedAsyncDelegateCommand<string>(
            async (q, ct) => await SearchAsync(q, ct),
            TimeSpan.FromMilliseconds(300))
        .WithConcurrency(ConcurrencyMode.CancelPrevious);

    // With a CanExecute condition
    SearchCommand = new DebouncedAsyncDelegateCommand<string>(
        (q, ct) => SearchAsync(q, ct),
        q => !string.IsNullOrWhiteSpace(q),
        TimeSpan.FromMilliseconds(300));
 */

/// <summary>
/// Shared debounce logic. <see cref="Schedule"/> completes successfully only for the LAST call of a burst.
/// With <c>maxWait</c> a burst can't postpone execution longer than maxWait since its first call.
/// </summary>
internal sealed class Debouncer : IDisposable
{
    private readonly InvocationTimer _timer;
    private readonly TimeSpan _interval;
    private readonly TimeSpan? _maxWait;
    private long? _firstTimestamp;
    private long _latestVersion;
    private long _scheduleVersion;

    public Debouncer(TimeSpan interval, TimeSpan? maxWait, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(interval, TimeSpan.Zero);
        if (maxWait.HasValue)
            ArgumentOutOfRangeException.ThrowIfLessThan(maxWait.Value, TimeSpan.Zero);
        _interval = interval;
        _maxWait = maxWait;
        _timer = new InvocationTimer(timeProvider ?? TimeProvider.System, OnElapsed, OnElapsed);
    }

    public Ticket Schedule(CancellationToken token = default, long? latestVersion = null)
    {
        lock (_timer.Sync)
        {
            if (_timer.IsDisposed || token.IsCancellationRequested || latestVersion < _latestVersion)
                return new Ticket(Task.FromResult(false), _scheduleVersion);
            if (latestVersion.HasValue)
                _latestVersion = latestVersion.Value;

            _firstTimestamp ??= _timer.Time.GetTimestamp();
            var delay = _interval;
            if (_maxWait is { } limit)
            {
                var remaining = limit - _timer.Time.GetElapsedTime(_firstTimestamp.Value);
                if (remaining < delay)
                    delay = remaining;
            }
            return new Ticket(_timer.Schedule(delay, token), ++_scheduleVersion);
        }
    }

    public bool IsCurrent(Ticket ticket)
    {
        lock (_timer.Sync)
            return !_timer.IsDisposed && ticket.Version == _scheduleVersion;
    }

    private void OnElapsed() => _firstTimestamp = null;

    public void Cancel()
    {
        lock (_timer.Sync)
        {
            _firstTimestamp = null;
            _scheduleVersion++;
            _timer.Cancel();
        }
    }

    public void Dispose() => _timer.Dispose();

    internal readonly record struct Ticket(Task<bool> Ready, long Version);
}

/// <summary>
/// DEBOUNCE - executes the command only after a pause without new calls.
/// CanExecute is re-checked right before the delayed execution.
/// </summary>
public class DebouncedDelegateCommand : DelegateCommand
{
    private readonly Debouncer _debouncer;

    public DebouncedDelegateCommand(Action executeMethod, TimeSpan debounceInterval, TimeSpan? maxWait = null)
        : base(executeMethod)
    {
        _debouncer = new Debouncer(debounceInterval, maxWait);
    }

    public DebouncedDelegateCommand(Action executeMethod, Func<bool> canExecuteMethod, TimeSpan debounceInterval, TimeSpan? maxWait = null)
        : base(executeMethod, canExecuteMethod)
    {
        _debouncer = new Debouncer(debounceInterval, maxWait);
    }

    /// <summary>Cancels the pending (not yet executed) call, if any.</summary>
    public void CancelPending() => _debouncer.Cancel();

    protected override async void Execute(object? parameter)
    {
        var ticket = _debouncer.Schedule();
        if (await ticket.Ready && _debouncer.IsCurrent(ticket) && !IsDisposed && CanExecute(parameter))
            base.Execute(parameter);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _debouncer.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// DEBOUNCE with typed parameter. The last parameter wins.
/// </summary>
public class DebouncedDelegateCommand<T> : DelegateCommand<T>
{
    private readonly Debouncer _debouncer;

    public DebouncedDelegateCommand(Action<T> executeMethod, TimeSpan debounceInterval, TimeSpan? maxWait = null)
        : base(executeMethod)
    {
        _debouncer = new Debouncer(debounceInterval, maxWait);
    }

    public DebouncedDelegateCommand(Action<T> executeMethod, Func<T, bool> canExecuteMethod, TimeSpan debounceInterval, TimeSpan? maxWait = null)
        : base(executeMethod, canExecuteMethod)
    {
        _debouncer = new Debouncer(debounceInterval, maxWait);
    }

    public void CancelPending() => _debouncer.Cancel();

    protected override async void Execute(object? parameter)
    {
        var ticket = _debouncer.Schedule();
        if (await ticket.Ready && _debouncer.IsCurrent(ticket) && !IsDisposed && CanExecute(parameter))
            base.Execute(parameter);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _debouncer.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// Async DEBOUNCE: waits for a pause, then runs the async action (with all async features:
/// concurrency modes, timeout, retry, cancellation). Combine with
/// <c>WithConcurrency(ConcurrencyMode.CancelPrevious)</c> for search-as-you-type, otherwise
/// CanExecute is false while a previous run is still in progress.
/// </summary>
public class DebouncedAsyncDelegateCommand : AsyncDelegateCommand
{
    private readonly Debouncer _debouncer;

    public DebouncedAsyncDelegateCommand(Func<Task> executeMethod, TimeSpan debounceInterval, TimeSpan? maxWait = null)
        : base(executeMethod)
    {
        _debouncer = new Debouncer(debounceInterval, maxWait);
    }

    public DebouncedAsyncDelegateCommand(Func<CancellationToken, Task> executeMethod, TimeSpan debounceInterval, TimeSpan? maxWait = null)
        : base(executeMethod)
    {
        _debouncer = new Debouncer(debounceInterval, maxWait);
    }

    public DebouncedAsyncDelegateCommand(Func<Task> executeMethod, Func<bool> canExecuteMethod, TimeSpan debounceInterval, TimeSpan? maxWait = null)
        : base(executeMethod, canExecuteMethod)
    {
        _debouncer = new Debouncer(debounceInterval, maxWait);
    }

    public DebouncedAsyncDelegateCommand(Func<CancellationToken, Task> executeMethod, Func<bool> canExecuteMethod, TimeSpan debounceInterval, TimeSpan? maxWait = null)
        : base(executeMethod, canExecuteMethod)
    {
        _debouncer = new Debouncer(debounceInterval, maxWait);
    }

    public void CancelPending() => _debouncer.Cancel();

    /// <summary>Waits for the debounce window and the resulting execution. Superseded calls complete without executing.</summary>
    public async Task ScheduleAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return;
        var version = await ReserveLatestExecutionAsync();
        var ticket = _debouncer.Schedule(cancellationToken, version);
        if (await ticket.Ready && _debouncer.IsCurrent(ticket))
            await ExecuteImmediateAsync(cancellationToken, version);
    }

    public override void Cancel()
    {
        CancelPending();
        base.Cancel();
    }

    protected override async void Execute(object? parameter) => await ScheduleAsync();

    protected override Task ExecuteUntypedAsync(object? parameter, CancellationToken cancellationToken)
        => ScheduleAsync(cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _debouncer.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// Async DEBOUNCE with typed parameter. The last parameter wins.
/// </summary>
public class DebouncedAsyncDelegateCommand<T> : AsyncDelegateCommand<T>
{
    private readonly Debouncer _debouncer;

    public DebouncedAsyncDelegateCommand(Func<T, Task> executeMethod, TimeSpan debounceInterval, TimeSpan? maxWait = null)
        : base(executeMethod)
    {
        _debouncer = new Debouncer(debounceInterval, maxWait);
    }

    public DebouncedAsyncDelegateCommand(Func<T, CancellationToken, Task> executeMethod, TimeSpan debounceInterval, TimeSpan? maxWait = null)
        : base(executeMethod)
    {
        _debouncer = new Debouncer(debounceInterval, maxWait);
    }

    public DebouncedAsyncDelegateCommand(Func<T, Task> executeMethod, Func<T, bool> canExecuteMethod, TimeSpan debounceInterval, TimeSpan? maxWait = null)
        : base(executeMethod, canExecuteMethod)
    {
        _debouncer = new Debouncer(debounceInterval, maxWait);
    }

    public DebouncedAsyncDelegateCommand(Func<T, CancellationToken, Task> executeMethod, Func<T, bool> canExecuteMethod, TimeSpan debounceInterval, TimeSpan? maxWait = null)
        : base(executeMethod, canExecuteMethod)
    {
        _debouncer = new Debouncer(debounceInterval, maxWait);
    }

    public void CancelPending() => _debouncer.Cancel();

    /// <summary>Waits for the debounce window and the resulting execution. Superseded calls complete without executing.</summary>
    public async Task ScheduleAsync(T parameter, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return;
        var version = await ReserveLatestExecutionAsync();
        var ticket = _debouncer.Schedule(cancellationToken, version);
        if (await ticket.Ready && _debouncer.IsCurrent(ticket))
            await ExecuteImmediateAsync(parameter, cancellationToken, version);
    }

    public override void Cancel()
    {
        CancelPending();
        base.Cancel();
    }

    protected override async void Execute(object? parameter)
    {
        if (CommandParameter.TryCast<T>(parameter, out var typed))
            await ScheduleAsync(typed);
    }

    protected override Task ExecuteUntypedAsync(object? parameter, CancellationToken cancellationToken)
        => ScheduleAsync(CommandParameter.Cast<T>(parameter), cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _debouncer.Dispose();
        base.Dispose(disposing);
    }
}
