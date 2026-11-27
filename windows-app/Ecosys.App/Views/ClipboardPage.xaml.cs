using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Ecosys.Core.Protocol;

namespace Ecosys.App.Views;

public sealed partial class ClipboardPage : Page
{
    private bool _initializing = true;

    public ClipboardPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        FocusToggle.IsOn = App.FocusState.IsFocusActive;
        _initializing = false;
        UpdateStatus();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        bool hasPeer = App.PairingManager.GetCurrentSharedKey() is { Length: 32 } && App.WebSocketServer.ConnectedClientCount > 0;
        ClipboardStatusText.Text = hasPeer
            ? "Encrypted LAN bridge active — clipboard, handoff, and focus changes sync live."
            : "Requires paired iPhone with Ecosys iOS app open on your local Wi-Fi (pair via QR on Home).";
    }

    private async void PushClipboard_Click(object sender, RoutedEventArgs e)
    {
        var text = ClipboardInput.Text;
        if (string.IsNullOrWhiteSpace(text)) return;

        var key = App.PairingManager.GetCurrentSharedKey();
        if (key is not { Length: 32 })
        {
            ClipboardStatusText.Text = "Pair your iPhone on Home first to send encrypted clipboard updates.";
            return;
        }

        App.ClipboardSync.PushToPeer(text);
        var payload = new ClipboardSyncPayload(
            ChangeId: Guid.NewGuid().ToString("N"),
            ContentType: "text/plain",
            Text: text,
            DataB64: null,
            OriginDeviceId: Environment.MachineName,
            CreatedAtMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        var env = EcosysEnvelope.Seal(
            payload,
            Guid.NewGuid().ToString("D"),
            Environment.MachineName,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            EcosysMessageTypes.ClipboardSync,
            key);
        await App.WebSocketServer.BroadcastAsync(env);
        ClipboardStatusText.Text = "Pushed to iPhone ✓";
    }

    private async void LoadLocalClipboard_Click(object sender, RoutedEventArgs e)
    {
        var view = Clipboard.GetContent();
        if (view.Contains(StandardDataFormats.Text))
            ClipboardInput.Text = await view.GetTextAsync();
    }

    private async void HandoffUrl_Click(object sender, RoutedEventArgs e)
    {
        var url = HandoffUrlBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(url)) return;

        var key = App.PairingManager.GetCurrentSharedKey();
        if (key is not { Length: 32 })
        {
            ClipboardStatusText.Text = "Pair your iPhone on Home first to handoff URLs.";
            return;
        }

        var payload = new HandoffOpenPayload("url", url, null);
        var env = EcosysEnvelope.Seal(
            payload,
            Guid.NewGuid().ToString("D"),
            Environment.MachineName,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            EcosysMessageTypes.HandoffOpen,
            key);
        await App.WebSocketServer.BroadcastAsync(env);
        ClipboardStatusText.Text = $"Sent '{url}' to iPhone ✓";
    }

    private async void FocusToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        var active = FocusToggle.IsOn;
        App.FocusState.SetRemoteFocus(active, "Do Not Disturb");
        FocusStatusText.Text = active ? "Focus Mode: ON" : "Focus Mode: OFF";

        var key = App.PairingManager.GetCurrentSharedKey();
        if (key is not { Length: 32 }) return;

        var payload = new FocusSyncPayload(
            Enabled: active,
            ModeName: "Do Not Disturb",
            Source: Environment.MachineName,
            UpdatedAtMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        var env = EcosysEnvelope.Seal(
            payload,
            Guid.NewGuid().ToString("D"),
            Environment.MachineName,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            EcosysMessageTypes.FocusSync,
            key);
        await App.WebSocketServer.BroadcastAsync(env);
    }
}
