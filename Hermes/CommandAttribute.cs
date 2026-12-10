namespace Hermes;

/*
    public partial class MainViewModel : ObservableObject        // class (or record) MUST be partial; nested types are supported
    {
        [Command]                                                // -> public DelegateCommand SaveCommand
        private void Save() { ... }

        [Command(CanExecute = nameof(CanDelete), ObservedProperties = new[] { nameof(SelectedItem) })]
        private void Delete(Item? item) { ... }                  // -> DelegateCommand<Item>
        private bool CanDelete(Item? item) => item != null;

        [Command]                                                // -> AsyncDelegateCommand LoadCommand ("Async" suffix is trimmed)
        private async Task LoadAsync(CancellationToken ct) { ... }

        [Command(Concurrency = ConcurrencyMode.CancelPrevious)]  // -> AsyncDelegateCommand<string> SearchCommand
        private Task SearchAsync(string query, CancellationToken ct) { ... }

        [Command(DebounceMs = 300, MaxWaitMs = 2000,             // -> DebouncedAsyncDelegateCommand<string> FindCommand
                 Concurrency = ConcurrencyMode.CancelPrevious, Name = "FindCommand")]
        private Task FindAsync(string query, CancellationToken ct) { ... }

        [Command(ThrottleMs = 100, ThrottleTrailing = true)]     // -> ThrottledDelegateCommand<double> ScrollCommand
        private void Scroll(double? offset) { ... }
    }

    Supported signatures:  void M() | void M(T p) | Task M() | Task M(CancellationToken) |
                           Task M(T p) | Task M(T p, CancellationToken)
    CanExecute: a bool property, a bool method (), or a bool method (T p).
    Sync commands with a non-nullable value-type parameter are not supported (use T? or an async command).
    DebounceMs and ThrottleMs are mutually exclusive; MaxWaitMs requires DebounceMs.

    Requires the Hermes.Generators analyzer:
    <ProjectReference Include="..\Hermes.Generators\Hermes.Generators.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
 */

/// <summary>
/// Marks a method for command generation by Hermes.Generators.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class CommandAttribute : Attribute
{
    /// <summary>Name of a bool property or method (in the same class) used as the CanExecute condition.</summary>
    public string? CanExecute { get; set; }

    /// <summary>Command property name. Default: method name without the "Async" suffix + "Command".</summary>
    public string? Name { get; set; }

    /// <summary>Properties whose changes re-query CanExecute (generates ObservesProperty(() => X)).</summary>
    public string[]? ObservedProperties { get; set; }

    /// <summary>Also generates Cancel{CommandName} for an async command.</summary>
    public bool IncludeCancelCommand { get; set; }

    /// <summary>Concurrency mode of generated async commands.</summary>
    public ConcurrencyMode Concurrency { get; set; } = ConcurrencyMode.DisableWhileRunning;

    /// <summary>Debounce interval in milliseconds (0 = off). Creates a (Async)DebouncedDelegateCommand.</summary>
    public int DebounceMs { get; set; }

    /// <summary>Debounce maxWait in milliseconds (0 = off). Requires <see cref="DebounceMs"/>.</summary>
    public int MaxWaitMs { get; set; }

    /// <summary>Throttle interval in milliseconds (0 = off). Creates a (Async)ThrottledDelegateCommand.</summary>
    public int ThrottleMs { get; set; }

    /// <summary>Execute the last dropped call at the end of the throttle interval. Requires <see cref="ThrottleMs"/>.</summary>
    public bool ThrottleTrailing { get; set; }
}
