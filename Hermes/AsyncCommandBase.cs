using Hermes.Interfaces;
using System.Windows.Input;

namespace Hermes;

/// <summary>
/// What happens when an async command is invoked while a previous run is still in progress.
/// </summary>
public enum ConcurrencyMode
{
    /// <summary>CanExecute is false while running (default, classic behavior).</summary>
    DisableWhileRunning,

    /// <summary>The running execution is cancelled and the new one starts immediately.</summary>
    CancelPrevious,

    /// <summary>New invocations wait for the running one and execute one by one in call order.</summary>
    Queue,

    /// <summary>Every invocation runs independently and concurrently.</summary>
    Parallel,

    /// <summary>Supersedes earlier invocations immediately, including when scheduling debounced work.</summary>
    LatestWins
}

/// <summary>
/// Common engine of all async commands: concurrency modes, cancellation, timeout, retry,
/// loading indicator, sync/async exception handlers, IsExecuting notifications.
/// </summary>
public abstract class AsyncCommandBase : DelegateCommandBase, IAsyncCommand
{
    private readonly object _sync = new();
    private readonly List<Execution> _running = new();
    private long _latestVersion;
    private bool _stopping;
    private readonly SemaphoreSlim _queueGate = new(1, 1);
    private int _runningCount;
    private DelegateCommand? _cancelCommand;

    protected Action<bool>? _loadingIndicator;
    protected Func<Exception, Task>? _asyncExceptionHandler;
    protected ConcurrencyMode _mode = ConcurrencyMode.DisableWhileRunning;
    protected TimeSpan? _timeout;
    protected int _retryCount;
    protected TimeSpan _retryDelay;
    protected Func<Exception, bool>? _retryFilter;

    /// <summary>True while at least one execution (running or queued) is in progress. Bindable.</summary>
    public bool IsExecuting => Volatile.Read(ref _runningCount) > 0;

    /// <summary>Number of executions in progress (running + queued). Bindable.</summary>
    public int RunningCount => Volatile.Read(ref _runningCount);

    /// <summary>Current concurrency mode.</summary>
    public ConcurrencyMode Concurrency => _mode;

    /// <summary>
    /// Command that cancels all running executions. Enabled only while <see cref="IsExecuting"/>.
    /// Bind it to a "Cancel" button.
    /// </summary>
    public ICommand CancelCommand => _cancelCommand ??= new DelegateCommand(Cancel, () => IsExecuting);

    /// <summary>Cancels all running (and queued) executions.</summary>
    public virtual void Cancel()
    {
        Execution[] snapshot;
        lock (_sync)
        {
            _latestVersion++;
            snapshot = _running.ToArray();
        }
        CancelExecutions(snapshot);
    }

    private static void CancelExecutions(Execution[] executions)
    {
        List<Exception>? errors = null;
        foreach (var execution in executions)
        {
            try { execution.Cancel(); }
            catch (Exception exception) { (errors ??= []).Add(exception); }
        }
        if (errors is not null)
            throw new AggregateException(errors);
    }

    private protected async Task<long?> ReserveLatestExecutionAsync()
    {
        Execution[] previous;
        long version;
        lock (_sync)
        {
            if (_mode != ConcurrencyMode.LatestWins || _stopping)
                return null;
            version = ++_latestVersion;
            previous = _running.ToArray();
        }

        try { CancelExecutions(previous); }
        catch (Exception exception)
        {
            if (!await HandleExceptionAsync(exception))
                throw;
        }
        return version;
    }

    private protected bool TryPublish(CancellationToken token, long? version, Action update)
    {
        lock (_sync)
        {
            if (_stopping || token.IsCancellationRequested || (version.HasValue && version != _latestVersion))
                return false;
            update();
            return true;
        }
    }

    /// <summary>
    /// Applies the concurrency mode to a CanExecute condition.
    /// </summary>
    protected bool CanRunNow(bool condition)
        => !IsDisposed && condition && (_mode != ConcurrencyMode.DisableWhileRunning || !IsExecuting);

    /// <summary>Implements <see cref="IAsyncCommand.ExecuteAsync"/> for untyped callers.</summary>
    protected abstract Task ExecuteUntypedAsync(object? parameter, CancellationToken cancellationToken);

    Task IAsyncCommand.ExecuteAsync(object? parameter, CancellationToken cancellationToken)
        => ExecuteUntypedAsync(parameter, cancellationToken);

    /// <summary>
    /// Runs one execution applying mode, delay, timeout, retry, cancellation and error handling.
    /// The synchronous part (up to the first real await) already sets IsExecuting.
    /// </summary>
    protected Task RunAsync(
        Func<Task>? before,
        Func<CancellationToken, Task> execute,
        Func<Task>? after,
        CancellationToken external)
        => RunTrackedAsync(before, (token, _) => execute(token), after, external);

    private protected async Task RunTrackedAsync(
        Func<Task>? before,
        Func<CancellationToken, long?, Task> execute,
        Func<Task>? after,
        CancellationToken external,
        long? latestVersion = null)
    {
        var mode = _mode;
        if (external.IsCancellationRequested)
            return;

        Execution execution;
        Execution[] previous = [];
        bool first;
        lock (_sync)
        {
            if (_stopping || (mode == ConcurrencyMode.DisableWhileRunning && _runningCount != 0)
                || (latestVersion.HasValue && latestVersion != _latestVersion))
                return;

            execution = new Execution(external);
            if (mode == ConcurrencyMode.CancelPrevious || (mode == ConcurrencyMode.LatestWins && !latestVersion.HasValue))
                previous = _running.ToArray();
            if (mode == ConcurrencyMode.LatestWins && !latestVersion.HasValue)
                latestVersion = ++_latestVersion;

            _running.Add(execution);
            first = Interlocked.Increment(ref _runningCount) == 1;
        }

        var token = execution.Token;
        bool gateTaken = false;
        try
        {
            CancelExecutions(previous);
            NotifyRunning(first, true);

            if (mode == ConcurrencyMode.Queue)
            {
                await _queueGate.WaitAsync(token);
                gateTaken = true;
            }

            token.ThrowIfCancellationRequested();
            Log("Executing async command");

            if (_delay.HasValue)
                await Task.Delay(_delay.Value, token);

            token.ThrowIfCancellationRequested();
            if (before != null)
                await before();

            await ExecuteWithPolicyAsync(ct => execute(ct, latestVersion), token);

            token.ThrowIfCancellationRequested();
            if (after != null)
                await after();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Expected cancellation.
        }
        catch (Exception ex)
        {
            if (!await HandleExceptionAsync(ex))
                throw;
        }
        finally
        {
            bool last;
            lock (_sync)
            {
                _running.Remove(execution);
                last = Interlocked.Decrement(ref _runningCount) == 0;
            }
            execution.Dispose();
            if (gateTaken)
                _queueGate.Release();

            try { NotifyRunning(last, false); }
            catch (Exception exception)
            {
                if (!await HandleExceptionAsync(exception))
                    throw;
            }
        }
    }

    private async Task<bool> HandleExceptionAsync(Exception ex)
    {
        var asyncHandler = _asyncExceptionHandler;
        if (asyncHandler != null)
        {
            await asyncHandler(ex);
            return true;
        }
        return HandleException(ex);
    }

    private async Task ExecuteWithPolicyAsync(Func<CancellationToken, Task> execute, CancellationToken token)
    {
        int attempt = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await AttemptAsync(execute, token);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException
                                       && !token.IsCancellationRequested
                                       && attempt < _retryCount
                                       && (_retryFilter?.Invoke(ex) ?? true))
            {
                attempt++;
                Log($"Retry {attempt}/{_retryCount} after error: {ex.Message}");
                if (_retryDelay > TimeSpan.Zero)
                    await Task.Delay(_retryDelay, token);
            }
        }
    }

    private async Task AttemptAsync(Func<CancellationToken, Task> execute, CancellationToken token)
    {
        if (!_timeout.HasValue)
        {
            await execute(token);
            return;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(_timeout.Value);
        try
        {
            await execute(timeoutCts.Token);
            timeoutCts.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new TimeoutException($"Command timed out after {_timeout.Value}.");
        }
    }

    private void NotifyRunning(bool stateChanged, bool isExecuting)
    {
        if (stateChanged)
        {
            _loadingIndicator?.Invoke(isExecuting);
            OnPropertyChanged(nameof(IsExecuting));
            _cancelCommand?.RaiseCanExecuteChanged();
        }
        OnPropertyChanged(nameof(RunningCount));
        RaiseCanExecuteChanged();
    }

    #region Configuration (used by AsyncCommandExtensions)

    internal void ConfigureLoadingIndicator(Action<bool> indicator) => _loadingIndicator = indicator;
    internal void ConfigureConcurrency(ConcurrencyMode mode) => _mode = mode;
    internal void ConfigureTimeout(TimeSpan timeout) => _timeout = timeout;
    internal void ConfigureAsyncExceptionHandler(Func<Exception, Task> handler) => _asyncExceptionHandler = handler;
    internal void ConfigureRetry(int count, TimeSpan delay, Func<Exception, bool>? filter)
    {
        _retryCount = Math.Max(0, count);
        _retryDelay = delay;
        _retryFilter = filter;
    }

    #endregion

    protected override void Dispose(bool disposing)
    {
        if (!disposing)
        {
            base.Dispose(disposing);
            return;
        }

        Execution[] snapshot;
        lock (_sync)
        {
            if (_stopping)
                return;
            _stopping = true;
            snapshot = _running.ToArray();
        }

        try { CancelExecutions(snapshot); }
        finally
        {
            _cancelCommand?.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class Execution(CancellationToken external) : IDisposable
    {
        private readonly CancellationTokenSource _source = CancellationTokenSource.CreateLinkedTokenSource(external);
        private readonly object _sync = new();
        private bool _cancelling;
        private bool _finished;

        public CancellationToken Token => _source.Token;

        public void Cancel()
        {
            lock (_sync)
            {
                if (_finished || _cancelling || _source.IsCancellationRequested)
                    return;
                _cancelling = true;
            }

            try { _source.Cancel(); }
            finally
            {
                lock (_sync)
                {
                    _cancelling = false;
                    if (_finished)
                        _source.Dispose();
                }
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _finished = true;
                if (!_cancelling)
                    _source.Dispose();
            }
        }
    }

}

/// <summary>
/// Fluent configuration of async commands.
/// </summary>
public static class AsyncCommandExtensions
{
    /// <summary>Callback invoked with true when execution starts and false when all executions finish.</summary>
    public static TCommand WithLoadingIndicator<TCommand>(this TCommand command, Action<bool> loadingIndicator)
        where TCommand : AsyncCommandBase
    {
        ArgumentNullException.ThrowIfNull(command);
        command.ConfigureLoadingIndicator(loadingIndicator);
        return command;
    }

    /// <summary>Selects what happens when the command is invoked while already running.</summary>
    public static TCommand WithConcurrency<TCommand>(this TCommand command, ConcurrencyMode mode)
        where TCommand : AsyncCommandBase
    {
        ArgumentNullException.ThrowIfNull(command);
        command.ConfigureConcurrency(mode);
        return command;
    }

    /// <summary>Requests cancellation at the deadline and reports TimeoutException once the attempt stops.</summary>
    public static TCommand WithTimeout<TCommand>(this TCommand command, TimeSpan timeout)
        where TCommand : AsyncCommandBase
    {
        ArgumentNullException.ThrowIfNull(command);
        command.ConfigureTimeout(timeout);
        return command;
    }

    /// <summary>
    /// Retries the main action up to <paramref name="retryCount"/> additional times on failure.
    /// Cancellation is never retried. <paramref name="shouldRetry"/> may filter exceptions.
    /// </summary>
    public static TCommand WithRetry<TCommand>(this TCommand command, int retryCount, TimeSpan delay = default, Func<Exception, bool>? shouldRetry = null)
        where TCommand : AsyncCommandBase
    {
        ArgumentNullException.ThrowIfNull(command);
        command.ConfigureRetry(retryCount, delay, shouldRetry);
        return command;
    }

    /// <summary>Asynchronous exception handler (takes priority over CatchExceptions).</summary>
    public static TCommand CatchExceptionsAsync<TCommand>(this TCommand command, Func<Exception, Task> handler)
        where TCommand : AsyncCommandBase
    {
        ArgumentNullException.ThrowIfNull(command);
        command.ConfigureAsyncExceptionHandler(handler);
        return command;
    }
}
