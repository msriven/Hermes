# Hermes

A command library for WPF/MVVM on .NET 10. Hermes provides synchronous and asynchronous commands, cancellation, retries, timeouts, progress reporting, debounce/throttle (sync and async), composite pipelines, undo/redo, window commands, event-to-command bindings, gesture bindings and a `[Command]` source generator.

- License: MIT
- Platform: Windows, WPF
- Target framework: `net10.0-windows`
- Русская версия: [README.ru.md](README.ru.md)

XAML examples use these namespaces:

```xml
xmlns:hermes="clr-namespace:Hermes;assembly=Hermes"
xmlns:behaviors="clr-namespace:Hermes.Behaviors;assembly=Hermes"
```

## Contents

1. [Installation and solution layout](#1-installation-and-solution-layout)
2. [Quick start](#2-quick-start)
3. [Which command to choose](#3-which-command-to-choose)
4. [Features shared by all commands](#4-features-shared-by-all-commands)
5. [Synchronous commands](#5-synchronous-commands)
6. [Asynchronous commands](#6-asynchronous-commands)
7. [Progress commands](#7-progress-commands)
8. [Debounce and throttle](#8-debounce-and-throttle)
9. [Composite commands and pipelines](#9-composite-commands-and-pipelines)
10. [Undo and redo](#10-undo-and-redo)
11. [Window commands](#11-window-commands)
12. [EventBinding and GestureBinding](#12-eventbinding-and-gesturebinding)
13. [`[Command]` source generator](#13-command-source-generator)
14. [Complete example](#14-complete-example)
15. [Architecture](#15-architecture)
16. [Tests and benchmarks](#16-tests-and-benchmarks)
17. [Behavior changes and compatibility](#17-behavior-changes-and-compatibility)
18. [Limitations and recommendations](#18-limitations-and-recommendations)

---

## 1. Installation and solution layout

| Project | Purpose |
|---|---|
| `Hermes` | The WPF command library |
| `Hermes.Generators` | The `[Command]` source generator (`netstandard2.0`) |
| `Hermes.Tests` | xUnit tests (also covers the generator) |
| `Hermes.Benchmarks` | BenchmarkDotNet benchmarks |

Reference the projects inside the repository:

```xml
<ItemGroup>
    <ProjectReference Include="..\Hermes\Hermes.csproj" />

    <!-- [Command] source generator (inside this repository) -->
    <ProjectReference Include="..\Hermes.Generators\Hermes.Generators.csproj"
                      OutputItemType="Analyzer"
                      ReferenceOutputAssembly="false" />
</ItemGroup>
```

Or use the NuGet package (it ships the generator inside `analyzers/dotnet/cs`):

```xml
<ItemGroup>
    <!-- The package already contains the [Command] source generator -->
    <PackageReference Include="Hermes.Commands" Version="1.0.0" />
</ItemGroup>
```

Build, test, pack:

```bash
dotnet build
dotnet test
dotnet pack -c Release
```

The library is packed with SourceLink metadata and a `snupkg` symbol package.

---

## 2. Quick start

```csharp
public sealed class EditorViewModel : INotifyPropertyChanged, IDisposable
{
    private bool _canSave;

    public bool CanSave
    {
        get => _canSave;
        set
        {
            if (_canSave == value) return;
            _canSave = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanSave)));
        }
    }

    public DelegateCommand SaveCommand { get; }
    public AsyncDelegateCommand LoadCommand { get; }

    public EditorViewModel()
    {
        SaveCommand = DelegateCommand.Create(Save)
            .When(() => CanSave)
            .ObservesProperty(() => CanSave)
            .CatchExceptions(ShowError);

        LoadCommand = new AsyncDelegateCommand(LoadAsync)
            .WithTimeout(TimeSpan.FromSeconds(15))
            .WithRetry(2, TimeSpan.FromSeconds(1))
            .CatchExceptions(ShowError);
    }

    private void Save() { /* save */ }

    private async Task LoadAsync(CancellationToken ct) => await Task.Delay(500, ct);

    private void ShowError(Exception ex) { /* show the error */ }

    public void Dispose()
    {
        SaveCommand.Dispose();
        LoadCommand.Dispose();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
```

```xml
<StackPanel>
    <Button Content="Save" Command="{Binding SaveCommand}" />
    <Button Content="Load" Command="{Binding LoadCommand}" />
    <Button Content="Cancel" Command="{Binding LoadCommand.CancelCommand}" />
</StackPanel>
```

---

## 3. Which command to choose

| Scenario | Class | Highlights |
|---|---|---|
| Ordinary button or menu command | `DelegateCommand`, `DelegateCommand<T>` | Synchronous `ICommand` with a fluent pipeline |
| Long operation | `AsyncDelegateCommand`, `AsyncDelegateCommand<T>` | Cancellation, timeout, retry, concurrency modes, `IsExecuting` |
| Long operation with a progress bar | `AsyncProgressCommand<TProgress>` | `IProgress<T>`, bindable `Progress`, `ProgressChanged` |
| Filter/search while typing (sync) | `DebouncedDelegateCommand` | Last call wins after a pause; optional `maxWait` |
| Search while typing (async) | `DebouncedAsyncDelegateCommand<T>` | Debounce + all async features |
| Frequent events (scroll, resize, mouse move) | `ThrottledDelegateCommand` | Leading call; optional trailing call |
| Frequent events that start async work | `ThrottledAsyncDelegateCommand` | Async throttle, optional trailing call |
| Several independent sync commands | `CompositeCommand` | Runs every available child |
| Ordered synchronous workflow | `SequentialCompositeCommand` | Stop or continue on failure |
| Ordered workflow with async steps | `AsyncSequentialCommand` | Awaits every step |
| Parallel async steps | `AsyncParallelCommand` | `Task.WhenAll`, concurrency cap |
| Undo of one operation | `UndoableCommand` | Last execution only |
| Undo/redo history | `UndoRedoManager` | Groups, capacity, bindable Undo/Redo |
| Window buttons in XAML | `WindowCommands` | Window is resolved automatically |
| Event → command without code-behind | `EventBinding` | CLR/routed events, filters, converters, context |
| Keyboard/mouse gesture → command | `GestureBinding` | `"Ctrl+S"`, `"LeftDoubleClick"` |
| Less ViewModel boilerplate | `[Command]` | Generated command properties |

---

## 4. Features shared by all commands

Every command derives from `DelegateCommandBase`, which implements `ICommand`, `IActiveAware` (`IsActive`, `IsActiveChanged`), `INotifyPropertyChanged` and `IDisposable`.

### 4.1 Shared fluent methods

These are extension methods and return the concrete command type, so command-specific methods stay available in the chain.

| Method | Purpose |
|---|---|
| `ObservesProperty(() => Prop)` | Re-query `CanExecute` when a property changes (chains like `A.B.C` and captured variables are supported) |
| `ObservesCollection(collection)` | Re-query `CanExecute` when an `INotifyCollectionChanged` changes |
| `UseCommandManager(bool)` | Enable/disable `CommandManager.RequerySuggested` integration |
| `CatchExceptions(Action<Exception>)` | Local exception handler |
| `WithLogging(Action<string>)` | Execution logging |
| `WithDelay(TimeSpan)` | Delay before an `ICommand`-triggered execution |

```csharp
SaveCommand = DelegateCommand.Create(Save)
    .UseCommandManager(false)
    .WithLogging(message => _logger.LogInformation(message))
    .WithDelay(TimeSpan.FromMilliseconds(100))
    .CatchExceptions(ShowError)
    .ObservesProperty(() => CanSave)
    .ObservesCollection(Items);
```

### 4.2 Global exception handler

It is used when a command has no own `CatchExceptions` handler. Order: local handler → `GlobalExceptionHandler` → the exception is re-thrown.

```csharp
// App.xaml.cs
DelegateCommandBase.GlobalExceptionHandler = ex =>
{
    _logger.LogError(ex, "Unhandled command error");
    MessageBox.Show(ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
};
```

### 4.3 `UseCommandManager`

By default Hermes integrates with `CommandManager.RequerySuggested`. With `false` only explicit Hermes notifications are used, which is more predictable. Configure it before WPF subscribes to `CanExecuteChanged`; afterwards changing the mode throws `InvalidOperationException`.

```csharp
SaveCommand = new DelegateCommand(Save)
    .UseCommandManager(false)   // before the command is bound in XAML
    .ObservesProperty(() => CanSave);
```

### 4.4 `IsActive`

Used by composite commands with `RespectIsActive = true`.

```csharp
EditorTab.SaveCommand.IsActive = true;
SettingsTab.SaveCommand.IsActive = false;
```

### 4.5 Disposal

`Dispose()` unsubscribes from observed properties and collections and cancels timers and running operations.

```csharp
public void Dispose()
{
    SaveCommand.Dispose();
    SearchCommand.Dispose();
    RefreshAllCommand.Dispose();
}
```

---

## 5. Synchronous commands

### 5.1 Minimal command

```csharp
public DelegateCommand SaveCommand { get; }

public EditorViewModel()
{
    SaveCommand = new DelegateCommand(Save);
}

private void Save() => _repository.Save(Document);
```

```xml
<Button Content="Save" Command="{Binding SaveCommand}" />
```

### 5.2 `CanExecute`

The button is disabled while `CanSave` is false. `ObservesProperty` removes the need for manual `RaiseCanExecuteChanged()` calls.

```csharp
SaveCommand = new DelegateCommand(
        executeMethod: Save,
        canExecuteMethod: () => CanSave)
    .ObservesProperty(() => CanSave);
```

### 5.3 `ObservesCanExecute`

Shorthand: uses the property as the condition and observes it.

```csharp
SaveCommand = new DelegateCommand(Save)
    .ObservesCanExecute(() => CanSave);
```

### 5.4 Command with a parameter

```csharp
public DelegateCommand<Customer> SelectCustomerCommand { get; }

SelectCustomerCommand = new DelegateCommand<Customer>(
    customer => SelectedCustomer = customer,
    customer => customer is not null);
```

```xml
<Button Content="Select"
        Command="{Binding SelectCustomerCommand}"
        CommandParameter="{Binding}" />
```

### 5.5 Value-type parameter

For the synchronous `DelegateCommand<T>` use a nullable type, because WPF may call `CanExecute(null)` during initialization.

```csharp
public DelegateCommand<int?> SelectTabCommand { get; }

SelectTabCommand = new DelegateCommand<int?>(
    tab => { if (tab is not null) SelectedTabIndex = tab.Value; },
    tab => tab is >= 0);
```

```xml
<Button Content="Tab 2" Command="{Binding SelectTabCommand}" CommandParameter="2" />
```

### 5.6 Hooks, error handling, logging

On success the order is: logging → `BeforeExecute` → action → `AfterExecute`. When the action throws, `AfterExecute` is skipped and the exception goes to `CatchExceptions`.

```csharp
SaveCommand = DelegateCommand.Create(Save)
    .When(() => CanSave)
    .BeforeExecute(() => { IsBusy = true; StatusText = "Saving..."; })
    .AfterExecute(() => { IsBusy = false; StatusText = "Saved"; })
    .CatchExceptions(ex =>
    {
        IsBusy = false;
        StatusText = ex.Message;
        _logger.LogError(ex, "Save failed");
    })
    .WithLogging(message => _logger.LogInformation(message))
    .ObservesProperty(() => CanSave);
```

### 5.7 Manual execution

The public `Execute()` runs the full pipeline (hooks, logging, error handling). `WithDelay` is ignored for direct calls.

```csharp
if (SaveCommand.CanExecute())
    SaveCommand.Execute();
```

### 5.8 Delay

For "run only after the user stops typing" use debounce instead.

```csharp
RefreshCommand = DelegateCommand.Create(Refresh)
    .WithDelay(TimeSpan.FromMilliseconds(250))
    .CatchExceptions(ShowError);
```

### 5.9 Nested properties

When `Document` is replaced Hermes re-subscribes to the new object. Every object in the chain must implement `INotifyPropertyChanged`.

```csharp
SaveCommand = new DelegateCommand(Save)
    .When(() => Document is { IsValid: true })
    .ObservesProperty(() => Document.IsValid);
```

### 5.10 Collections

```csharp
public ObservableCollection<OrderLine> Items { get; } = [];

ClearCommand = new DelegateCommand(() => Items.Clear(), () => Items.Count > 0)
    .ObservesCollection(Items);
```

---

## 6. Asynchronous commands

All async commands derive from `AsyncCommandBase` and implement `IAsyncCommand` (`IsExecuting`, `ExecuteAsync(object?, CancellationToken)`, `Cancel()`).

### 6.1 Minimal async command

When invoked from XAML the command starts itself; from code, await it.

```csharp
public AsyncDelegateCommand LoadCommand { get; }

LoadCommand = new AsyncDelegateCommand(LoadAsync);

private async Task LoadAsync()
{
    var items = await _api.GetItemsAsync();
    Items = new ObservableCollection<Item>(items);
}

// From code:
await LoadCommand.ExecuteAsync();
```

### 6.2 `CancellationToken`, `Cancel`, `CancelCommand`

Cancellation is not an error and does not reach `CatchExceptions`.

```csharp
LoadCommand = new AsyncDelegateCommand(async ct =>
{
    using var response = await _httpClient.GetAsync("api/orders", ct);
    response.EnsureSuccessStatusCode();
    Orders = await response.Content.ReadFromJsonAsync<List<Order>>(cancellationToken: ct) ?? [];
});

LoadCommand.Cancel();
```

`CancelCommand` is enabled while the command is executing:

```xml
<Button Content="Cancel" Command="{Binding LoadCommand.CancelCommand}" />
```

### 6.3 External cancellation token

```csharp
using var pageLifetime = new CancellationTokenSource();
await LoadCommand.ExecuteAsync(pageLifetime.Token);

pageLifetime.Cancel();   // e.g. when the view is closed
```

### 6.4 `IsExecuting`, `RunningCount`, loading indicator

`IsExecuting` and `RunningCount` are bindable. `WithLoadingIndicator` calls the delegate with `true` at the start and `false` when all executions have finished.

```xml
<ProgressBar IsIndeterminate="True"
             Visibility="{Binding LoadCommand.IsExecuting,
                                  Converter={StaticResource BooleanToVisibilityConverter}}" />
<TextBlock Text="{Binding LoadCommand.RunningCount}" />
```

```csharp
LoadCommand = new AsyncDelegateCommand(LoadAsync)
    .WithLoadingIndicator(isLoading => IsBusy = isLoading);
```

### 6.5 Parameter

Value types are supported: `CanExecute(null)` returns `false` instead of throwing.

```csharp
public AsyncDelegateCommand<string> SearchCommand { get; }

SearchCommand = new AsyncDelegateCommand<string>(
    async (query, ct) => Results = await _searchService.SearchAsync(query, ct),
    query => !string.IsNullOrWhiteSpace(query));

// From code:
await SearchCommand.ExecuteAsync("WPF");
```

```xml
<Button Content="Search"
        Command="{Binding SearchCommand}"
        CommandParameter="{Binding SearchText}" />
```

### 6.6 Async hooks

`BeforeExecuteAsync`/`AfterExecuteAsync` are explicit names for `BeforeExecute(Func<Task>)`/`AfterExecute(Func<Task>)`.

```csharp
SaveCommand = new AsyncDelegateCommand(SaveAsync)
    .BeforeExecuteAsync(async () => { IsBusy = true; await _telemetry.TrackAsync("save_started"); })
    .AfterExecuteAsync(async () => { IsBusy = false; await _telemetry.TrackAsync("save_finished"); });
```

### 6.7 Error handling

`CatchExceptionsAsync` has priority over `CatchExceptions`.

```csharp
LoadCommand = new AsyncDelegateCommand(LoadAsync)
    .CatchExceptions(ex => StatusText = ex.Message);

LoadCommand = new AsyncDelegateCommand(LoadAsync)
    .CatchExceptionsAsync(async ex =>
    {
        _logger.LogError(ex, "Load failed");
        await _dialogService.ShowErrorAsync(ex.Message);
    });
```

### 6.8 Timeout

At the deadline Hermes requests cancellation and reports `TimeoutException` when the attempt ends. A delegate that ignores the token keeps the command running until it finishes. Pass the token to I/O operations for prompt cancellation.

```csharp
LoadCommand = new AsyncDelegateCommand(ct => _api.LoadAsync(ct))
    .WithTimeout(TimeSpan.FromSeconds(15))
    .CatchExceptions(ex =>
        StatusText = ex is TimeoutException ? "The server did not respond in 15 seconds" : ex.Message);
```

### 6.9 Retry

`retryCount: 3` means up to four attempts in total (the first one plus three retries). Cancellation is never retried.

```csharp
LoadCommand = new AsyncDelegateCommand(ct => _api.LoadAsync(ct))
    .WithRetry(
        retryCount: 3,
        delay: TimeSpan.FromSeconds(1),
        shouldRetry: ex => ex is HttpRequestException)
    .CatchExceptions(ShowError);
```

### 6.10 Concurrency modes

| Mode | Behavior when invoked while running | Typical use |
|---|---|---|
| `DisableWhileRunning` (default) | `CanExecute` is false, repeated calls are ignored | Save, payment, load |
| `CancelPrevious` | Cancels the running execution when the next one starts | Immediate restart |
| `LatestWins` | Immediately supersedes the previous invocation, including before debounce | Search while typing |
| `Queue` | Calls are queued and run one by one | Serial synchronization |
| `Parallel` | Every call runs independently | Independent refreshes |

```csharp
SearchCommand = new AsyncDelegateCommand<string>((q, ct) => _search.SearchAsync(q, ct))
    .WithConcurrency(ConcurrencyMode.CancelPrevious);

SyncCommand = new AsyncDelegateCommand(ct => _sync.SyncAsync(ct))
    .WithConcurrency(ConcurrencyMode.Queue);

RefreshCommand = new AsyncDelegateCommand(ct => RefreshAsync(ct))
    .WithConcurrency(ConcurrencyMode.Parallel);
```

In `Parallel` mode protect shared ViewModel state from concurrent changes.

### 6.11 Logging and delay

```csharp
LoadCommand = new AsyncDelegateCommand(LoadAsync)
    .WithLogging(message => _logger.LogInformation(message))
    .WithDelay(TimeSpan.FromMilliseconds(200));
```

### 6.12 Awaiting debounce and throttle

For timed async commands, `ScheduleAsync` awaits scheduling and the selected execution. A replaced, dropped, or cancelled pending call completes without invoking the delegate. WPF's `ICommand.Execute` and the composite entry point `IAsyncCommand.ExecuteAsync` also apply the timing policy. The concrete `ExecuteAsync` method still runs immediately.

### 6.13 Publishing the latest result

`AsyncResultCommand<TParam, TResult>` exposes bindable `Result` and `HasResult` properties. It defaults to `LatestWins` and keeps the last published result while loading. Superseded invocations cannot publish a result even if the delegate ignores cancellation. `AsyncProgressCommand` also drops stale reports in this mode. Check the cancellation token before changing view-model state inside a delegate.

```csharp
SearchCommand = new AsyncResultCommand<string, IReadOnlyList<Order>>(
    (query, token) => api.SearchAsync(query, token),
    debounceInterval: TimeSpan.FromMilliseconds(300));
```

---

## 7. Progress commands

`AsyncProgressCommand<TProgress>` and `AsyncProgressCommand<TParam, TProgress>` pass an `IProgress<TProgress>` to the action. Reports are delivered to the `SynchronizationContext` captured when the execution starts (normally the UI thread), in order. `Progress` is bindable and is reset to `default` at the start of every execution; `ProgressChanged` is raised for each report. With `Queue`/`Parallel` all runs share `Progress`. All shared and async fluent methods (`WithLoadingIndicator`, `WithTimeout`, `WithRetry`, `WithConcurrency`, `CatchExceptions`, ...) are available; the class also offers `When`, `ObservesCanExecute` and `Create`.

### 7.1 Numeric progress

```csharp
public AsyncProgressCommand<double> ImportCommand { get; }

ImportCommand = new AsyncProgressCommand<double>(async (progress, ct) =>
    {
        const int total = 100;
        for (int current = 0; current <= total; current++)
        {
            ct.ThrowIfCancellationRequested();
            await ImportOneRecordAsync(current, ct);
            progress.Report(current * 100.0 / total);
        }
    })
    .WithLoadingIndicator(isBusy => IsBusy = isBusy);

ImportCommand.ProgressChanged += (_, percent) => StatusText = $"Import: {percent:0}%";
```

```xml
<ProgressBar Minimum="0" Maximum="100" Value="{Binding ImportCommand.Progress, Mode=OneWay}" />
<Button Content="Import" Command="{Binding ImportCommand}" />
<Button Content="Cancel" Command="{Binding ImportCommand.CancelCommand}" />
```

### 7.2 Structured progress

```csharp
public sealed record ImportProgress(int Current, int Total, string FileName);

ImportCommand = new AsyncProgressCommand<ImportProgress>(async (progress, ct) =>
{
    var files = Directory.GetFiles(SourceDirectory);
    for (int i = 0; i < files.Length; i++)
    {
        ct.ThrowIfCancellationRequested();
        await ImportFileAsync(files[i], ct);
        progress.Report(new ImportProgress(i + 1, files.Length, Path.GetFileName(files[i])));
    }
});
```

```xml
<TextBlock Text="{Binding ImportCommand.Progress.FileName}" />
```

### 7.3 Parameter and progress

```csharp
public AsyncProgressCommand<string, double> UploadCommand { get; }

UploadCommand = new AsyncProgressCommand<string, double>(
    (filePath, progress, ct) => _uploadService.UploadAsync(filePath, progress, ct),
    filePath => File.Exists(filePath));
```

```xml
<Button Content="Upload"
        Command="{Binding UploadCommand}"
        CommandParameter="{Binding SelectedFilePath}" />
<ProgressBar Minimum="0" Maximum="100" Value="{Binding UploadCommand.Progress, Mode=OneWay}" />
```

---

## 8. Debounce and throttle

### 8.1 Synchronous debounce

Every call cancels the previous pending call; after the pause only the last call runs. `CanExecute` is re-checked right before execution.

```csharp
public DebouncedDelegateCommand<string> FilterCommand { get; }

FilterCommand = new DebouncedDelegateCommand<string>(
    query => ApplyFilter(query),
    debounceInterval: TimeSpan.FromMilliseconds(300));
```

```xml
<TextBox Text="{Binding FilterText, UpdateSourceTrigger=PropertyChanged}"
         behaviors:EventBinding.EventName="TextChanged"
         behaviors:EventBinding.Command="{Binding FilterCommand}"
         behaviors:EventBinding.CommandParameter="{Binding Text, RelativeSource={RelativeSource Self}}" />
```

### 8.2 `maxWait` and `CancelPending`

With continuous calls the command still runs at least once per `maxWait`.

```csharp
FilterCommand = new DebouncedDelegateCommand<string>(
    ApplyFilter,
    debounceInterval: TimeSpan.FromMilliseconds(300),
    maxWait: TimeSpan.FromSeconds(2));

FilterCommand.CancelPending();
```

### 8.3 Asynchronous debounce

`DebouncedAsyncDelegateCommand` derives from `AsyncDelegateCommand`, so every async feature works. Combine it with `ConcurrencyMode.LatestWins` for search-as-you-type; with the default mode a call is skipped while the previous run is still executing.

```csharp
public DebouncedAsyncDelegateCommand<string> SearchCommand { get; }

SearchCommand = new DebouncedAsyncDelegateCommand<string>(
        async (query, ct) =>
        {
            Results = string.IsNullOrWhiteSpace(query)
                ? []
                : await _searchService.SearchAsync(query, ct);
        },
        debounceInterval: TimeSpan.FromMilliseconds(300),
        maxWait: TimeSpan.FromSeconds(2))
    .WithConcurrency(ConcurrencyMode.CancelPrevious);

// With CanExecute
SearchCommand = new DebouncedAsyncDelegateCommand<string>(
    (q, ct) => _searchService.SearchAsync(q, ct),
    q => !string.IsNullOrWhiteSpace(q),
    TimeSpan.FromMilliseconds(300));
```

### 8.4 Throttle

The first call runs immediately; calls inside the interval are dropped. With `executeTrailing: true` the last dropped call runs at the end of the interval (on the captured synchronization context).

```csharp
public ThrottledDelegateCommand<double> ScrollCommand { get; }

ScrollCommand = new ThrottledDelegateCommand<double>(
    offset => UpdateViewport(offset),
    throttleInterval: TimeSpan.FromMilliseconds(100));

// With the trailing call
ScrollCommand = new ThrottledDelegateCommand<double>(
    offset => UpdateViewport(offset),
    throttleInterval: TimeSpan.FromMilliseconds(100),
    executeTrailing: true);
```

### 8.5 Asynchronous throttle

`ThrottledAsyncDelegateCommand` starts the async action at most once per interval. `CanExecute` (including the concurrency rule) is checked when a call actually starts. All async features are inherited.

```csharp
// At most one synchronization per second; extra calls are dropped
SyncCommand = new ThrottledAsyncDelegateCommand(
    async ct => await _service.SyncAsync(ct),
    TimeSpan.FromSeconds(1));

// Typed, the last dropped call runs when the interval ends
SaveDraftCommand = new ThrottledAsyncDelegateCommand<string>(
    async (text, ct) => await _drafts.SaveAsync(text, ct),
    TimeSpan.FromSeconds(2),
    executeTrailing: true);

// With CanExecute
SyncCommand = new ThrottledAsyncDelegateCommand(
    ct => _service.SyncAsync(ct),
    () => IsOnline,
    TimeSpan.FromSeconds(1));
```

---

## 9. Composite commands and pipelines

### 9.1 `CompositeCommand`

| `CanExecuteMode` | Behavior |
|---|---|
| `Any` | Available when any child is available |
| `All` | Available only when every child is available |

Every available child runs. A failing child does not stop the others: errors go to `CatchExceptions` (or the global handler); without a handler the exception is thrown after all children were attempted (`AggregateException` for several errors). The old constructor `new CompositeCommand(monitorCommandActivity: bool)` remains (`false` = `Any`, `true` = `All`).

```csharp
SaveAllCommand = new CompositeCommand(CanExecuteMode.Any)
    .CatchExceptions(ex => _logger.LogError(ex, "Save all failed"));

SaveAllCommand.RegisterCommand(SaveSettingsCommand);
SaveAllCommand.RegisterCommand(SaveDocumentCommand);
SaveAllCommand.RegisterCommand(SaveLayoutCommand);

SaveAllCommand.UnregisterCommand(SaveLayoutCommand);
var snapshot = SaveAllCommand.RegisteredCommands;
```

### 9.2 `RespectIsActive`

Children implementing `IActiveAware` with `IsActive == false` are ignored.

```csharp
GlobalSaveCommand = new CompositeCommand(CanExecuteMode.Any) { RespectIsActive = true };

GlobalSaveCommand.RegisterCommand(EditorTab.SaveCommand);
GlobalSaveCommand.RegisterCommand(SettingsTab.SaveCommand);
```

### 9.3 `SequentialCompositeCommand`

| `stopOnFailure` | `CanExecute` | Unavailable or failing step |
|---|---|---|
| `true` | All children must be available | The pipeline stops |
| `false` | Any available child is enough | The step is skipped and the pipeline continues |

Exceptions are never lost: without `OnError`, `CatchExceptions` or `GlobalExceptionHandler` they are thrown (immediately when stopping, aggregated otherwise). Children run synchronously; use `AsyncSequentialCommand` for async steps.

```csharp
PublishCommand = new SequentialCompositeCommand(stopOnFailure: true)
    .OnError((failed, ex) =>
    {
        _logger.LogError(ex, "Step {Command} failed", failed.GetType().Name);
        StatusText = ex.Message;
    });

PublishCommand.RegisterCommand(ValidateCommand);
PublishCommand.RegisterCommand(BuildPackageCommand);
PublishCommand.RegisterCommand(SignPackageCommand);
```

### 9.4 `AsyncSequentialCommand`

Awaits every `IAsyncCommand` before the next step; ordinary `ICommand`s run synchronously. Timeout, retry, concurrency modes and `CancelCommand` are available.

```csharp
PublishCommand = new AsyncSequentialCommand(stopOnFailure: true)
    .WithTimeout(TimeSpan.FromMinutes(5))
    .WithLoadingIndicator(isBusy => IsPublishing = isBusy)
    .OnError((command, ex) => PublishError = ex.Message);

PublishCommand.RegisterCommand(ValidateAsyncCommand);
PublishCommand.RegisterCommand(BuildAsyncCommand);
PublishCommand.RegisterCommand(UploadAsyncCommand);

await PublishCommand.ExecuteAsync();
PublishCommand.Cancel();
```

### 9.5 `AsyncParallelCommand`

`maxDegreeOfParallelism <= 0` means no limit. Errors of several children are collected into an `AggregateException` unless the parent has a handler.

```csharp
RefreshAllCommand = new AsyncParallelCommand(
    mode: CanExecuteMode.Any,
    maxDegreeOfParallelism: 3);

RefreshAllCommand.RegisterCommand(LoadUsersCommand);
RefreshAllCommand.RegisterCommand(LoadOrdersCommand);
RefreshAllCommand.RegisterCommand(LoadProductsCommand);

await RefreshAllCommand.ExecuteAsync();
```

---

## 10. Undo and redo

### 10.1 Single undoable command

Without a manager only the last execution is remembered. `UndoableCommand<T>` stores the last parameter (structures are allowed). API: `HasExecuted`, `CanUndo()`, `Undo()`, `When`, `WhenUndo`, `WithUndoManager`.

```csharp
AddItemCommand = new UndoableCommand(
    executeMethod: () => Items.Add(item),
    undoMethod: () => Items.Remove(item));

AddItemCommand.Undo();

DeleteCustomerCommand = new UndoableCommand<Customer>(
    executeMethod: customer => Customers.Remove(customer),
    undoMethod: customer => Customers.Add(customer),
    canExecuteMethod: customer => customer is not null);
```

### 10.2 `UndoRedoManager`

`Capacity` limits the number of undo steps (oldest are dropped). A new operation clears the redo stack. Bindable state: `CanUndo`, `CanRedo`, `UndoCount`, `RedoCount`, `UndoDescription`, `RedoDescription`; `HistoryChanged` is raised on every change. The manager is not thread-safe: use it from the UI thread.

```csharp
public UndoRedoManager History { get; } = new(capacity: 100);

AddItemCommand = new UndoableCommand(
        () => Items.Add(NewItem),
        () => Items.Remove(NewItem))
    .WithUndoManager(History);

History.Execute(new DelegateOperation(
    execute: () => Settings.Theme = "Dark",
    undo: () => Settings.Theme = "Light",
    description: "Change theme"));

History.Undo();
History.Redo();
History.Clear();
History.Record(alreadyPerformedOperation);
```

```xml
<Button Content="Undo" Command="{Binding History.UndoCommand}" />
<Button Content="Redo" Command="{Binding History.RedoCommand}" />
<TextBlock Text="{Binding History.UndoDescription}" />
```

### 10.3 Groups

Groups can be nested and are recorded as one step.

```csharp
using (History.BeginGroup("Move and rename"))
{
    History.Execute(new DelegateOperation(() => Shape.X = 200, () => Shape.X = 20, "Move"));
    History.Execute(new DelegateOperation(() => Shape.Name = "Logo", () => Shape.Name = "Rectangle", "Rename"));
}

History.Undo();   // reverts both operations (in reverse order)
```

### 10.4 Custom operations

```csharp
public sealed class MoveOperation : IUndoableOperation
{
    public string? Description => "Move";
    public void Execute() { /* ... */ }
    public void Undo() { /* ... */ }
}
```

### 10.5 Recovering from a failed group replay

When a grouped undo or redo fails, Hermes compensates completed steps in reverse order. A successful compensation leaves the same history entry available for retry. Each step must leave its own state consistent if it throws. If compensation fails, `UndoRecoveryException` contains both the replay and compensation errors, and `IsRecoveryRequired` blocks use of the history. Restore application state and call `Clear()`.

---

## 11. Window commands

The target window is resolved automatically, `CommandParameter` is optional: 1) the parameter is a `Window`; 2) the parameter is a `DependencyObject` (`Window.GetWindow`); 3) the active window; 4) `Application.Current.MainWindow`. `WindowCommands.ResolveWindow(object?)` is public.

| Command | Action |
|---|---|
| `Close`, `CloseWithConfirmation` | Close, close after confirmation |
| `Minimize`, `Maximize`, `Restore`, `ToggleMaximize` | Window state |
| `Hide`, `Show`, `Activate` | Visibility and activation |
| `ToggleTopmost` | Toggle `Topmost` |
| `DragMove` | Drag the window (left button must be pressed) |
| `AcceptDialog`, `CancelDialog` | `DialogResult = true` / `false` |
| `CloseWithResult(bool?)` | Factory method for a command with any result (`true`/`false`/`null`) |

```xml
<Button Content="Close" Command="{x:Static hermes:WindowCommands.Close}" />
<Button Content="Minimize" Command="{x:Static hermes:WindowCommands.Minimize}" />
<Button Content="Maximize" Command="{x:Static hermes:WindowCommands.Maximize}" />
<Button Content="Restore" Command="{x:Static hermes:WindowCommands.Restore}" />
<Button Content="Hide" Command="{x:Static hermes:WindowCommands.Hide}" />
<Button Content="Show" Command="{x:Static hermes:WindowCommands.Show}" />
<Button Content="Activate" Command="{x:Static hermes:WindowCommands.Activate}" />
<ToggleButton Content="Topmost" Command="{x:Static hermes:WindowCommands.ToggleTopmost}" />
```

Explicit target window:

```xml
<Button Content="Close"
        Command="{x:Static hermes:WindowCommands.Close}"
        CommandParameter="{Binding RelativeSource={RelativeSource AncestorType=Window}}" />
```

Keyboard:

```xml
<Window.InputBindings>
    <KeyBinding Key="Escape" Command="{x:Static hermes:WindowCommands.Close}" />
    <KeyBinding Key="F11" Command="{x:Static hermes:WindowCommands.ToggleMaximize}" />
</Window.InputBindings>
```

Close confirmation:

```csharp
WindowCommands.CloseConfirmationTitle = "Unsaved changes";
WindowCommands.CloseConfirmationMessage = "Close without saving?";
```

```xml
<Button Content="Close" Command="{x:Static hermes:WindowCommands.CloseWithConfirmation}" />
```

Custom title bar:

```xml
<Border Height="36" Background="#252525"
        behaviors:EventBinding.EventName="MouseLeftButtonDown"
        behaviors:EventBinding.Command="{x:Static hermes:WindowCommands.DragMove}"
        behaviors:EventBinding.CommandParameter="{Binding RelativeSource={RelativeSource Self}}">
    <TextBlock Margin="12,0" VerticalAlignment="Center" Text="My application" />
</Border>
```

Dialog buttons and results (a window not shown with `ShowDialog()` is simply closed):

```xml
<Button Content="OK" Command="{x:Static hermes:WindowCommands.AcceptDialog}" IsDefault="True" />
<Button Content="Cancel" Command="{x:Static hermes:WindowCommands.CancelDialog}" IsCancel="True" />
```

```csharp
public ICommand ConfirmCommand { get; } = WindowCommands.CloseWithResult(true);
public ICommand RejectCommand { get; } = WindowCommands.CloseWithResult(false);
public ICommand CloseCommand { get; } = WindowCommands.CloseWithResult(null);
```

---

## 12. EventBinding and GestureBinding

### 12.1 EventBinding properties

`EventBinding` binds a CLR event, or a routed event by name, to an `ICommand`. Command, parameter, filter and options are read when the event fires, so they can change or be bound later without re-subscribing.

| Property | Purpose |
|---|---|
| `EventName` | CLR event name, or routed event name (`"Click"`, `"ButtonBase.Click"`) |
| `Command` | Command to invoke |
| `CommandParameter` | Ordinary command parameter |
| `PassEventArgs` | Pass the `EventArgs` |
| `PassSender` | Pass the event sender |
| `PassContext` | Pass `EventContext(Sender, EventArgs, Parameter)` |
| `EventArgsConverter` | `IValueConverter`: `value` = `EventArgs`, `parameter` = `CommandParameter` |
| `Filter` | `IEventFilter.ShouldExecute(sender, args)` decides whether to invoke |
| `Key`, `Modifiers` | Run only for a key (and exact modifiers) of a `KeyEventArgs` |
| `MarkHandled` | Set `RoutedEventArgs.Handled = true` after execution |
| `HandledEventsToo` | Receive routed events already marked handled |

Parameter priority: `EventArgsConverter` → `PassContext` → `PassEventArgs` → `PassSender` → `CommandParameter`.

### 12.2 Examples

```xml
<TextBox behaviors:EventBinding.EventName="TextChanged"
         behaviors:EventBinding.Command="{Binding SearchCommand}" />

<Button Content="Edit"
        behaviors:EventBinding.EventName="MouseDoubleClick"
        behaviors:EventBinding.Command="{Binding EditCommand}"
        behaviors:EventBinding.CommandParameter="{Binding SelectedItem}" />
```

```xml
<!-- EventArgs -->
<ListView behaviors:EventBinding.EventName="SelectionChanged"
          behaviors:EventBinding.Command="{Binding SelectionChangedCommand}"
          behaviors:EventBinding.PassEventArgs="True" />

<!-- Sender -->
<Button Content="Click"
        behaviors:EventBinding.EventName="Click"
        behaviors:EventBinding.Command="{Binding ClickCommand}"
        behaviors:EventBinding.PassSender="True" />

<!-- Sender + EventArgs + CommandParameter -->
<ListView behaviors:EventBinding.EventName="MouseDoubleClick"
          behaviors:EventBinding.Command="{Binding OpenCommand}"
          behaviors:EventBinding.CommandParameter="{Binding SelectedItem}"
          behaviors:EventBinding.PassContext="True" />
```

```csharp
public DelegateCommand<SelectionChangedEventArgs> SelectionChangedCommand { get; }

SelectionChangedCommand = new DelegateCommand<SelectionChangedEventArgs>(args =>
    SelectedCustomer = args.AddedItems.Cast<Customer>().FirstOrDefault());

public DelegateCommand<EventContext> OpenCommand { get; }

OpenCommand = new DelegateCommand<EventContext>(context =>
{
    var sender = context.Sender;
    var args = context.EventArgs;
    if (context.Parameter is DocumentViewModel document)
        Open(document);
});
```

### 12.3 Converter

```csharp
public sealed class MouseEventToDataContextConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is MouseButtonEventArgs { OriginalSource: FrameworkElement element }
            ? element.DataContext
            : null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
```

```xml
<Window.Resources>
    <local:MouseEventToDataContextConverter x:Key="MouseEventToDataContextConverter" />
</Window.Resources>

<ListView behaviors:EventBinding.EventName="MouseDoubleClick"
          behaviors:EventBinding.Command="{Binding OpenDocumentCommand}"
          behaviors:EventBinding.EventArgsConverter="{StaticResource MouseEventToDataContextConverter}" />
```

### 12.4 Key filter and `MarkHandled`

```xml
<!-- Only on Enter; Modifiers="Control" requires exactly Ctrl -->
<TextBox behaviors:EventBinding.EventName="KeyDown"
         behaviors:EventBinding.Key="Enter"
         behaviors:EventBinding.Command="{Binding SubmitCommand}"
         behaviors:EventBinding.MarkHandled="True" />

<TextBox behaviors:EventBinding.EventName="KeyDown"
         behaviors:EventBinding.Key="S"
         behaviors:EventBinding.Modifiers="Control"
         behaviors:EventBinding.Command="{Binding SaveCommand}"
         behaviors:EventBinding.MarkHandled="True" />
```

### 12.5 Routed events

```xml
<!-- Routed event by name; "Owner.Name" disambiguates -->
<Border behaviors:EventBinding.EventName="ButtonBase.Click"
        behaviors:EventBinding.Command="{Binding AnyButtonClickedCommand}"
        behaviors:EventBinding.HandledEventsToo="True" />

<TextBox behaviors:EventBinding.EventName="PreviewKeyDown"
         behaviors:EventBinding.Command="{Binding InterceptKeyCommand}"
         behaviors:EventBinding.PassEventArgs="True"
         behaviors:EventBinding.MarkHandled="True" />
```

### 12.6 Filters

`DelegateEventFilter` wraps a delegate for code-behind or view-model code.

```csharp
public sealed class RightButtonOnly : IEventFilter
{
    public bool ShouldExecute(object? sender, EventArgs args)
        => args is MouseButtonEventArgs { ChangedButton: MouseButton.Right };
}

// From code
EventBinding.SetFilter(element, new DelegateEventFilter((sender, args) =>
    args is MouseButtonEventArgs mouse && mouse.ChangedButton == MouseButton.Left));
```

```xml
<Window.Resources>
    <local:RightButtonOnly x:Key="RightButtonOnly" />
</Window.Resources>

<Grid behaviors:EventBinding.EventName="MouseDown"
      behaviors:EventBinding.Command="{Binding ContextMenuCommand}"
      behaviors:EventBinding.Filter="{StaticResource RightButtonOnly}" />
```

### 12.7 From code

An event with a non-standard handler signature (not `(object, EventArgs)`) cannot be bound; a message is written to `Debug`.

```csharp
EventBinding.SetEventName(button, "Click");
EventBinding.SetCommand(button, ViewModel.SaveCommand);
EventBinding.SetCommandParameter(button, "parameter");
EventBinding.SetPassSender(button, true);
```

### 12.8 GestureBinding

`GestureBinding` adds an `InputBinding` built from a gesture string (key gestures first, then mouse gestures). It is rebuilt when `Gesture`, `Command` or `CommandParameter` changes; an invalid gesture adds nothing.

```xml
<TextBox behaviors:GestureBinding.Gesture="Ctrl+Enter"
         behaviors:GestureBinding.Command="{Binding SubmitCommand}"
         behaviors:GestureBinding.CommandParameter="{Binding Text, RelativeSource={RelativeSource Self}}" />

<Border behaviors:GestureBinding.Gesture="LeftDoubleClick"
        behaviors:GestureBinding.Command="{Binding OpenCommand}" />

<Window behaviors:GestureBinding.Gesture="F5"
        behaviors:GestureBinding.Command="{Binding RefreshCommand}" />
```

---

## 13. `[Command]` source generator

`[Command]` on a method generates a lazily created command property. The attribute (`Hermes.CommandAttribute`) lives in the Hermes assembly; the containing class or record, and every type it is nested in, must be `partial`. Structs are not supported.

```csharp
public partial class MainViewModel : ObservableObject   // any class or record; must be partial
{
    [Command]
    private void Save() => _repository.Save();                         // DelegateCommand SaveCommand

    [Command]
    private void Remove(Customer customer) => Customers.Remove(customer);   // DelegateCommand<Customer> RemoveCommand

    [Command]
    private async Task LoadAsync(CancellationToken ct)                // AsyncDelegateCommand LoadCommand
        => Items = await _api.LoadAsync(ct);

    [Command]
    private async Task SearchAsync(string query, CancellationToken ct)   // AsyncDelegateCommand<string> SearchCommand
        => Results = await _api.SearchAsync(query, ct);
}
```

Generated code (conceptually):

```csharp
private global::Hermes.DelegateCommand? _saveCommand;

public global::Hermes.DelegateCommand SaveCommand => _saveCommand ??= new global::Hermes.DelegateCommand(Save);
```

### 13.1 Supported signatures

| Method | Command |
|---|---|
| `void M()` | `DelegateCommand` |
| `void M(T p)` | `DelegateCommand<T>` (`T`: reference or nullable type) |
| `Task M()` / `Task M(CancellationToken)`, also `ValueTask` | `AsyncDelegateCommand` |
| `Task M(T p)` / `Task M(T p, CancellationToken)`, also `ValueTask` | `AsyncDelegateCommand<T>` |

The default name is the method name without the `Async` suffix plus `Command` (`LoadAsync` → `LoadCommand`).

### 13.2 `CanExecute` and observed properties

`CanExecute` may be a bool property, a bool method `()` or (for commands with a parameter) a bool method `(T p)`. `ObservedProperties` generates `ObservesProperty(() => X)`.

```csharp
public partial class MainViewModel : INotifyPropertyChanged
{
    public bool CanSave { get; set; }

    [Command(CanExecute = nameof(CanSave), ObservedProperties = new[] { nameof(CanSave) })]
    private void Save() { }

    [Command(CanExecute = nameof(CanDelete))]
    private void Delete(Document document) => Documents.Remove(document);

    private bool CanDelete(Document document) => document is { IsReadOnly: false };

    public event PropertyChangedEventHandler? PropertyChanged;
}
```

### 13.3 Attribute options

| Option | Meaning |
|---|---|
| `Name` | Command property name |
| `CanExecute` | Name of a bool property or method |
| `ObservedProperties` | Properties that re-query `CanExecute` |
| `Concurrency` | `ConcurrencyMode` of async commands |
| `IncludeCancelCommand` | Generates `Cancel{CommandPropertyName}` for an async method |
| `DebounceMs` | Debounce interval (sync and async) |
| `MaxWaitMs` | Debounce `maxWait` (requires `DebounceMs`) |
| `ThrottleMs` | Throttle interval (sync and async) |
| `ThrottleTrailing` | Execute the last dropped call (requires `ThrottleMs`) |

`DebounceMs` and `ThrottleMs` are mutually exclusive.

```csharp
// Debounce (sync): DebouncedDelegateCommand<string> FilterCommand
[Command(DebounceMs = 300)]
private void Filter(string? text) => ApplyFilter(text);

// Debounce with maxWait + cancel of the previous request: DebouncedAsyncDelegateCommand<string> RunSearchCommand
[Command(Name = "RunSearchCommand", CanExecute = nameof(CanSearch),
         DebounceMs = 300, MaxWaitMs = 2000, Concurrency = ConcurrencyMode.CancelPrevious)]
private async Task SearchAsync(string query, CancellationToken ct)
    => Results = await _api.SearchAsync(query, ct);

// Throttle (sync) with trailing call: ThrottledDelegateCommand<double?> ScrollCommand
[Command(ThrottleMs = 100, ThrottleTrailing = true)]
private void Scroll(double? offset) => UpdateViewport(offset);

// Throttle (async): ThrottledAsyncDelegateCommand SyncCommand
[Command(ThrottleMs = 1000)]
private Task SyncAsync(CancellationToken ct) => _service.SyncAsync(ct);
```

### 13.4 Nested types and records

```csharp
public partial class ShellViewModel
{
    public partial class ToolbarViewModel
    {
        [Command]
        private void Refresh() { }          // ShellViewModel.ToolbarViewModel.RefreshCommand
    }
}

public partial record SettingsViewModel
{
    [Command]
    private void Reset() { }                // works for records too
}
```

### 13.5 Diagnostics

| Code | Severity | Cause |
|---|---|---|
| `HRM001` | Error | The type (or one of its containing types) is not a partial class/record |
| `HRM002` | Error | Unsupported method signature |
| `HRM003` | Error | Sync method with a non-nullable value-type parameter (use `T?` or an async method) |
| `HRM004` | Warning | `CanExecute` member not found or incompatible; it is ignored |
| `HRM005` | Error | `DebounceMs` and `ThrottleMs` used together |
| `HRM006` | Error | Negative interval, `MaxWaitMs` without `DebounceMs`, or `ThrottleTrailing` without `ThrottleMs` |
| `HRM007` | Error | Collision with an existing or generated member |
| `HRM008` | Warning | Invalid path in `ObservedProperties`. The path is ignored |
| `HRM009` | Error | Invalid name or cancel command requested for a synchronous method |

---

## 14. Complete example

```csharp
public sealed class OrdersViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IOrdersApi _api;
    private string _searchText = string.Empty;
    private Order? _selectedOrder;
    private bool _canSave;
    private bool _isBusy;

    public ObservableCollection<Order> Orders { get; } = [];
    public UndoRedoManager History { get; } = new(capacity: 100);

    public string SearchText { get => _searchText; set => SetProperty(ref _searchText, value); }
    public Order? SelectedOrder { get => _selectedOrder; set => SetProperty(ref _selectedOrder, value); }
    public bool CanSave { get => _canSave; set => SetProperty(ref _canSave, value); }
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }

    public AsyncDelegateCommand LoadCommand { get; }
    public AsyncDelegateCommand SaveCommand { get; }
    public DebouncedAsyncDelegateCommand<string> SearchCommand { get; }
    public UndoableCommand<Order> DeleteOrderCommand { get; }
    public DelegateCommand ClearSearchCommand { get; }

    public OrdersViewModel(IOrdersApi api)
    {
        _api = api;

        LoadCommand = new AsyncDelegateCommand(LoadAsync)
            .WithLoadingIndicator(isLoading => IsBusy = isLoading)
            .WithTimeout(TimeSpan.FromSeconds(20))
            .WithRetry(2, TimeSpan.FromSeconds(1), ex => ex is HttpRequestException)
            .CatchExceptions(ShowError);

        SaveCommand = new AsyncDelegateCommand(SaveAsync)
            .When(() => CanSave)
            .ObservesProperty(() => CanSave)
            .WithLoadingIndicator(isLoading => IsBusy = isLoading)
            .CatchExceptions(ShowError);

        SearchCommand = new DebouncedAsyncDelegateCommand<string>(
                SearchAsync,
                debounceInterval: TimeSpan.FromMilliseconds(300),
                maxWait: TimeSpan.FromSeconds(2))
            .WithConcurrency(ConcurrencyMode.CancelPrevious)
            .CatchExceptions(ShowError);

        DeleteOrderCommand = new UndoableCommand<Order>(
                executeMethod: order => Orders.Remove(order),
                undoMethod: order => Orders.Add(order),
                canExecuteMethod: order => order is not null)
            .WithUndoManager(History);

        ClearSearchCommand = new DelegateCommand(
                () => SearchText = string.Empty,
                () => !string.IsNullOrWhiteSpace(SearchText))
            .ObservesProperty(() => SearchText);
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var orders = await _api.GetOrdersAsync(ct);
        Orders.Clear();
        foreach (var order in orders) Orders.Add(order);
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        await _api.SaveAsync(Orders, ct);
        CanSave = false;
    }

    private async Task SearchAsync(string query, CancellationToken ct)
    {
        var found = string.IsNullOrWhiteSpace(query) ? [] : await _api.SearchAsync(query, ct);
        Orders.Clear();
        foreach (var order in found) Orders.Add(order);
    }

    private void ShowError(Exception ex) { IsBusy = false; ErrorText = ex.Message; }

    public void Dispose()
    {
        LoadCommand.Dispose();
        SaveCommand.Dispose();
        SearchCommand.Dispose();
        DeleteOrderCommand.Dispose();
        ClearSearchCommand.Dispose();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
```

```xml
<Grid Margin="16">
    <Grid.RowDefinitions>
        <RowDefinition Height="Auto" />
        <RowDefinition Height="*" />
        <RowDefinition Height="Auto" />
    </Grid.RowDefinitions>

    <DockPanel>
        <TextBox Width="260"
                 Text="{Binding SearchText, UpdateSourceTrigger=PropertyChanged}"
                 behaviors:EventBinding.EventName="TextChanged"
                 behaviors:EventBinding.Command="{Binding SearchCommand}"
                 behaviors:EventBinding.CommandParameter="{Binding Text, RelativeSource={RelativeSource Self}}" />
        <Button Margin="8,0,0,0" Content="Clear" Command="{Binding ClearSearchCommand}" />
        <Button Margin="8,0,0,0" Content="Refresh" Command="{Binding LoadCommand}" />
        <Button Margin="8,0,0,0" Content="Cancel" Command="{Binding LoadCommand.CancelCommand}" />
    </DockPanel>

    <ListBox Grid.Row="1" Margin="0,12,0,12" ItemsSource="{Binding Orders}" SelectedItem="{Binding SelectedOrder}">
        <ListBox.ItemTemplate>
            <DataTemplate>
                <DockPanel>
                    <TextBlock Text="{Binding Number}" />
                    <Button DockPanel.Dock="Right" Content="Delete"
                            Command="{Binding DataContext.DeleteOrderCommand,
                                              RelativeSource={RelativeSource AncestorType=ListBox}}"
                            CommandParameter="{Binding}" />
                </DockPanel>
            </DataTemplate>
        </ListBox.ItemTemplate>
    </ListBox>

    <StackPanel Grid.Row="2" Orientation="Horizontal">
        <Button Content="Save" Command="{Binding SaveCommand}" />
        <Button Margin="8,0,0,0" Content="Undo" Command="{Binding History.UndoCommand}" />
        <Button Margin="8,0,0,0" Content="Redo" Command="{Binding History.RedoCommand}" />
        <ProgressBar Width="120" Height="16" Margin="12,0,0,0" IsIndeterminate="True"
                     Visibility="{Binding IsBusy, Converter={StaticResource BooleanToVisibilityConverter}}" />
    </StackPanel>
</Grid>
```

---

## 15. Architecture

| Component | Role |
|---|---|
| `DelegateCommandBase` | `ICommand`, `IActiveAware`, `INotifyPropertyChanged`, `IDisposable`, property/collection observation, logging, error handling |
| `CommandExtensions` | Shared fluent methods that return the concrete command type |
| `AsyncCommandBase`, `AsyncCommandExtensions` | Async engine: concurrency modes, cancellation, timeout, retry, `IsExecuting`, `CancelCommand`; `WithLoadingIndicator`, `WithConcurrency`, `WithTimeout`, `WithRetry`, `CatchExceptionsAsync` |
| `AsyncHookExtensions` | `BeforeExecuteAsync`, `AfterExecuteAsync` |
| `IAsyncCommand` | Awaitable and cancellable command contract used by async composites |
| `CommandCollection` | Thread-safe child list of composite commands |
| `Throttler`, `Debouncer` | Shared throttle and debounce logic |
| `OrderedProgress<T>` | Ordered `IProgress<T>` delivery to the captured context |
| `PropertyObserver`, `PropertyObserverNode` | Subscription to `INotifyPropertyChanged` chains |
| `UndoRedoManager`, `IUndoableOperation`, `DelegateOperation` | Undo/redo history |
| `EventBinding`, `GestureBinding` | Attached behaviors |
| `Hermes.Generators` | Incremental generator for `[Command]` |

---

## 16. Tests and benchmarks

```bash
dotnet build
dotnet test
dotnet pack -c Release
```

The tests cover sync, async, debounce/throttle (sync and async), composites, undo/redo, `PropertyObserver`, progress, `EventBinding`/`GestureBinding` (on an STA thread) and the generator, including nested types and records. Scheduling tests use controllable time for ordering-sensitive cases. CI packs Hermes and compiles a separate WPF project that installs the generated package.

Benchmark classes: `SyncCommandBenchmarks` (overhead versus a plain delegate), `AsyncCommandBenchmarks` (modes, timeout, retry), `PropertyObserverBenchmarks` (observer creation and notification cost), `CompositeBenchmarks`, `ThrottleBenchmarks` (sync and async throttle check cost).

```bash
dotnet run -c Release --project Hermes.Benchmarks -- --filter "*"
dotnet run -c Release --project Hermes.Benchmarks -- --filter "*SyncCommandBenchmarks*"
dotnet run -c Release --project Hermes.Benchmarks -- --filter "*PropertyObserverBenchmarks*"
dotnet run -c Release --project Hermes.Benchmarks -- --filter "*ThrottleBenchmarks*" "*DebounceBurstBenchmarks*"
dotnet run -c Release --project Hermes.Benchmarks -- --filter "*" --job short
```

---

## 17. Behavior changes and compatibility

| Area | Change |
|---|---|
| `DelegateCommand.Execute()` | Runs the full pipeline (hooks, logging, error handling) |
| `CompositeCommand` | A failing child no longer stops the others |
| `SequentialCompositeCommand` | Exceptions without a handler are not swallowed |
| `ExecuteAsync` | `CancellationToken? token = null` became `CancellationToken token = default` |
| Fluent methods | `ObservesProperty`, `CatchExceptions`, `WithLogging`, `WithDelay`, `UseCommandManager` are extension methods |
| `UseCommandManager` | Cannot be changed after `CanExecuteChanged` has subscribers |
| Value types | `AsyncDelegateCommand<T>` and `UndoableCommand<T>` return `false` from `CanExecute(null)` instead of throwing |
| Platforms | `AnyCPU;x64`; `RuntimeIdentifier` removed |

---

## 18. Limitations and recommendations

- Dispose commands that observe properties or collections when the ViewModel lifetime ends.
- Call `UseCommandManager(false)` before the command is bound in XAML.
- Use nullable parameter types with the synchronous `DelegateCommand<T>` when the parameter is a value type.
- Protect shared state in `ConcurrencyMode.Parallel`; `Progress` is shared by simultaneous runs.
- `UndoRedoManager` is for the UI thread.
- Async debounce/throttle with the default `DisableWhileRunning` skip calls while a run is in progress; use `LatestWins` to supersede the earlier request before the debounce window.
- Throttle consumes its interval when a call starts even if an async `CanExecute` then rejects it.
- The generator supports classes and records (also nested), not structs; overloaded methods with the same name may make the method group ambiguous.
- `EventBinding` cannot bind events whose handler signature is not `(object, EventArgs)`.

## License

MIT
