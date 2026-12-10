namespace Hermes;

internal sealed class OrderedProgress<T>(Action<T> handler) : IProgress<T>
{
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private readonly Queue<T> _reports = new();
    private bool _drainScheduled;

    public void Report(T value)
    {
        if (_context is null)
        {
            handler(value);
            return;
        }

        lock (_reports)
        {
            _reports.Enqueue(value);
            if (_drainScheduled)
                return;

            _drainScheduled = true;
        }

        PostDrain();
    }

    private void PostDrain() => _context!.Post(static state => ((OrderedProgress<T>)state!).Drain(), this);

    private void Drain()
    {
        int remaining;
        lock (_reports)
            remaining = _reports.Count;

        try
        {
            // A context can dispatch separate posts concurrently. Keep one drain active per reporter.
            // Reports that arrive during this batch get their own turn on the context.
            while (remaining-- > 0)
            {
                T value;
                lock (_reports)
                    value = _reports.Dequeue();
                handler(value);
            }
        }
        finally
        {
            bool hasPending;
            lock (_reports)
                _drainScheduled = hasPending = _reports.Count > 0;

            if (hasPending)
                PostDrain();
        }
    }
}
