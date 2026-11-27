using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Ecosys.AirDrop.Shell;

namespace Ecosys.App.Views;

public sealed partial class SettingsPage : Page
{
    private bool _loaded;

    public SettingsPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        Loaded += (_, _) => _loaded = true;
        RefreshInfo();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        RefreshInfo();
    }

    private void RefreshInfo()
    {
        var paired = App.PairingManager.PairedDevice;
        PairedInfoText.Text = paired is not null
            ? $"Paired with {paired.DeviceName} ({paired.DeviceId})"
            : "No iOS app paired yet (Zero-App BLE ANCS, AirPlay, and Safari AirDrop Portal work without pairing).";
        AutoAcceptToggle.IsOn = App.AirDropServer.AutoAcceptTrusted;
        AirDropFolderPathText.Text = $"Current folder: {App.AirDropServer.DownloadFolder}";
    }

    private async void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindowInstance);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            App.AirDropServer.SetDownloadFolder(folder.Path);
            AirDropFolderPathText.Text = $"Current folder: {App.AirDropServer.DownloadFolder}";
        }
    }

    private void OpenAirDropFolder_Click(object sender, RoutedEventArgs e)
    {
        System.Diagnostics.Process.Start("explorer.exe", App.AirDropServer.DownloadFolder);
    }

    private void RevokePairing_Click(object sender, RoutedEventArgs e)
    {
        App.PairingManager.RevokePairing();
        RefreshInfo();
    }

    private void AutoAccept_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        App.AirDropServer.AutoAcceptTrusted = AutoAcceptToggle.IsOn;
    }

    private void RegisterExplorer_Click(object sender, RoutedEventArgs e)
    {
        var exePath = Environment.ProcessPath ?? string.Empty;
        if (!string.IsNullOrEmpty(exePath))
        {
            EcosysContextMenu.RegisterContextMenu(exePath);
            PairedInfoText.Text = "Registered 'AirDrop to iPhone' in Windows Explorer right-click menu ✓";
        }
    }

    private void UnregisterExplorer_Click(object sender, RoutedEventArgs e)
    {
        EcosysContextMenu.UnregisterContextMenu();
        PairedInfoText.Text = "Removed 'AirDrop to iPhone' from Windows Explorer right-click menu.";
    }
}
