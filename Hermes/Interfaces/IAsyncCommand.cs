using System.Windows.Input;

namespace Hermes.Interfaces;

/// <summary>
/// Command that can be awaited and cancelled. Implemented by all Hermes async commands
/// so that composite commands can wait for their completion.
/// </summary>
public interface IAsyncCommand : ICommand
{
    /// <summary>Gets a value indicating whether at least one execution is in progress.</summary>
    bool IsExecuting { get; }

    /// <summary>Awaits execution, including scheduling for debounced or throttled commands.</summary>
    Task ExecuteAsync(object? parameter, CancellationToken cancellationToken = default);

    /// <summary>Cancels all running executions.</summary>
    void Cancel();
}
