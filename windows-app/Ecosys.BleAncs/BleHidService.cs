using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace Ecosys.BleAncs;

/// <summary>
/// Windows BLE HID over GATT Profile (HOGP) peripheral exposing Keyboard + Mouse to iPhone
/// for iPhone Mirroring input control (adapted from abhishek-raj/windows-ble-hid architecture).
/// </summary>
public sealed class BleHidService : IAsyncDisposable
{
    private static readonly Guid HidServiceUuid = new("00001812-0000-1000-8000-00805f9b34fb");
    private static readonly Guid HidInformationUuid = new("00002a4a-0000-1000-8000-00805f9b34fb");
    private static readonly Guid ReportMapUuid = new("00002a4b-0000-1000-8000-00805f9b34fb");
    private static readonly Guid HidControlPointUuid = new("00002a4c-0000-1000-8000-00805f9b34fb");
    private static readonly Guid ReportUuid = new("00002a4d-0000-1000-8000-00805f9b34fb");
    private static readonly Guid ProtocolModeUuid = new("00002a4e-0000-1000-8000-00805f9b34fb");

    // Composite HID Report Descriptor: Report ID 1 = Keyboard, Report ID 2 = Mouse
    private static readonly byte[] CompositeReportMap =
    [
        // Keyboard (Report ID 1)
        0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01,
        0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02,
        0x95, 0x01, 0x75, 0x08, 0x81, 0x01,
        0x95, 0x06, 0x75, 0x08, 0x15, 0x00, 0x25, 0x65, 0x05, 0x07, 0x19, 0x00, 0x29, 0x65, 0x81, 0x00,
        0xC0,
        // Mouse (Report ID 2)
        0x05, 0x01, 0x09, 0x02, 0xA1, 0x01, 0x85, 0x02,
        0x09, 0x01, 0xA1, 0x00,
        0x05, 0x09, 0x19, 0x01, 0x29, 0x03, 0x15, 0x00, 0x25, 0x01, 0x95, 0x03, 0x75, 0x01, 0x81, 0x02,
        0x95, 0x01, 0x75, 0x05, 0x81, 0x01,
        0x05, 0x01, 0x09, 0x30, 0x09, 0x31, 0x09, 0x38, 0x15, 0x81, 0x25, 0x7F, 0x75, 0x08, 0x95, 0x03, 0x81, 0x06,
        0xC0, 0xC0
    ];

    private GattServiceProvider? _provider;
    private GattLocalCharacteristic? _keyboardReport;
    private GattLocalCharacteristic? _mouseReport;

    public bool IsAdvertising { get; private set; }
    public event EventHandler<bool>? AdvertisingStateChanged;

    public async Task StartAsync()
    {
        if (IsAdvertising) return;

        var result = await GattServiceProvider.CreateAsync(HidServiceUuid);
        if (result.Error != BluetoothError.Success)
            throw new InvalidOperationException($"BLE HID GATT service failed: {result.Error}");

        _provider = result.ServiceProvider;

        // HID Information (v1.11, country=0, flags=RemoteWake|NormallyConnectable)
        await _provider.Service.CreateCharacteristicAsync(HidInformationUuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read,
            StaticValue = ToBuffer([0x11, 0x01, 0x00, 0x03]),
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired
        });

        // Report Map
        await _provider.Service.CreateCharacteristicAsync(ReportMapUuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read,
            StaticValue = ToBuffer(CompositeReportMap),
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired
        });

        // Protocol Mode (Report Protocol = 1)
        await _provider.Service.CreateCharacteristicAsync(ProtocolModeUuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.WriteWithoutResponse,
            StaticValue = ToBuffer([0x01]),
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired
        });

        // Control Point
        await _provider.Service.CreateCharacteristicAsync(HidControlPointUuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.WriteWithoutResponse,
            WriteProtectionLevel = GattProtectionLevel.EncryptionRequired
        });

        // Keyboard Input Report (ID 1)
        var kbResult = await _provider.Service.CreateCharacteristicAsync(ReportUuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify,
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired
        });
        _keyboardReport = kbResult.Characteristic;

        // Mouse Input Report (ID 2)
        var mouseResult = await _provider.Service.CreateCharacteristicAsync(ReportUuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify,
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired
        });
        _mouseReport = mouseResult.Characteristic;

        _provider.StartAdvertising(new GattServiceProviderAdvertisingParameters
        {
            IsConnectable = true,
            IsDiscoverable = true
        });

        IsAdvertising = true;
        AdvertisingStateChanged?.Invoke(this, true);
    }

    public async Task SendKeyboardReportAsync(byte modifiers, byte keyCode)
    {
        if (_keyboardReport is null || !IsAdvertising) return;
        byte[] report = [0x01, modifiers, 0x00, keyCode, 0x00, 0x00, 0x00, 0x00, 0x00];
        await _keyboardReport.NotifyValueAsync(ToBuffer(report));
    }

    public async Task SendKeyReleaseAsync()
    {
        await SendKeyboardReportAsync(0x00, 0x00);
    }

    public async Task SendMouseReportAsync(byte buttons, sbyte deltaX, sbyte deltaY, sbyte wheel = 0)
    {
        if (_mouseReport is null || !IsAdvertising) return;
        byte[] report = [0x02, buttons, unchecked((byte)deltaX), unchecked((byte)deltaY), unchecked((byte)wheel)];
        await _mouseReport.NotifyValueAsync(ToBuffer(report));
    }

    public void Stop()
    {
        if (!IsAdvertising) return;
        _provider?.StopAdvertising();
        IsAdvertising = false;
        AdvertisingStateChanged?.Invoke(this, false);
    }

    private static IBuffer ToBuffer(byte[] bytes)
    {
        using var writer = new DataWriter();
        writer.WriteBytes(bytes);
        return writer.DetachBuffer();
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        return ValueTask.CompletedTask;
    }
}
