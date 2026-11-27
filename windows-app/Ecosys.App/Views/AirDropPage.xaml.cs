using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using QRCoder;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Ecosys.AirDrop;

namespace Ecosys.App.Views;

public sealed class TransferItemModel
{
    public string FileName { get; init; } = string.Empty;
    public string StatusText { get; set; } = "Sending…";
    public double Progress { get; set; }
}

public sealed partial class AirDropPage : Page
{
    private readonly AirDropClient _client = new();

    public AirDropPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        TransfersList.ItemsSource = App.TransferHistory;
        RefreshPortalQr();
        SaveFolderText.Text = $"Saved to: {App.AirDropServer.DownloadFolder} (Photos / Videos / Documents / Files)";
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        RefreshPortalQr();
        SaveFolderText.Text = $"Saved to: {App.AirDropServer.DownloadFolder} (Photos / Videos / Documents / Files)";
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        System.Diagnostics.Process.Start("explorer.exe", App.AirDropServer.DownloadFolder);
    }

    private void RefreshPortalQr()
    {
        var url = App.AirDropServer.GetZeroAppPortalUrl();
        PortalUrlText.Text = url;

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(6);
        var bmp = new BitmapImage();
        using var ms = new MemoryStream(png);
        bmp.SetSource(ms.AsRandomAccessStream());
        PortalQrImage.Source = bmp;
    }

    private void CopyShortcutUrl_Click(object sender, RoutedEventArgs e)
    {
        var url = App.AirDropServer.GetShortcutUploadUrl();
        var pkg = new DataPackage();
        pkg.SetText(url);
        Clipboard.SetContent(pkg);
        ShortcutStatusText.Text = $"Copied Share Sheet POST URL: {url}";
    }

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void DropZone_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        foreach (var item in items.OfType<StorageFile>())
        {
            await SendFileToPairedIPhoneAsync(item.Path);
        }
    }

    private async void BrowseFiles_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindowInstance);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var files = await picker.PickMultipleFilesAsync();
        foreach (var file in files)
        {
            await SendFileToPairedIPhoneAsync(file.Path);
        }
    }

    private async Task SendFileToPairedIPhoneAsync(string filePath)
    {
        var staged = App.AirDropServer.StageFileForPhone(filePath);
        var entry = new TransferItemModel
        {
            FileName = staged.FileName,
            StatusText = "Ready in Zero-App Safari Portal",
            Progress = 100
        };
        App.TransferHistory.Insert(0, entry);
        App.LogActivity("\uE8B7", $"Staged {staged.FileName}", "Available in Zero-App Safari Portal");

        var key = App.PairingManager.GetCurrentSharedKey();
        if (key is { Length: 32 } && App.DiscoveredIPhoneHost is { } host)
        {
            try
            {
                entry.StatusText = "Encrypting & sending to iPhone…";
                entry.Progress = 0;
                var progress = new Progress<double>(p => DispatcherQueue.TryEnqueue(() => entry.Progress = p));
                var ok = await _client.SendFileAsync(filePath, host, 53317, progress, sessionKey: key);
                entry.StatusText = ok ? "Sent to iPhone ✓" : "Ready in Safari Portal";
                entry.Progress = 100;
            }
            catch
            {
                entry.StatusText = "Ready in Zero-App Safari Portal";
                entry.Progress = 100;
            }
        }
    }
}
