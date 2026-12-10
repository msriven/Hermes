using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Hermes.Behaviors;
using Xunit;

namespace Hermes.Tests;

public class AsyncThrottleTests
{
    [Fact]
    public async Task Leading_ExecutesFirstCallOnly()
    {
        int count = 0;
        var command = new ThrottledAsyncDelegateCommand(
            async () => { await Task.Yield(); Interlocked.Increment(ref count); },
            TimeSpan.FromSeconds(5));

        ((ICommand)command).Execute(null);
        ((ICommand)command).Execute(null);
        ((ICommand)command).Execute(null);
        await Task.Delay(150);

        Assert.Equal(1, Volatile.Read(ref count));
    }

    [Fact]
    public async Task Trailing_ExecutesLastDroppedCall()
    {
        var results = new List<string>();

        // Created on a thread-pool thread: no SynchronizationContext, trailing call starts directly.
        await Task.Run(() =>
        {
            var command = new ThrottledAsyncDelegateCommand<string>(
                async (s, ct) => { await Task.Yield(); lock (results) results.Add(s); },
                TimeSpan.FromMilliseconds(100),
                executeTrailing: true);

            ((ICommand)command).Execute("a");
            ((ICommand)command).Execute("b");
            ((ICommand)command).Execute("c");
        });

        await Task.Delay(500);

        lock (results)
            Assert.Equal(new[] { "a", "c" }, results);
    }

    [Fact]
    public void CanExecute_Constructor_IsRespected()
    {
        var command = new ThrottledAsyncDelegateCommand(
            () => Task.CompletedTask,
            () => false,
            TimeSpan.FromMilliseconds(10));

        Assert.False(((ICommand)command).CanExecute(null));
    }

    [Fact]
    public async Task DebouncedAsync_CanExecute_Constructor_IsRespected()
    {
        int count = 0;
        bool allowed = false;
        var command = new DebouncedAsyncDelegateCommand<string>(
            async (s, ct) => { await Task.Yield(); Interlocked.Increment(ref count); },
            s => allowed,
            TimeSpan.FromMilliseconds(20));

        Assert.False(((ICommand)command).CanExecute("x"));
        ((ICommand)command).Execute("x");
        await Task.Delay(150);
        Assert.Equal(0, Volatile.Read(ref count));

        allowed = true;
        ((ICommand)command).Execute("x");
        await Task.Delay(300);
        Assert.Equal(1, Volatile.Read(ref count));
    }
}

public partial class OptionsGeneratedViewModel : TestViewModel
{
    public int Filtered;
    public int Scrolled;
    public string? LastSearch;
    public bool Allowed { get; set; } = true;

    [Command(DebounceMs = 30)]
    private void Filter() => Filtered++;

    [Command(ThrottleMs = 5000, ThrottleTrailing = false)]
    private void Scroll(double? offset) => Scrolled++;

    [Command(DebounceMs = 30, MaxWaitMs = 500, CanExecute = nameof(Allowed), Concurrency = ConcurrencyMode.CancelPrevious)]
    private async Task SearchAsync(string query, CancellationToken ct)
    {
        await Task.Yield();
        LastSearch = query;
    }

    [Command(ThrottleMs = 100, ThrottleTrailing = true)]
    private Task PingAsync() => Task.CompletedTask;
}

public partial class OuterGeneratedViewModel
{
    public partial class Inner
    {
        public int Pings;

        [Command]
        private void Ping() => Pings++;
    }

    public partial class Deeper<T>
    {
        public partial class Leaf
        {
            public int Hits;

            [Command]
            private async Task HitAsync() { await Task.Yield(); Hits++; }
        }
    }
}

public partial record RecordGeneratedViewModel
{
    public int Done;

    [Command]
    private void Do() => Done++;
}

public class GeneratorOptionsTests
{
    [Fact]
    public async Task Debounce_CreatesDebouncedCommand_AndBehavesAsDebounce()
    {
        var vm = new OptionsGeneratedViewModel();
        Assert.IsType<DebouncedDelegateCommand>(vm.FilterCommand);

        ((ICommand)vm.FilterCommand).Execute(null);
        ((ICommand)vm.FilterCommand).Execute(null);
        ((ICommand)vm.FilterCommand).Execute(null);
        await Task.Delay(250);

        Assert.Equal(1, vm.Filtered);
    }

    [Fact]
    public void Throttle_CreatesThrottledCommand()
    {
        var vm = new OptionsGeneratedViewModel();
        Assert.IsType<ThrottledDelegateCommand<double?>>(vm.ScrollCommand);

        ((ICommand)vm.ScrollCommand).Execute(1.0);
        ((ICommand)vm.ScrollCommand).Execute(2.0);

        Assert.Equal(1, vm.Scrolled);
    }

    [Fact]
    public async Task AsyncDebounce_WithCanExecuteAndConcurrency()
    {
        var vm = new OptionsGeneratedViewModel();
        Assert.IsType<DebouncedAsyncDelegateCommand<string>>(vm.SearchCommand);
        Assert.Equal(ConcurrencyMode.CancelPrevious, vm.SearchCommand.Concurrency);

        ((ICommand)vm.SearchCommand).Execute("a");
        ((ICommand)vm.SearchCommand).Execute("b");
        await Task.Delay(300);

        Assert.Equal("b", vm.LastSearch);
    }

    [Fact]
    public void AsyncThrottle_CreatesThrottledAsyncCommand()
    {
        var vm = new OptionsGeneratedViewModel();
        Assert.IsType<ThrottledAsyncDelegateCommand>(vm.PingCommand);
    }

    [Fact]
    public void NestedPartialClass_IsSupported()
    {
        var inner = new OuterGeneratedViewModel.Inner();
        ((ICommand)inner.PingCommand).Execute(null);

        Assert.Equal(1, inner.Pings);
    }

    [Fact]
    public async Task NestedGenericPartialClass_IsSupported()
    {
        var leaf = new OuterGeneratedViewModel.Deeper<int>.Leaf();
        await leaf.HitCommand.ExecuteAsync();

        Assert.Equal(1, leaf.Hits);
    }

    [Fact]
    public void PartialRecord_IsSupported()
    {
        var vm = new RecordGeneratedViewModel();
        ((ICommand)vm.DoCommand).Execute(null);

        Assert.Equal(1, vm.Done);
    }
}

public class EventBindingContextTests
{
    private static Button Bind(DelegateCommand<object> command)
    {
        var button = new Button();
        EventBinding.SetEventName(button, "Click");
        EventBinding.SetCommand(button, command);
        return button;
    }

    [Fact]
    public void PassContext_PassesSenderArgsAndParameter()
    {
        Sta.Run(() =>
        {
            object? received = null;
            var button = Bind(new DelegateCommand<object>(p => received = p));
            EventBinding.SetCommandParameter(button, "payload");
            EventBinding.SetPassContext(button, true);

            button.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));

            var context = Assert.IsType<EventContext>(received);
            Assert.Same(button, context.Sender);
            Assert.IsType<System.Windows.RoutedEventArgs>(context.EventArgs);
            Assert.Equal("payload", context.Parameter);
        });
    }

    [Fact]
    public void PassContext_HasPriorityOverPassEventArgsAndSender()
    {
        Sta.Run(() =>
        {
            object? received = null;
            var button = Bind(new DelegateCommand<object>(p => received = p));
            EventBinding.SetPassEventArgs(button, true);
            EventBinding.SetPassSender(button, true);
            EventBinding.SetPassContext(button, true);

            button.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));

            Assert.IsType<EventContext>(received);
        });
    }

    [Fact]
    public void DelegateEventFilter_BlocksAndAllows()
    {
        Sta.Run(() =>
        {
            int count = 0;
            bool allow = false;
            var button = Bind(new DelegateCommand<object>(_ => count++));
            EventBinding.SetFilter(button, new DelegateEventFilter((_, _) => allow));

            button.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(0, count);

            allow = true;
            button.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(1, count);
        });
    }
}
