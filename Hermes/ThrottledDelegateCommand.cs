
namespace Hermes;

/*
    // At most once per 100 ms, extra calls are dropped
    ScrollCommand = new ThrottledDelegateCommand(OnScroll, TimeSpan.FromMilliseconds(100));

    // Same, but the LAST dropped call is executed at the end of the interval
    ScrollCommand = new ThrottledDelegateCommand<double>(
        offset => ScrollTo(offset),
        TimeSpan.FromMilliseconds(100),
        executeTrailing: true);
 */

/// <summary>
/// Shared, thread-safe throttle logic. Leading call is immediate. With <c>trailing</c> the last call that
/// was dropped during the interval is executed when the interval ends (on the captured SynchronizationContext).
/// </summary>
internal sealed class Throttler : IDisposable
{
    private readonly TimeSpan _interval;
    private readonly bool _trailing;
    private readonly InvocationTimer _timer;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private TrailingInvocation? _trailingInvocation;
    private long _lastTimestamp;
    private bool _hasRun;

    public Throttler(TimeSpan interval, bool trailing, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(interval, TimeSpan.Zero);
        _interval = interval;
        _trailing = trailing;
        _timer = new InvocationTimer(timeProvider ?? TimeProvider.System, OnElapsed);
    }

    public Task<bool> WaitAsync(CancellationToken token = default)
    {
        lock (_timer.Sync)
        {
            if (_timer.IsDisposed || token.IsCancellationRequested)
                return Task.FromResult(false);

            var remaining = Remaining();
            _trailingInvocation = null;
            if (remaining <= TimeSpan.Zero)
            {
                _timer.Cancel();
                OnElapsed();
                return Task.FromResult(true);
            }

            return _trailing ? _timer.Schedule(remaining, token, keepDeadline: true) : Task.FromResult(false);
        }
    }

    public void Invoke(object? parameter, Action<object?> execute)
    {
        TrailingInvocation? trailing = null;
        lock (_timer.Sync)
        {
            if (_timer.IsDisposed)
                return;

            var remaining = Remaining();
            if (remaining <= TimeSpan.Zero)
            {
                _trailingInvocation = null;
                _timer.Cancel();
                OnElapsed();
            }
            else if (!_trailing)
            {
                return;
            }
            else if (_trailingInvocation?.Ready.IsCompleted == false)
            {
                _trailingInvocation.Parameter = parameter;
                return;
            }
            else
            {
                trailing = new TrailingInvocation(_timer.Schedule(remaining, default, keepDeadline: true), parameter);
                _trailingInvocation = trailing;
            }
        }

        if (trailing is null)
            execute(parameter);
        else
            DispatchTrailing(trailing, execute);
    }

    private TimeSpan Remaining()
        => _hasRun ? _interval - _timer.Time.GetElapsedTime(_lastTimestamp) : TimeSpan.Zero;

    private async void DispatchTrailing(TrailingInvocation invocation, Action<object?> execute)
    {
        if (!await invocation.Ready.ConfigureAwait(false))
            return;

        object? parameter;
        lock (_timer.Sync)
        {
            if (_timer.IsDisposed)
                return;
            if (ReferenceEquals(_trailingInvocation, invocation))
                _trailingInvocation = null;
            parameter = invocation.Parameter;
        }

        if (_context is null)
            execute(parameter);
        else
            _context.Post(_ => execute(parameter), null);
    }

    private void OnElapsed()
    {
        _hasRun = true;
        _lastTimestamp = _timer.Time.GetTimestamp();
    }

    public void Cancel()
    {
        lock (_timer.Sync)
        {
            _trailingInvocation = null;
            _timer.Cancel();
        }
    }

    public void Dispose()
    {
        lock (_timer.Sync)
        {
            _trailingInvocation = null;
            _timer.Dispose();
        }
    }

    private sealed class TrailingInvocation(Task<bool> ready, object? parameter)
    {
        public Task<bool> Ready { get; } = ready;
        public object? Parameter { get; set; } = parameter;
    }
}

/// <summary>
/// THROTTLE - executes the command no more than once per interval.
/// The first call is immediate; calls inside the interval are dropped
/// (or the last of them is executed at the end of the interval when <c>executeTrailing</c> is true).
/// </summary>
public class ThrottledDelegateCommand : DelegateCommand
{
    private readonly Throttler _throttler;
    private Action<object?>? _invoke;

    public ThrottledDelegateCommand(Action executeMethod, TimeSpan throttleInterval, bool executeTrailing = false)
        : base(executeMethod)
    {
        _throttler = new Throttler(throttleInterval, executeTrailing);
    }

    public ThrottledDelegateCommand(Action executeMethod, Func<bool> canExecuteMethod, TimeSpan throttleInterval, bool executeTrailing = false)
        : base(executeMethod, canExecuteMethod)
    {
        _throttler = new Throttler(throttleInterval, executeTrailing);
    }

    protected override void Execute(object? parameter)
        => _throttler.Invoke(parameter, _invoke ??= ExecuteThrottled);

    private void ExecuteThrottled(object? parameter)
    {
        if (!IsDisposed)
            base.Execute(parameter);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _throttler.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// THROTTLE with typed parameter.
/// </summary>
public class ThrottledDelegateCommand<T> : DelegateCommand<T>
{
    private readonly Throttler _throttler;
    private Action<object?>? _invoke;

    public ThrottledDelegateCommand(Action<T> executeMethod, TimeSpan throttleInterval, bool executeTrailing = false)
        : base(executeMethod)
    {
        _throttler = new Throttler(throttleInterval, executeTrailing);
    }

    public ThrottledDelegateCommand(Action<T> executeMethod, Func<T, bool> canExecuteMethod, TimeSpan throttleInterval, bool executeTrailing = false)
        : base(executeMethod, canExecuteMethod)
    {
        _throttler = new Throttler(throttleInterval, executeTrailing);
    }

    protected override void Execute(object? parameter)
        => _throttler.Invoke(parameter, _invoke ??= ExecuteThrottled);

    private void ExecuteThrottled(object? parameter)
    {
        if (!IsDisposed)
            base.Execute(parameter);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _throttler.Dispose();
        base.Dispose(disposing);
    }
}
