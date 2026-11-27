using System.Security.Cryptography;
using System.Text.Json;
using Ecosys.Core.Crypto;
using Ecosys.Core.Pairing;
using Ecosys.Core.Protocol;
using Ecosys.Core.Trust;

namespace Ecosys.Core.Services;

/// <summary>
/// High-level pairing manager wrapping X25519 QR generation and DPAPI-backed TrustedDeviceStore.
/// </summary>
public sealed class PairingManager
{
    private readonly TrustedDeviceStore _store;
    private (byte[] PrivateKey, byte[] PublicKey)? _ephemeralKeys;
    private readonly string _localDeviceId = Guid.NewGuid().ToString("D");

    public PairingManager()
    {
        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Ecosys",
            "trusted_devices.dat");
        _store = new TrustedDeviceStore(appData);
    }

    public TrustedDevice? PairedDevice => _store.ListAsync().GetAwaiter().GetResult().FirstOrDefault(d => !d.IsRevoked);
    public bool IsPaired => PairedDevice is not null;

    public string GenerateQrPayload(string? deviceName = null, int port = 53318)
    {
        var kp = EcosysCrypto.GenerateX25519KeyPair();
        _ephemeralKeys = (kp.PrivateKey, kp.PublicKey);
        var code = RandomNumberGenerator.GetInt32(100000, 999999).ToString("D6");
        var payload = new PairingQrPayload(
            Version: PairingQrPayload.CurrentVersion,
            DeviceId: _localDeviceId,
            DeviceName: deviceName ?? Environment.MachineName,
            Port: port,
            PublicKey: kp.PublicKey,
            PairingCode: code);
        return payload.ToUriString();
    }

    public byte[]? GetCurrentSharedKey() => PairedDevice?.SessionKey;

    public async Task SavePairedDeviceAsync(string deviceId, string deviceName, byte[] peerPublicKey)
    {
        var priv = _ephemeralKeys?.PrivateKey ?? EcosysCrypto.GenerateX25519KeyPair().PrivateKey;
        var shared = EcosysCrypto.ComputeX25519SharedSecret(priv, peerPublicKey);
        await _store.UpsertAsync(new TrustedDevice(
            DeviceId: deviceId,
            DeviceName: deviceName,
            Platform: "iOS",
            PeerPublicKey: peerPublicKey,
            SessionKey: shared,
            AutoAcceptTransfers: true,
            IsRevoked: false,
            PairedAtUtc: DateTimeOffset.UtcNow));
    }

    public void RevokePairing()
    {
        var devices = _store.ListAsync().GetAwaiter().GetResult();
        foreach (var d in devices)
            _store.RevokeAsync(d.DeviceId).GetAwaiter().GetResult();
    }
}

/// <summary>
/// Clipboard synchronization coordinator over Ecosys WebSocket envelope.
/// </summary>
public sealed class ClipboardSyncService
{
    public event EventHandler<ClipboardSyncPayload>? RemoteClipboardReceived;
    public event EventHandler<string>? OutboundClipboardRequested;

    public string? LastText { get; private set; }
    public bool IsRunning { get; private set; }

    public void Start() => IsRunning = true;
    public void Stop() => IsRunning = false;

    public void PushToPeer(string text, string? imageBase64 = null)
    {
        LastText = text;
        var payload = new ClipboardSyncPayload(
            ChangeId: Guid.NewGuid().ToString("N"),
            ContentType: imageBase64 is null ? "text/plain" : "image/png",
            Text: text,
            DataB64: imageBase64,
            OriginDeviceId: Environment.MachineName,
            CreatedAtMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        OutboundClipboardRequested?.Invoke(this, JsonSerializer.Serialize(payload, ProtocolJson.Options));
    }

    public void HandleIncoming(ClipboardSyncPayload payload)
    {
        LastText = payload.Text;
        RemoteClipboardReceived?.Invoke(this, payload);
    }
}

/// <summary>
/// Bidirectional Focus Mode / Do Not Disturb sync coordinator.
/// </summary>
public sealed class FocusStateService
{
    public bool IsFocusActive { get; private set; }
    public string FocusName { get; private set; } = "Do Not Disturb";
    public bool SyncEnabled { get; set; } = true;

    public event EventHandler<FocusSyncPayload>? FocusChanged;

    public void Start() { }
    public void Stop() { }

    public void SetRemoteFocus(bool active, string focusName)
    {
        IsFocusActive = active;
        FocusName = focusName;
        FocusChanged?.Invoke(this, new FocusSyncPayload(
            Enabled: active,
            ModeName: focusName,
            Source: Environment.MachineName,
            UpdatedAtMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
    }
}
