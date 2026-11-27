using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace Ecosys.App.Views;

public sealed partial class MirrorPage : Page
{
    private Windows.Foundation.Point? _lastPoint;

    public MirrorPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        App.AirPlayMirror.StatusMessage += (_, msg) =>
            DispatcherQueue.TryEnqueue(() => StatusText.Text = msg);
        App.AirPlayMirror.MirrorStateChanged += (_, running) =>
            DispatcherQueue.TryEnqueue(() => SyncUiState());
        App.BleHid.AdvertisingStateChanged += (_, _) =>
            DispatcherQueue.TryEnqueue(() => SyncUiState());

        KeyDown += MirrorPage_KeyDown;
        KeyUp += MirrorPage_KeyUp;
        SyncUiState();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SyncUiState();
    }

    private void SyncUiState()
    {
        bool mirrorOn = App.AirPlayMirror.IsRunning;
        bool hidOn = App.BleHid.IsAdvertising;

        ToggleMirrorBtn.Content = mirrorOn ? "Stop Mirroring" : "Start Mirroring & BLE Control";
        HidToggleBtn.IsChecked = hidOn;
        HidToggleBtn.Content = hidOn ? "BLE Mouse & Keyboard: ON" : "BLE Mouse & Keyboard: OFF";

        if (!mirrorOn && string.IsNullOrWhiteSpace(StatusText.Text))
            StatusText.Text = "Click 'Start Mirroring & BLE Control', then select 'Ecosys' in iPhone Control Center > Screen Mirroring.";
    }

    private async void ToggleMirror_Click(object sender, RoutedEventArgs e)
    {
        if (App.AirPlayMirror.IsRunning)
        {
            await App.AirPlayMirror.StopAsync();
            PlaceholderPanel.Visibility = Visibility.Visible;
        }
        else
        {
            await App.AirPlayMirror.StartAsync();
            if (!App.BleHid.IsAdvertising)
            {
                try { await App.BleHid.StartAsync(); }
                catch { }
            }
        }
        SyncUiState();
    }

    private async void ToggleHid_Click(object sender, RoutedEventArgs e)
    {
        if (App.BleHid.IsAdvertising)
        {
            App.BleHid.Stop();
        }
        else
        {
            try
            {
                await App.BleHid.StartAsync();
            }
            catch (Exception ex)
            {
                StatusText.Text = $"BLE HID unavailable: {ex.Message}";
            }
        }
        SyncUiState();
    }

    private async void MirrorSurface_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!App.BleHid.IsAdvertising) return;
        var pt = e.GetCurrentPoint(MirrorSurface).Position;
        if (_lastPoint is { } prev)
        {
            sbyte dx = (sbyte)Math.Clamp(pt.X - prev.X, -127, 127);
            sbyte dy = (sbyte)Math.Clamp(pt.Y - prev.Y, -127, 127);
            if (dx != 0 || dy != 0)
            {
                byte buttons = e.GetCurrentPoint(MirrorSurface).Properties.IsLeftButtonPressed ? (byte)1 : (byte)0;
                await App.BleHid.SendMouseReportAsync(buttons, dx, dy);
            }
        }
        _lastPoint = pt;
    }

    private async void MirrorSurface_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _lastPoint = e.GetCurrentPoint(MirrorSurface).Position;
        Focus(FocusState.Programmatic);
        if (App.BleHid.IsAdvertising)
            await App.BleHid.SendMouseReportAsync(1, 0, 0);
    }

    private async void MirrorSurface_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (App.BleHid.IsAdvertising)
            await App.BleHid.SendMouseReportAsync(0, 0, 0);
    }

    private async void MirrorPage_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!App.BleHid.IsAdvertising) return;
        byte hidCode = MapVirtualKeyToHidUsage(e.Key);
        if (hidCode != 0)
            await App.BleHid.SendKeyboardReportAsync(0x00, hidCode);
    }

    private async void MirrorPage_KeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (!App.BleHid.IsAdvertising) return;
        await App.BleHid.SendKeyReleaseAsync();
    }

    private static byte MapVirtualKeyToHidUsage(VirtualKey key) => key switch
    {
        >= VirtualKey.A and <= VirtualKey.Z => (byte)(0x04 + ((int)key - (int)VirtualKey.A)),
        >= VirtualKey.Number1 and <= VirtualKey.Number9 => (byte)(0x1E + ((int)key - (int)VirtualKey.Number1)),
        VirtualKey.Number0 => 0x27,
        VirtualKey.Enter => 0x28,
        VirtualKey.Escape => 0x29,
        VirtualKey.Back => 0x2A,
        VirtualKey.Tab => 0x2B,
        VirtualKey.Space => 0x2C,
        VirtualKey.Right => 0x4F,
        VirtualKey.Left => 0x50,
        VirtualKey.Down => 0x51,
        VirtualKey.Up => 0x52,
        _ => 0
    };
}
