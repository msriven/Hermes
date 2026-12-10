using BenchmarkDotNet.Attributes;
using System.Windows.Input;

namespace Hermes.Benchmarks;

/// <summary>
/// Cost of the throttle check (calls that are dropped) and of starting an async throttled command.
/// </summary>
[MemoryDiagnoser]
public class ThrottleBenchmarks
{
    private int _counter;
    private ICommand _syncDropped = null!;
    private ICommand _syncTrailing = null!;
    private ICommand _asyncDropped = null!;
    private ICommand _asyncTrailing = null!;

    [GlobalSetup]
    public void Setup()
    {
        // Very long interval: after the first call every call is dropped, so the numbers show the throttle check itself.
        var hour = TimeSpan.FromHours(1);
        _syncDropped = new ThrottledDelegateCommand(() => _counter++, hour).UseCommandManager(false);
        _syncTrailing = new ThrottledDelegateCommand(() => _counter++, hour, executeTrailing: true).UseCommandManager(false);
        _asyncDropped = new ThrottledAsyncDelegateCommand(() => Task.CompletedTask, hour).UseCommandManager(false);
        _asyncTrailing = new ThrottledAsyncDelegateCommand(() => Task.CompletedTask, hour, executeTrailing: true).UseCommandManager(false);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        ((IDisposable)_syncDropped).Dispose();
        ((IDisposable)_syncTrailing).Dispose();
        ((IDisposable)_asyncDropped).Dispose();
        ((IDisposable)_asyncTrailing).Dispose();
    }

    [Benchmark(Baseline = true)]
    public void Sync_Dropped() => _syncDropped.Execute(null);

    [Benchmark]
    public void Sync_DroppedWithTrailing() => _syncTrailing.Execute(null);

    [Benchmark]
    public void Async_Dropped() => _asyncDropped.Execute(null);

    [Benchmark]
    public void Async_DroppedWithTrailing() => _asyncTrailing.Execute(null);
}

[MemoryDiagnoser]
public class DebounceBurstBenchmarks
{
    private DebouncedAsyncDelegateCommand<int> _pending = null!;
    private DebouncedAsyncDelegateCommand<int> _timed = null!;

    [Params(8, 64)]
    public int BurstSize { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _pending = Create(TimeSpan.FromMinutes(1));
        _timed = Create(TimeSpan.FromMilliseconds(10));
    }

    private static DebouncedAsyncDelegateCommand<int> Create(TimeSpan interval)
        => new DebouncedAsyncDelegateCommand<int>(_ => Task.CompletedTask, interval).UseCommandManager(false);

    [Benchmark]
    public Task ReplacePendingBurst()
    {
        var tasks = ScheduleBurst(_pending);
        _pending.CancelPending();
        return Task.WhenAll(tasks);
    }

    [Benchmark]
    public Task DeliverLastAfterBurst() => Task.WhenAll(ScheduleBurst(_timed));

    private Task[] ScheduleBurst(DebouncedAsyncDelegateCommand<int> command)
    {
        var tasks = new Task[BurstSize];
        for (int i = 0; i < tasks.Length; i++)
            tasks[i] = command.ScheduleAsync(i);
        return tasks;
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _pending.Dispose();
        _timed.Dispose();
    }
}
