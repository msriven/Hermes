using System.Windows;
using System.Windows.Input;

namespace Hermes.PackageSmoke;

public partial class SmokeWindow : Window
{
    public SmokeWindow()
    {
        InitializeComponent();
        DataContext = new SmokeViewModel();
    }
}

public partial class SmokeViewModel
{
    [Command(IncludeCancelCommand = true)]
    private async ValueTask RefreshAsync(CancellationToken token) => await Task.Delay(1, token);

    // Check both generated members through the compiler as well as exercising WPF markup compilation.
    public (ICommand Refresh, ICommand Cancel) Commands => (RefreshCommand, CancelRefreshCommand);
}
