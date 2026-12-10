namespace Hermes;

/// <summary>A parameterized async command with a bindable result. Defaults to latest-wins execution.</summary>
public sealed class AsyncResultCommand<TParam, TResult> : AsyncCommandBase
{
    private readonly Func<TParam, CancellationToken, Task<TResult>> _execute;
    private readonly Func<TParam, bool>? _canExecute;
    private readonly Debouncer? _debouncer;
    private ResultValue? _result;

    /// <summary>Creates a result command with optional debounce and maxWait.</summary>
    public AsyncResultCommand(
        Func<TParam, CancellationToken, Task<TResult>> execute,
        Func<TParam, bool>? canExecute = null,
        TimeSpan? debounceInterval = null,
        TimeSpan? maxWait = null,
        TimeProvider? timeProvider = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
        if (maxWait.HasValue && !debounceInterval.HasValue)
            throw new ArgumentException("MaxWait requires a debounce interval.", nameof(maxWait));
        if (debounceInterval is { } interval)
            _debouncer = new Debouncer(interval, maxWait, timeProvider);
        _mode = ConcurrencyMode.LatestWins;
    }

    /// <summary>Whether an invocation has published a result, including a null result.</summary>
    public bool HasResult => Volatile.Read(ref _result) is not null;

    /// <summary>The latest published result. The previous result remains available while loading.</summary>
    public TResult? Result => Volatile.Read(ref _result) is { } result ? result.Value : default;

    public bool CanExecute(TParam parameter) => CanRunNow(_canExecute?.Invoke(parameter) ?? true);

    public async Task ExecuteAsync(TParam parameter, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested || !CanExecute(parameter))
            return;

        var version = await ReserveLatestExecutionAsync();
        if (_debouncer is not null)
        {
            var ticket = _debouncer.Schedule(cancellationToken, version);
            if (!await ticket.Ready || !_debouncer.IsCurrent(ticket) || !CanExecute(parameter))
                return;
        }

        TResult? value = default;
        CancellationToken resultToken = default;
        long? resultVersion = null;
        await RunTrackedAsync(null, async (token, generation) =>
        {
            value = await _execute(parameter, token);
            resultToken = token;
            resultVersion = generation;
        }, () =>
        {
            if (TryPublish(resultToken, resultVersion, () => Volatile.Write(ref _result, new ResultValue(value!))))
            {
                OnPropertyChanged(nameof(Result));
                OnPropertyChanged(nameof(HasResult));
            }
            return Task.CompletedTask;
        }, cancellationToken, version);
    }

    public override void Cancel()
    {
        _debouncer?.Cancel();
        base.Cancel();
    }

    protected override bool CanExecute(object? parameter)
        => CommandParameter.TryCast<TParam>(parameter, out var typed) && CanExecute(typed);

    protected override async void Execute(object? parameter)
    {
        if (CommandParameter.TryCast<TParam>(parameter, out var typed))
            await ExecuteAsync(typed);
    }

    protected override Task ExecuteUntypedAsync(object? parameter, CancellationToken cancellationToken)
        => ExecuteAsync(CommandParameter.Cast<TParam>(parameter), cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _debouncer?.Dispose();
        base.Dispose(disposing);
    }

    private sealed record ResultValue(TResult Value);
}
