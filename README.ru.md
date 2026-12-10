# Hermes

Библиотека команд для WPF/MVVM на .NET 10. Hermes предоставляет синхронные и асинхронные команды, отмену, повторные попытки, таймаут, прогресс, debounce/throttle (синхронные и асинхронные), составные конвейеры, undo/redo, оконные команды, привязку событий и жестов к командам и генератор исходного кода `[Command]`.

- Лицензия: MIT
- Платформа: Windows, WPF
- Целевой фреймворк: `net10.0-windows`
- English version: [README.md](README.md)

В примерах XAML используются пространства имён:

```xml
xmlns:hermes="clr-namespace:Hermes;assembly=Hermes"
xmlns:behaviors="clr-namespace:Hermes.Behaviors;assembly=Hermes"
```

## Содержание

1. [Установка и структура решения](#1-установка-и-структура-решения)
2. [Быстрый старт](#2-быстрый-старт)
3. [Какую команду выбрать](#3-какую-команду-выбрать)
4. [Общие возможности всех команд](#4-общие-возможности-всех-команд)
5. [Синхронные команды](#5-синхронные-команды)
6. [Асинхронные команды](#6-асинхронные-команды)
7. [Команды с прогрессом](#7-команды-с-прогрессом)
8. [Debounce и throttle](#8-debounce-и-throttle)
9. [Составные команды и конвейеры](#9-составные-команды-и-конвейеры)
10. [Undo и redo](#10-undo-и-redo)
11. [Оконные команды](#11-оконные-команды)
12. [EventBinding и GestureBinding](#12-eventbinding-и-gesturebinding)
13. [Генератор исходного кода `[Command]`](#13-генератор-исходного-кода-command)
14. [Полный пример](#14-полный-пример)
15. [Архитектура](#15-архитектура)
16. [Тесты и бенчмарки](#16-тесты-и-бенчмарки)
17. [Изменения поведения и совместимость](#17-изменения-поведения-и-совместимость)
18. [Ограничения и рекомендации](#18-ограничения-и-рекомендации)

---

## 1. Установка и структура решения

| Проект | Назначение |
|---|---|
| `Hermes` | Библиотека команд для WPF |
| `Hermes.Generators` | Генератор исходного кода `[Command]` (`netstandard2.0`) |
| `Hermes.Tests` | Тесты xUnit (включая тесты генератора) |
| `Hermes.Benchmarks` | Бенчмарки BenchmarkDotNet |

Ссылки на проекты внутри репозитория:

```xml
<ItemGroup>
    <ProjectReference Include="..\Hermes\Hermes.csproj" />

    <!-- [Command] source generator (inside this repository) -->
    <ProjectReference Include="..\Hermes.Generators\Hermes.Generators.csproj"
                      OutputItemType="Analyzer"
                      ReferenceOutputAssembly="false" />
</ItemGroup>
```

Либо пакет NuGet (генератор упакован в `analyzers/dotnet/cs`):

```xml
<ItemGroup>
    <!-- The package already contains the [Command] source generator -->
    <PackageReference Include="Hermes.Commands" Version="1.0.0" />
</ItemGroup>
```

Сборка, тесты, упаковка:

```bash
dotnet build
dotnet test
dotnet pack -c Release
```

Библиотека упаковывается с метаданными SourceLink и пакетом символов `snupkg`.

---

## 2. Быстрый старт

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

## 3. Какую команду выбрать

| Задача | Класс | Особенности |
|---|---|---|
| Обычная кнопка или пункт меню | `DelegateCommand`, `DelegateCommand<T>` | Синхронный `ICommand` с fluent-конвейером |
| Долгая операция | `AsyncDelegateCommand`, `AsyncDelegateCommand<T>` | Отмена, таймаут, retry, режимы параллелизма, `IsExecuting` |
| Операция с индикатором прогресса | `AsyncProgressCommand<TProgress>` | `IProgress<T>`, свойство `Progress`, `ProgressChanged` |
| Фильтр/поиск по мере ввода (sync) | `DebouncedDelegateCommand` | После паузы выполняется последний вызов; опционально `maxWait` |
| Поиск по мере ввода (async) | `DebouncedAsyncDelegateCommand<T>` | Debounce + все async-возможности |
| Частые события (scroll, resize, mouse move) | `ThrottledDelegateCommand` | Первый вызов сразу; опционально trailing-вызов |
| Частые события, запускающие async-работу | `ThrottledAsyncDelegateCommand` | Async throttle, опциональный trailing-вызов |
| Несколько независимых sync-команд | `CompositeCommand` | Запускает каждую доступную дочернюю команду |
| Упорядоченный синхронный сценарий | `SequentialCompositeCommand` | Остановка или продолжение при ошибке |
| Упорядоченный сценарий с async-шагами | `AsyncSequentialCommand` | Ожидает каждый шаг |
| Параллельные async-шаги | `AsyncParallelCommand` | `Task.WhenAll`, ограничение параллелизма |
| Отмена одной операции | `UndoableCommand` | Только последнее выполнение |
| История undo/redo | `UndoRedoManager` | Группы, ограничение глубины, команды Undo/Redo для привязки |
| Кнопки управления окном в XAML | `WindowCommands` | Окно определяется автоматически |
| Событие → команда без code-behind | `EventBinding` | CLR/routed-события, фильтры, конвертеры, контекст |
| Жест клавиатуры/мыши → команда | `GestureBinding` | `"Ctrl+S"`, `"LeftDoubleClick"` |
| Меньше шаблонного кода во ViewModel | `[Command]` | Генерация свойств команд |

---

## 4. Общие возможности всех команд

Все команды наследуют `DelegateCommandBase`, который реализует `ICommand`, `IActiveAware` (`IsActive`, `IsActiveChanged`), `INotifyPropertyChanged` и `IDisposable`.

### 4.1 Общие fluent-методы

Методы реализованы как extension-методы и возвращают конкретный тип команды, поэтому специфичные методы класса остаются доступными в цепочке.

| Метод | Назначение |
|---|---|
| `ObservesProperty(() => Prop)` | Обновлять `CanExecute` при изменении свойства (поддерживаются цепочки `A.B.C` и захваченные переменные) |
| `ObservesCollection(collection)` | Обновлять `CanExecute` при изменении `INotifyCollectionChanged` |
| `UseCommandManager(bool)` | Включить/выключить интеграцию с `CommandManager.RequerySuggested` |
| `CatchExceptions(Action<Exception>)` | Локальный обработчик исключений |
| `WithLogging(Action<string>)` | Логирование выполнения |
| `WithDelay(TimeSpan)` | Задержка перед выполнением, инициированным через `ICommand` |

```csharp
SaveCommand = DelegateCommand.Create(Save)
    .UseCommandManager(false)
    .WithLogging(message => _logger.LogInformation(message))
    .WithDelay(TimeSpan.FromMilliseconds(100))
    .CatchExceptions(ShowError)
    .ObservesProperty(() => CanSave)
    .ObservesCollection(Items);
```

### 4.2 Глобальный обработчик ошибок

Используется, если у команды нет собственного `CatchExceptions`. Порядок: локальный обработчик → `GlobalExceptionHandler` → исключение выбрасывается повторно.

```csharp
// App.xaml.cs
DelegateCommandBase.GlobalExceptionHandler = ex =>
{
    _logger.LogError(ex, "Unhandled command error");
    MessageBox.Show(ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
};
```

### 4.3 `UseCommandManager`

По умолчанию включена интеграция с `CommandManager.RequerySuggested`. Режим `false` даёт только явные уведомления Hermes и более предсказуем. Настраивайте его до того, как WPF подпишется на `CanExecuteChanged`; после этого смена режима вызывает `InvalidOperationException`.

```csharp
SaveCommand = new DelegateCommand(Save)
    .UseCommandManager(false)   // before the command is bound in XAML
    .ObservesProperty(() => CanSave);
```

### 4.4 `IsActive`

Используется составными командами при `RespectIsActive = true`.

```csharp
EditorTab.SaveCommand.IsActive = true;
SettingsTab.SaveCommand.IsActive = false;
```

### 4.5 Освобождение ресурсов

`Dispose()` отписывает команду от наблюдаемых свойств и коллекций, останавливает таймеры и отменяет выполняющиеся операции.

```csharp
public void Dispose()
{
    SaveCommand.Dispose();
    SearchCommand.Dispose();
    RefreshAllCommand.Dispose();
}
```

---

## 5. Синхронные команды

### 5.1 Простая команда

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

Кнопка отключена, пока `CanSave == false`. `ObservesProperty` избавляет от ручных вызовов `RaiseCanExecuteChanged()`.

```csharp
SaveCommand = new DelegateCommand(
        executeMethod: Save,
        canExecuteMethod: () => CanSave)
    .ObservesProperty(() => CanSave);
```

### 5.3 `ObservesCanExecute`

Сокращение: свойство используется как условие и наблюдается.

```csharp
SaveCommand = new DelegateCommand(Save)
    .ObservesCanExecute(() => CanSave);
```

### 5.4 Команда с параметром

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

### 5.5 Параметр — значимый тип

Для синхронного `DelegateCommand<T>` используйте nullable-тип: WPF может вызвать `CanExecute(null)` при инициализации.

```csharp
public DelegateCommand<int?> SelectTabCommand { get; }

SelectTabCommand = new DelegateCommand<int?>(
    tab => { if (tab is not null) SelectedTabIndex = tab.Value; },
    tab => tab is >= 0);
```

```xml
<Button Content="Tab 2" Command="{Binding SelectTabCommand}" CommandParameter="2" />
```

### 5.6 Хуки, обработка ошибок, логирование

При успехе порядок такой: логирование → `BeforeExecute` → действие → `AfterExecute`. Если действие выбросило исключение, `AfterExecute` пропускается, ошибка попадает в `CatchExceptions`.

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

### 5.7 Ручной вызов

Публичный `Execute()` выполняет полный конвейер (хуки, логирование, обработку ошибок). `WithDelay` при прямом вызове игнорируется.

```csharp
if (SaveCommand.CanExecute())
    SaveCommand.Execute();
```

### 5.8 Задержка

Для сценария «выполнить только после паузы ввода» используйте debounce.

```csharp
RefreshCommand = DelegateCommand.Create(Refresh)
    .WithDelay(TimeSpan.FromMilliseconds(250))
    .CatchExceptions(ShowError);
```

### 5.9 Вложенные свойства

При замене `Document` Hermes переподписывается на новый объект. Все объекты цепочки должны реализовывать `INotifyPropertyChanged`.

```csharp
SaveCommand = new DelegateCommand(Save)
    .When(() => Document is { IsValid: true })
    .ObservesProperty(() => Document.IsValid);
```

### 5.10 Коллекции

```csharp
public ObservableCollection<OrderLine> Items { get; } = [];

ClearCommand = new DelegateCommand(() => Items.Clear(), () => Items.Count > 0)
    .ObservesCollection(Items);
```

---

## 6. Асинхронные команды

Все async-команды наследуют `AsyncCommandBase` и реализуют `IAsyncCommand` (`IsExecuting`, `ExecuteAsync(object?, CancellationToken)`, `Cancel()`).

### 6.1 Простая async-команда

Из XAML команда запускается сама; из кода её нужно ожидать.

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

Отмена не считается ошибкой и не попадает в `CatchExceptions`.

```csharp
LoadCommand = new AsyncDelegateCommand(async ct =>
{
    using var response = await _httpClient.GetAsync("api/orders", ct);
    response.EnsureSuccessStatusCode();
    Orders = await response.Content.ReadFromJsonAsync<List<Order>>(cancellationToken: ct) ?? [];
});

LoadCommand.Cancel();
```

`CancelCommand` доступна, пока команда выполняется:

```xml
<Button Content="Cancel" Command="{Binding LoadCommand.CancelCommand}" />
```

### 6.3 Внешний токен отмены

```csharp
using var pageLifetime = new CancellationTokenSource();
await LoadCommand.ExecuteAsync(pageLifetime.Token);

pageLifetime.Cancel();   // e.g. when the view is closed
```

### 6.4 `IsExecuting`, `RunningCount`, индикатор загрузки

`IsExecuting` и `RunningCount` доступны для привязки. `WithLoadingIndicator` вызывает делегат с `true` в начале и с `false` после завершения всех запусков.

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

### 6.5 Параметр

Значимые типы поддерживаются: `CanExecute(null)` возвращает `false`, а не выбрасывает исключение.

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

### 6.6 Асинхронные хуки

`BeforeExecuteAsync`/`AfterExecuteAsync` — явные названия для `BeforeExecute(Func<Task>)`/`AfterExecute(Func<Task>)`.

```csharp
SaveCommand = new AsyncDelegateCommand(SaveAsync)
    .BeforeExecuteAsync(async () => { IsBusy = true; await _telemetry.TrackAsync("save_started"); })
    .AfterExecuteAsync(async () => { IsBusy = false; await _telemetry.TrackAsync("save_finished"); });
```

### 6.7 Обработка ошибок

`CatchExceptionsAsync` имеет приоритет над `CatchExceptions`.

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

### 6.8 Таймаут

По истечении времени Hermes запрашивает отмену и сообщает `TimeoutException`, когда попытка завершится. Если делегат игнорирует токен, команда остаётся в состоянии выполнения до завершения делегата. Для своевременной остановки передавайте токен в операции ввода-вывода.

```csharp
LoadCommand = new AsyncDelegateCommand(ct => _api.LoadAsync(ct))
    .WithTimeout(TimeSpan.FromSeconds(15))
    .CatchExceptions(ex =>
        StatusText = ex is TimeoutException ? "The server did not respond in 15 seconds" : ex.Message);
```

### 6.9 Повторные попытки

`retryCount: 3` означает до четырёх попыток всего (первая плюс три повтора). Отмена никогда не повторяется.

```csharp
LoadCommand = new AsyncDelegateCommand(ct => _api.LoadAsync(ct))
    .WithRetry(
        retryCount: 3,
        delay: TimeSpan.FromSeconds(1),
        shouldRetry: ex => ex is HttpRequestException)
    .CatchExceptions(ShowError);
```

### 6.10 Режимы параллелизма

| Режим | Поведение при повторном вызове | Типичное применение |
|---|---|---|
| `DisableWhileRunning` (по умолчанию) | `CanExecute == false`, повторные вызовы игнорируются | Сохранение, оплата, загрузка |
| `CancelPrevious` | Текущий запуск отменяется при старте нового | Немедленный перезапуск |
| `LatestWins` | Новый запрос сразу помечает предыдущий устаревшим, в том числе перед debounce | Поиск по мере ввода |
| `Queue` | Вызовы выстраиваются в очередь и выполняются по одному | Последовательная синхронизация |
| `Parallel` | Каждый вызов выполняется независимо | Независимые обновления |

```csharp
SearchCommand = new AsyncDelegateCommand<string>((q, ct) => _search.SearchAsync(q, ct))
    .WithConcurrency(ConcurrencyMode.CancelPrevious);

SyncCommand = new AsyncDelegateCommand(ct => _sync.SyncAsync(ct))
    .WithConcurrency(ConcurrencyMode.Queue);

RefreshCommand = new AsyncDelegateCommand(ct => RefreshAsync(ct))
    .WithConcurrency(ConcurrencyMode.Parallel);
```

В режиме `Parallel` защищайте общее состояние ViewModel от одновременных изменений.

### 6.11 Логирование и задержка

```csharp
LoadCommand = new AsyncDelegateCommand(LoadAsync)
    .WithLogging(message => _logger.LogInformation(message))
    .WithDelay(TimeSpan.FromMilliseconds(200));
```

### 6.12 Ожидаемые debounce и throttle

У async-команд с debounce или throttle `ScheduleAsync` ждёт планирования и выбранного выполнения. Если вызов заменён, отброшен или отменён до старта, ожидающая задача завершается без запуска делегата. `ICommand.Execute` из XAML и `IAsyncCommand.ExecuteAsync` из составной команды также учитывают интервал. Конкретный `ExecuteAsync` остаётся способом запустить делегат сразу.

### 6.13 Результат последнего запроса

`AsyncResultCommand<TParam, TResult>` поддерживает привязку `Result` и `HasResult`. По умолчанию работает в режиме `LatestWins` и сохраняет последний опубликованный результат во время загрузки. Устаревший вызов не сможет записать новый результат, даже если его делегат проигнорировал отмену. В этом режиме `AsyncProgressCommand` также отбрасывает устаревший прогресс. Для изменений ViewModel внутри делегата проверяйте токен самостоятельно.

```csharp
SearchCommand = new AsyncResultCommand<string, IReadOnlyList<Order>>(
    (query, token) => api.SearchAsync(query, token),
    debounceInterval: TimeSpan.FromMilliseconds(300));
```

---

## 7. Команды с прогрессом

`AsyncProgressCommand<TProgress>` и `AsyncProgressCommand<TParam, TProgress>` передают в действие `IProgress<TProgress>`. Отчёты доставляются по порядку в `SynchronizationContext`, захваченный при старте выполнения (обычно UI-поток). `Progress` доступен для привязки и сбрасывается в `default` при каждом запуске; `ProgressChanged` вызывается на каждый отчёт. В режимах `Queue`/`Parallel` `Progress` общий для всех запусков. Доступны все общие и async-fluent-методы (`WithLoadingIndicator`, `WithTimeout`, `WithRetry`, `WithConcurrency`, `CatchExceptions` и др.); у класса также есть `When`, `ObservesCanExecute` и `Create`.

### 7.1 Числовой прогресс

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

### 7.2 Структурированный прогресс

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

### 7.3 Параметр и прогресс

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

## 8. Debounce и throttle

### 8.1 Синхронный debounce

Каждый новый вызов отменяет предыдущий ожидающий; после паузы выполняется только последний. Перед выполнением `CanExecute` проверяется повторно.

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

### 8.2 `maxWait` и `CancelPending`

При непрерывных вызовах команда всё равно выполнится не реже, чем раз в `maxWait`.

```csharp
FilterCommand = new DebouncedDelegateCommand<string>(
    ApplyFilter,
    debounceInterval: TimeSpan.FromMilliseconds(300),
    maxWait: TimeSpan.FromSeconds(2));

FilterCommand.CancelPending();
```

### 8.3 Асинхронный debounce

`DebouncedAsyncDelegateCommand` наследует `AsyncDelegateCommand`, поэтому доступны все async-возможности. Для поиска по мере ввода сочетайте его с `ConcurrencyMode.LatestWins`; в режиме по умолчанию вызов пропускается, пока предыдущий запуск ещё выполняется.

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

Первый вызов выполняется сразу; вызовы внутри интервала отбрасываются. С `executeTrailing: true` последний отброшенный вызов выполняется в конце интервала (в захваченном контексте синхронизации).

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

### 8.5 Асинхронный throttle

`ThrottledAsyncDelegateCommand` запускает async-действие не чаще одного раза за интервал. `CanExecute` (включая правило режима параллелизма) проверяется в момент реального старта. Все async-возможности наследуются.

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

## 9. Составные команды и конвейеры

### 9.1 `CompositeCommand`

| `CanExecuteMode` | Поведение |
|---|---|
| `Any` | Доступна, если доступна любая дочерняя команда |
| `All` | Доступна, только если доступны все дочерние команды |

Выполняется каждая доступная дочерняя команда. Ошибка одной не останавливает остальные: ошибки передаются в `CatchExceptions` (или глобальный обработчик); без обработчика исключение выбрасывается после попытки выполнить все команды (`AggregateException` при нескольких ошибках). Прежний конструктор `new CompositeCommand(monitorCommandActivity: bool)` сохранён (`false` — `Any`, `true` — `All`).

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

Дочерние команды, реализующие `IActiveAware` с `IsActive == false`, игнорируются.

```csharp
GlobalSaveCommand = new CompositeCommand(CanExecuteMode.Any) { RespectIsActive = true };

GlobalSaveCommand.RegisterCommand(EditorTab.SaveCommand);
GlobalSaveCommand.RegisterCommand(SettingsTab.SaveCommand);
```

### 9.3 `SequentialCompositeCommand`

| `stopOnFailure` | `CanExecute` | Недоступный или упавший шаг |
|---|---|---|
| `true` | Все дочерние команды должны быть доступны | Конвейер останавливается |
| `false` | Достаточно любой доступной | Шаг пропускается, конвейер продолжается |

Исключения не теряются: без `OnError`, `CatchExceptions` и `GlobalExceptionHandler` они выбрасываются (сразу при остановке, иначе в агрегированном виде). Дочерние команды выполняются синхронно; для async-шагов используйте `AsyncSequentialCommand`.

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

Ожидает каждый `IAsyncCommand` перед следующим шагом; обычные `ICommand` выполняются синхронно. Доступны таймаут, retry, режимы параллелизма и `CancelCommand`.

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

`maxDegreeOfParallelism <= 0` — без ограничения. Ошибки нескольких дочерних команд собираются в `AggregateException`, если у родителя нет обработчика.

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

## 10. Undo и redo

### 10.1 Одна отменяемая команда

Без менеджера запоминается только последнее выполнение. `UndoableCommand<T>` хранит последний параметр (структуры допустимы). API: `HasExecuted`, `CanUndo()`, `Undo()`, `When`, `WhenUndo`, `WithUndoManager`.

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

`Capacity` ограничивает число шагов undo (самые старые удаляются). Новая операция очищает стек redo. Состояние для привязки: `CanUndo`, `CanRedo`, `UndoCount`, `RedoCount`, `UndoDescription`, `RedoDescription`; `HistoryChanged` вызывается при любом изменении. Менеджер не потокобезопасен: используйте его из UI-потока.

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

### 10.3 Группы

Группы можно вкладывать; они записываются как один шаг.

```csharp
using (History.BeginGroup("Move and rename"))
{
    History.Execute(new DelegateOperation(() => Shape.X = 200, () => Shape.X = 20, "Move"));
    History.Execute(new DelegateOperation(() => Shape.Name = "Logo", () => Shape.Name = "Rectangle", "Rename"));
}

History.Undo();   // reverts both operations (in reverse order)
```

### 10.4 Собственные операции

```csharp
public sealed class MoveOperation : IUndoableOperation
{
    public string? Description => "Move";
    public void Execute() { /* ... */ }
    public void Undo() { /* ... */ }
}
```

### 10.5 Сбой при отмене или повторе группы

Hermes компенсирует уже завершившиеся шаги группы в обратном порядке. Если компенсация удалась, историю можно использовать снова. Каждый шаг должен сам оставлять состояние согласованным при исключении. При сбое компенсации `UndoRecoveryException` содержит ошибки операции и компенсации, а `IsRecoveryRequired` блокирует работу с историей. Восстановите состояние приложения и вызовите `Clear()`.

---

## 11. Оконные команды

Окно определяется автоматически, `CommandParameter` необязателен: 1) параметр — `Window`; 2) параметр — `DependencyObject` (`Window.GetWindow`); 3) активное окно; 4) `Application.Current.MainWindow`. Метод `WindowCommands.ResolveWindow(object?)` публичный.

| Команда | Действие |
|---|---|
| `Close`, `CloseWithConfirmation` | Закрыть, закрыть после подтверждения |
| `Minimize`, `Maximize`, `Restore`, `ToggleMaximize` | Состояние окна |
| `Hide`, `Show`, `Activate` | Видимость и активация |
| `ToggleTopmost` | Переключить `Topmost` |
| `DragMove` | Перетащить окно (левая кнопка должна быть нажата) |
| `AcceptDialog`, `CancelDialog` | `DialogResult = true` / `false` |
| `CloseWithResult(bool?)` | Фабричный метод команды с любым результатом (`true`/`false`/`null`) |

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

Явное указание окна:

```xml
<Button Content="Close"
        Command="{x:Static hermes:WindowCommands.Close}"
        CommandParameter="{Binding RelativeSource={RelativeSource AncestorType=Window}}" />
```

Клавиатура:

```xml
<Window.InputBindings>
    <KeyBinding Key="Escape" Command="{x:Static hermes:WindowCommands.Close}" />
    <KeyBinding Key="F11" Command="{x:Static hermes:WindowCommands.ToggleMaximize}" />
</Window.InputBindings>
```

Подтверждение закрытия:

```csharp
WindowCommands.CloseConfirmationTitle = "Unsaved changes";
WindowCommands.CloseConfirmationMessage = "Close without saving?";
```

```xml
<Button Content="Close" Command="{x:Static hermes:WindowCommands.CloseWithConfirmation}" />
```

Собственная строка заголовка:

```xml
<Border Height="36" Background="#252525"
        behaviors:EventBinding.EventName="MouseLeftButtonDown"
        behaviors:EventBinding.Command="{x:Static hermes:WindowCommands.DragMove}"
        behaviors:EventBinding.CommandParameter="{Binding RelativeSource={RelativeSource Self}}">
    <TextBlock Margin="12,0" VerticalAlignment="Center" Text="My application" />
</Border>
```

Кнопки диалога и результаты (окно, показанное не через `ShowDialog()`, просто закрывается):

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

## 12. EventBinding и GestureBinding

### 12.1 Свойства EventBinding

`EventBinding` привязывает CLR-событие или routed event по имени к `ICommand`. Команда, параметр, фильтр и опции читаются в момент события, поэтому их можно менять или привязывать позже без повторной подписки.

| Свойство | Назначение |
|---|---|
| `EventName` | Имя CLR-события или routed event (`"Click"`, `"ButtonBase.Click"`) |
| `Command` | Вызываемая команда |
| `CommandParameter` | Обычный параметр команды |
| `PassEventArgs` | Передать `EventArgs` |
| `PassSender` | Передать отправителя события |
| `PassContext` | Передать `EventContext(Sender, EventArgs, Parameter)` |
| `EventArgsConverter` | `IValueConverter`: `value` — `EventArgs`, `parameter` — `CommandParameter` |
| `Filter` | `IEventFilter.ShouldExecute(sender, args)` решает, вызывать ли команду |
| `Key`, `Modifiers` | Выполнять только для клавиши (и точных модификаторов) из `KeyEventArgs` |
| `MarkHandled` | После выполнения установить `RoutedEventArgs.Handled = true` |
| `HandledEventsToo` | Получать routed event, уже помеченные как обработанные |

Приоритет параметра: `EventArgsConverter` → `PassContext` → `PassEventArgs` → `PassSender` → `CommandParameter`.

### 12.2 Примеры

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

### 12.3 Конвертер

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

### 12.4 Фильтр по клавише и `MarkHandled`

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

### 12.6 Фильтры

`DelegateEventFilter` оборачивает делегат для code-behind или кода ViewModel.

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

### 12.7 Из кода

Событие с нестандартной сигнатурой обработчика (не `(object, EventArgs)`) привязать нельзя; сообщение пишется в `Debug`.

```csharp
EventBinding.SetEventName(button, "Click");
EventBinding.SetCommand(button, ViewModel.SaveCommand);
EventBinding.SetCommandParameter(button, "parameter");
EventBinding.SetPassSender(button, true);
```

### 12.8 GestureBinding

`GestureBinding` добавляет `InputBinding`, построенный из строки жеста (сначала жесты клавиатуры, затем мыши). Привязка пересоздаётся при изменении `Gesture`, `Command` или `CommandParameter`; некорректный жест ничего не добавляет.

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

## 13. Генератор исходного кода `[Command]`

`[Command]` на методе создаёт лениво инициализируемое свойство команды. Атрибут (`Hermes.CommandAttribute`) находится в сборке Hermes; содержащий класс или record, а также все типы, в которые он вложен, должны быть `partial`. Структуры не поддерживаются.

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

Сгенерированный код по смыслу:

```csharp
private global::Hermes.DelegateCommand? _saveCommand;

public global::Hermes.DelegateCommand SaveCommand => _saveCommand ??= new global::Hermes.DelegateCommand(Save);
```

### 13.1 Поддерживаемые сигнатуры

| Метод | Команда |
|---|---|
| `void M()` | `DelegateCommand` |
| `void M(T p)` | `DelegateCommand<T>` (`T` — ссылочный или nullable-тип) |
| `Task M()` / `Task M(CancellationToken)`, также `ValueTask` | `AsyncDelegateCommand` |
| `Task M(T p)` / `Task M(T p, CancellationToken)`, также `ValueTask` | `AsyncDelegateCommand<T>` |

Имя по умолчанию — имя метода без суффикса `Async` плюс `Command` (`LoadAsync` → `LoadCommand`).

### 13.2 `CanExecute` и наблюдаемые свойства

`CanExecute` — bool-свойство, bool-метод `()` или (для команд с параметром) bool-метод `(T p)`. `ObservedProperties` генерирует `ObservesProperty(() => X)`.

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

### 13.3 Параметры атрибута

| Параметр | Значение |
|---|---|
| `Name` | Имя свойства команды |
| `CanExecute` | Имя bool-свойства или метода |
| `ObservedProperties` | Свойства, при изменении которых обновляется `CanExecute` |
| `Concurrency` | `ConcurrencyMode` async-команд |
| `IncludeCancelCommand` | Генерирует `Cancel{ИмяСвойстваКоманды}` для async-метода |
| `DebounceMs` | Интервал debounce (sync и async) |
| `MaxWaitMs` | `maxWait` для debounce (требует `DebounceMs`) |
| `ThrottleMs` | Интервал throttle (sync и async) |
| `ThrottleTrailing` | Выполнять последний отброшенный вызов (требует `ThrottleMs`) |

`DebounceMs` и `ThrottleMs` взаимоисключающие.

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

### 13.4 Вложенные типы и records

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

### 13.5 Диагностики

| Код | Уровень | Причина |
|---|---|---|
| `HRM001` | Ошибка | Тип (или один из содержащих типов) не является partial class/record |
| `HRM002` | Ошибка | Неподдерживаемая сигнатура метода |
| `HRM003` | Ошибка | Синхронный метод с non-nullable параметром-значением (используйте `T?` или async-метод) |
| `HRM004` | Предупреждение | Член `CanExecute` не найден или несовместим; он игнорируется |
| `HRM005` | Ошибка | Одновременно заданы `DebounceMs` и `ThrottleMs` |
| `HRM006` | Ошибка | Отрицательный интервал, `MaxWaitMs` без `DebounceMs` или `ThrottleTrailing` без `ThrottleMs` |
| `HRM007` | Ошибка | Коллизия с существующим или генерируемым членом |
| `HRM008` | Предупреждение | Некорректный путь в `ObservedProperties`. Путь пропускается |
| `HRM009` | Ошибка | Некорректное имя либо команда отмены для синхронного метода |

---

## 14. Полный пример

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

## 15. Архитектура

| Компонент | Роль |
|---|---|
| `DelegateCommandBase` | `ICommand`, `IActiveAware`, `INotifyPropertyChanged`, `IDisposable`, наблюдение за свойствами и коллекциями, логирование, обработка ошибок |
| `CommandExtensions` | Общие fluent-методы, возвращающие конкретный тип команды |
| `AsyncCommandBase`, `AsyncCommandExtensions` | Async-движок: режимы параллелизма, отмена, таймаут, retry, `IsExecuting`, `CancelCommand`; `WithLoadingIndicator`, `WithConcurrency`, `WithTimeout`, `WithRetry`, `CatchExceptionsAsync` |
| `AsyncHookExtensions` | `BeforeExecuteAsync`, `AfterExecuteAsync` |
| `IAsyncCommand` | Контракт ожидаемой и отменяемой команды для async-композитов |
| `CommandCollection` | Потокобезопасный список дочерних команд составных команд |
| `Throttler`, `Debouncer` | Общая логика throttle и debounce |
| `OrderedProgress<T>` | Упорядоченная доставка `IProgress<T>` в захваченный контекст |
| `PropertyObserver`, `PropertyObserverNode` | Подписка на цепочки `INotifyPropertyChanged` |
| `UndoRedoManager`, `IUndoableOperation`, `DelegateOperation` | История undo/redo |
| `EventBinding`, `GestureBinding` | Присоединённые поведения |
| `Hermes.Generators` | Инкрементальный генератор `[Command]` |

---

## 16. Тесты и бенчмарки

```bash
dotnet build
dotnet test
dotnet pack -c Release
```

Тесты покрывают sync, async, debounce/throttle (sync и async), составные команды, undo/redo, `PropertyObserver`, прогресс, `EventBinding`/`GestureBinding` (в STA-потоке) и генератор, включая вложенные типы и records. Тесты задержек и конкуренции используют управляемое время там, где важно проверить порядок событий. CI собирает пакет и компилирует отдельный WPF-проект с `PackageReference` на этот пакет.

Классы бенчмарков: `SyncCommandBenchmarks` (накладные расходы по сравнению с обычным делегатом), `AsyncCommandBenchmarks` (режимы, таймаут, retry), `PropertyObserverBenchmarks` (создание наблюдателя и стоимость уведомления), `CompositeBenchmarks`, `ThrottleBenchmarks` (стоимость проверки sync и async throttle).

```bash
dotnet run -c Release --project Hermes.Benchmarks -- --filter "*"
dotnet run -c Release --project Hermes.Benchmarks -- --filter "*SyncCommandBenchmarks*"
dotnet run -c Release --project Hermes.Benchmarks -- --filter "*PropertyObserverBenchmarks*"
dotnet run -c Release --project Hermes.Benchmarks -- --filter "*ThrottleBenchmarks*" "*DebounceBurstBenchmarks*"
dotnet run -c Release --project Hermes.Benchmarks -- --filter "*" --job short
```

---

## 17. Изменения поведения и совместимость

| Область | Изменение |
|---|---|
| `DelegateCommand.Execute()` | Выполняет полный конвейер (хуки, логирование, обработку ошибок) |
| `CompositeCommand` | Ошибка дочерней команды больше не останавливает остальные |
| `SequentialCompositeCommand` | Исключения без обработчика не глотаются |
| `ExecuteAsync` | `CancellationToken? token = null` заменён на `CancellationToken token = default` |
| Fluent-методы | `ObservesProperty`, `CatchExceptions`, `WithLogging`, `WithDelay`, `UseCommandManager` — extension-методы |
| `UseCommandManager` | Нельзя менять после появления подписчиков `CanExecuteChanged` |
| Значимые типы | `AsyncDelegateCommand<T>` и `UndoableCommand<T>` возвращают `false` из `CanExecute(null)` вместо исключения |
| Платформы | `AnyCPU;x64`; `RuntimeIdentifier` убран |

---

## 18. Ограничения и рекомендации

- Вызывайте `Dispose()` у команд, наблюдающих за свойствами и коллекциями, когда ViewModel больше не нужна.
- Вызывайте `UseCommandManager(false)` до привязки команды в XAML.
- Для синхронного `DelegateCommand<T>` используйте nullable-тип параметра, если параметр — значимый тип.
- В `ConcurrencyMode.Parallel` защищайте общее состояние; `Progress` общий для одновременных запусков.
- `UndoRedoManager` рассчитан на UI-поток.
- Async debounce/throttle в режиме по умолчанию `DisableWhileRunning` пропускают вызовы, пока идёт выполнение; для замены запроса до конца debounce используйте `LatestWins`.
- Throttle расходует свой интервал в момент старта вызова, даже если async-`CanExecute` затем его отклонит.
- Генератор поддерживает классы и records (в том числе вложенные), но не структуры; перегруженные методы с одним именем могут сделать группу методов неоднозначной.
- `EventBinding` не может привязать события, сигнатура обработчика которых отличается от `(object, EventArgs)`.

## Лицензия

MIT
