using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Ecosys.App.ViewModels;

namespace Ecosys.App.Views;

public sealed partial class HomePage : Page
{
    public HomeViewModel ViewModel { get; } = new();

    public HomePage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        App.StateUpdated += (_, _) => DispatcherQueue.TryEnqueue(Refresh);
        Refresh();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Refresh();
    }

    private void Refresh()
    {
        ViewModel.RefreshState();
        PairingCard.Visibility = ViewModel.IsPaired ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RegenerateQr_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.GenerateQrCode();
    }
}
