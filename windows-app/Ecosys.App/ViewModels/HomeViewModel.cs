using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using Windows.UI;

namespace Ecosys.App.ViewModels;

public sealed record RecentActivityItem(string Glyph, string Title, string Subtitle, string TimeAgo);

public partial class HomeViewModel : ObservableObject
{
    [ObservableProperty] private string _deviceName = "iPhone (Zero-App & Paired Mode)";
    [ObservableProperty] private string _connectionBadgeText = "Standby";
    [ObservableProperty] private Brush _statusDotBrush = new SolidColorBrush(Color.FromArgb(255, 255, 159, 10));
    [ObservableProperty] private bool _isPaired;
    [ObservableProperty] private string _lastSyncText = "Zero-App Safari AirDrop & BLE ANCS active";
    [ObservableProperty] private BitmapImage? _qrCodeImage;

    public ObservableCollection<RecentActivityItem> RecentActivities => App.ActivityLog;

    public void RefreshState()
    {
        var paired = App.PairingManager.PairedDevice;
        IsPaired = paired is not null;

        bool lanUp = App.WebSocketServer.ConnectedClientCount > 0;
        bool ancsUp = App.IsAncsConnected;

        if (paired is not null)
        {
            DeviceName = paired.DeviceName;
            LastSyncText = lanUp ? "Connected via encrypted LAN WebSocket" : App.AncsStatusText;
        }
        else
        {
            DeviceName = "iPhone (Zero-App Ready)";
            LastSyncText = App.AncsStatusText;
            if (QrCodeImage is null) GenerateQrCode();
        }

        if (lanUp || ancsUp)
        {
            StatusDotBrush = new SolidColorBrush(Color.FromArgb(255, 48, 209, 88));
            ConnectionBadgeText = lanUp && ancsUp ? "LAN + BLE Active" : (lanUp ? "LAN Active" : "BLE ANCS Active");
        }
        else
        {
            StatusDotBrush = new SolidColorBrush(Color.FromArgb(255, 255, 159, 10));
            ConnectionBadgeText = "Standby";
        }
    }

    public void GenerateQrCode()
    {
        var payload = App.PairingManager.GenerateQrPayload();
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var pngQr = new PngByteQRCode(data);
        var bytes = pngQr.GetGraphic(8);

        var bmp = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        bmp.SetSource(ms.AsRandomAccessStream());
        QrCodeImage = bmp;
    }

    [RelayCommand]
    private void OpenAirDrop() => App.MainWindowInstance?.NavigateTo("AirDrop");

    [RelayCommand]
    private void OpenMirror() => App.MainWindowInstance?.NavigateTo("Mirror");

    [RelayCommand]
    private void OpenClipboard() => App.MainWindowInstance?.NavigateTo("Clipboard");

    [RelayCommand]
    private void OpenNotifications() => App.MainWindowInstance?.NavigateTo("Notifications");
}
