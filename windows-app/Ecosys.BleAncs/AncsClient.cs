// AncsClient.cs
// Full production implementation of Apple Notification Center Service (ANCS) client
// for Windows BLE using WinRT BluetoothLE APIs.
//
// ANCS Spec: https://developer.apple.com/library/archive/documentation/CoreBluetooth/Reference/AppleNotificationCenterServiceSpecification/
//
// Author: Ecosys Project
// License: MIT

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace Ecosys.BleAncs
{
    // ─────────────────────────── Enumerations ───────────────────────────────

    public enum AncsActionId : byte
    {
        Positive = 0,
        Negative = 1,
        /// <summary>Not part of ANCS spec; mapped to Positive for dismiss.</summary>
        Dismiss   = 0,
    }

    [Flags]
    public enum AncsEventFlags : byte
    {
        Silent        = 1 << 0,
        Important     = 1 << 1,
        PreExisting   = 1 << 2,
        PositiveAction= 1 << 3,
        NegativeAction= 1 << 4,
    }

    public enum AncsEventId : byte
    {
        NotificationAdded    = 0,
        NotificationModified = 1,
        NotificationRemoved  = 2,
    }

    public enum AncsCategory : byte
    {
        Other               = 0,
        IncomingCall        = 1,
        MissedCall          = 2,
        Voicemail           = 3,
        Social              = 4,
        Schedule            = 5,
        Email               = 6,
        News                = 7,
        HealthAndFitness    = 8,
        BusinessAndFinance  = 9,
        Location            = 10,
        Entertainment       = 11,
    }

    // ─────────────────────────── Attribute IDs ──────────────────────────────

    internal enum AncsNotificationAttributeId : byte
    {
        AppIdentifier    = 0,
        Title            = 1,   // max 256
        Subtitle         = 2,   // max 256
        Message          = 3,   // max 2048
        MessageSize      = 4,
        Date             = 5,
        PositiveActionLabel = 6,
        NegativeActionLabel = 7,
    }

    // ─────────────────────────── Payload Model ──────────────────────────────

    public sealed class AncsNotification
    {
        public uint              NotificationUid   { get; init; }
        public byte              EventFlags        { get; init; }
        public AncsCategory      Category          { get; init; }
        public AncsEventId       EventId           { get; init; }
        public string            AppId             { get; set; } = string.Empty;
        public string            Title             { get; set; } = string.Empty;
        public string            Subtitle          { get; set; } = string.Empty;
        public string            Message           { get; set; } = string.Empty;
        public DateTime          EventDate         { get; set; }
        public bool              HasPositiveAction => (EventFlags & (byte)AncsEventFlags.PositiveAction) != 0;
        public bool              HasNegativeAction => (EventFlags & (byte)AncsEventFlags.NegativeAction) != 0;
        public string?           PositiveActionLabel { get; set; }
        public string?           NegativeActionLabel { get; set; }
    }

    // ─────────────────────────── Main Client ────────────────────────────────

    /// <summary>
    /// Full ANCS BLE client.  Call <see cref="StartAsync"/> to begin scanning,
    /// subscribe to <see cref="OnNotificationReceived"/> to receive iOS
    /// notifications, and call <see cref="PerformActionAsync"/> to respond.
    /// </summary>
    public sealed class AncsClient : IDisposable
    {
        // ── ANCS UUIDs ──────────────────────────────────────────────────────
        public static readonly Guid AncsServiceUuid           = Guid.Parse("7905F431-B5CE-4E99-A40F-4B1E122D00D0");
        public static readonly Guid NotificationSourceUuid    = Guid.Parse("9FBF120D-6301-42D9-8C58-25E699A21DBD");
        public static readonly Guid ControlPointUuid          = Guid.Parse("69D1D8F3-45E1-49A8-9821-9BBDFDAAD9D9");
        public static readonly Guid DataSourceUuid            = Guid.Parse("22EAC6E9-24D6-4BB5-BE44-B36ACE7C7BFB");

        // ── State ────────────────────────────────────────────────────────────
        private BluetoothLEAdvertisementWatcher?         _watcher;
        private BluetoothLEDevice?                       _device;
        private GattCharacteristic?                      _notificationSource;
        private GattCharacteristic?                      _controlPoint;
        private GattCharacteristic?                      _dataSource;

        private string                                   _targetDeviceName = string.Empty;
        private ulong                                    _targetBluetoothAddress;
        private bool                                     _hasTargetAddress;
        private bool                                     _running;
        private CancellationTokenSource                  _cts = new();

        // ── Data Source buffering (reassembly) ───────────────────────────────
        // The Data Source sends multi-packet responses; we buffer per UID.
        private readonly ConcurrentDictionary<uint, DataSourceBuffer> _dsBuffers = new();

        // ── Events ───────────────────────────────────────────────────────────
        public event EventHandler<AncsNotification>? OnNotificationReceived;
        public event EventHandler<string>?           OnStatusChanged;

        // ─────────────────────────────────────────────────────────────────────

        public async Task StartAsync(string deviceName)
        {
            if (_running) return;
            _running = true;
            _targetDeviceName = deviceName;
            _cts = new CancellationTokenSource();

            // 1. Check already-paired Windows Bluetooth LE devices first (works even with custom iPhone names!)
            if (await TryConnectPairedDevicesAsync(_cts.Token))
                return;

            RaiseStatus($"[ANCS] Scanning for '{deviceName}' or paired iPhone…");
            await ScanAndConnectAsync(_cts.Token);
        }

        private async Task<bool> TryConnectPairedDevicesAsync(CancellationToken ct)
        {
            try
            {
                var selector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
                var pairedDevices = await DeviceInformation.FindAllAsync(selector);
                foreach (var info in pairedDevices)
                {
                    if (ct.IsCancellationRequested) return false;
                    using var candidate = await BluetoothLEDevice.FromIdAsync(info.Id);
                    if (candidate is null) continue;

                    var services = await candidate.GetGattServicesForUuidAsync(AncsServiceUuid, BluetoothCacheMode.Uncached);
                    if (services.Status == GattCommunicationStatus.Success && services.Services.Count > 0)
                    {
                        _targetBluetoothAddress = candidate.BluetoothAddress;
                        _hasTargetAddress = true;
                        RaiseStatus($"[ANCS] Found paired iPhone '{candidate.Name}'. Subscribing…");
                        if (await ConnectAndSubscribeAsync(candidate.BluetoothAddress, ct))
                            return true;
                    }
                }
            }
            catch (Exception ex)
            {
                RaiseStatus($"[ANCS] Paired device check: {ex.Message}");
            }
            return false;
        }

        public async Task StopAsync()
        {
            _running = false;
            await _cts.CancelAsync();
            Cleanup();
            RaiseStatus("[ANCS] Stopped.");
        }

        // ── Scanning ─────────────────────────────────────────────────────────

        private Task ScanAndConnectAsync(CancellationToken ct)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            _watcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Active
            };

            // We only care about devices advertising the ANCS service,
            // but iOS only advertises it after pairing, so we scan for name.
            _watcher.Received += async (_, args) =>
            {
                try
                {
                    // Match by previously stored address (reconnect) OR by local name
                    bool matched = false;
                    if (_hasTargetAddress && args.BluetoothAddress == _targetBluetoothAddress)
                    {
                        matched = true;
                    }
                    else if (!string.IsNullOrWhiteSpace(args.Advertisement.LocalName) &&
                             (args.Advertisement.LocalName.Equals(_targetDeviceName, StringComparison.OrdinalIgnoreCase) ||
                              args.Advertisement.LocalName.Contains("iPhone", StringComparison.OrdinalIgnoreCase)))
                    {
                        matched = true;
                        _targetBluetoothAddress = args.BluetoothAddress;
                        _hasTargetAddress = true;
                    }

                    if (!matched || ct.IsCancellationRequested) return;

                    _watcher!.Stop();
                    RaiseStatus($"[ANCS] Found device at {args.BluetoothAddress:X12}. Connecting…");

                    bool ok = await ConnectAndSubscribeAsync(args.BluetoothAddress, ct);
                    if (ok) tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    RaiseStatus($"[ANCS] Error during scan callback: {ex.Message}");
                }
            };

            _watcher.Stopped += (_, _) =>
            {
                // Watcher stopped unexpectedly (e.g. BT adapter off)
                RaiseStatus("[ANCS] BLE watcher stopped.");
            };

            ct.Register(() =>
            {
                _watcher?.Stop();
                tcs.TrySetCanceled();
            });

            _watcher.Start();
            return tcs.Task;
        }

        // ── Connection & GATT Discovery ──────────────────────────────────────

        private async Task<bool> ConnectAndSubscribeAsync(ulong address, CancellationToken ct)
        {
            try
            {
                _device = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
                if (_device == null)
                {
                    RaiseStatus("[ANCS] Could not create BLE device object.");
                    return false;
                }

                _device.ConnectionStatusChanged += OnDeviceConnectionStatusChanged;

                // ── Discover ANCS service ────────────────────────────────────
                var serviceResult = await _device.GetGattServicesForUuidAsync(AncsServiceUuid,
                    BluetoothCacheMode.Uncached);

                if (serviceResult.Status != GattCommunicationStatus.Success ||
                    serviceResult.Services.Count == 0)
                {
                    RaiseStatus("[ANCS] ANCS service not found. Is the device paired?");
                    return false;
                }

                var service = serviceResult.Services[0];

                // ── Get characteristics ──────────────────────────────────────
                _notificationSource = await GetCharacteristicAsync(service, NotificationSourceUuid);
                _controlPoint       = await GetCharacteristicAsync(service, ControlPointUuid);
                _dataSource         = await GetCharacteristicAsync(service, DataSourceUuid);

                if (_notificationSource == null || _controlPoint == null || _dataSource == null)
                {
                    RaiseStatus("[ANCS] One or more ANCS characteristics not found.");
                    return false;
                }

                // ── Subscribe to Notification Source ─────────────────────────
                var nsStatus = await _notificationSource.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify);
                if (nsStatus != GattCommunicationStatus.Success)
                {
                    RaiseStatus($"[ANCS] Failed to subscribe to Notification Source: {nsStatus}");
                    return false;
                }
                _notificationSource.ValueChanged += OnNotificationSourceValueChanged;

                // ── Subscribe to Data Source ─────────────────────────────────
                var dsStatus = await _dataSource.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify);
                if (dsStatus != GattCommunicationStatus.Success)
                {
                    RaiseStatus($"[ANCS] Failed to subscribe to Data Source: {dsStatus}");
                    return false;
                }
                _dataSource.ValueChanged += OnDataSourceValueChanged;

                RaiseStatus("[ANCS] Connected and subscribed. Waiting for iOS notifications…");
                return true;
            }
            catch (Exception ex)
            {
                RaiseStatus($"[ANCS] ConnectAndSubscribeAsync error: {ex.Message}");
                return false;
            }
        }

        private static async Task<GattCharacteristic?> GetCharacteristicAsync(
            GattDeviceService service, Guid uuid)
        {
            var result = await service.GetCharacteristicsForUuidAsync(uuid,
                BluetoothCacheMode.Uncached);
            return result.Status == GattCommunicationStatus.Success && result.Characteristics.Count > 0
                ? result.Characteristics[0]
                : null;
        }

        // ── Auto-reconnect ───────────────────────────────────────────────────

        private void OnDeviceConnectionStatusChanged(BluetoothLEDevice sender, object args)
        {
            RaiseStatus($"[ANCS] Connection status: {sender.ConnectionStatus}");

            if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected && _running)
            {
                // Unsubscribe old handlers
                if (_notificationSource != null)
                    _notificationSource.ValueChanged -= OnNotificationSourceValueChanged;
                if (_dataSource != null)
                    _dataSource.ValueChanged -= OnDataSourceValueChanged;

                _notificationSource = null;
                _controlPoint       = null;
                _dataSource         = null;

                _ = ReconnectLoopAsync(_cts.Token);
            }
        }

        private async Task ReconnectLoopAsync(CancellationToken ct)
        {
            int delay = 2_000;
            while (_running && !ct.IsCancellationRequested)
            {
                RaiseStatus($"[ANCS] Reconnecting in {delay / 1000}s…");
                try { await Task.Delay(delay, ct); }
                catch (OperationCanceledException) { return; }

                // If we already know the BT address, attempt direct re-connect
                if (_hasTargetAddress)
                {
                    bool ok = await ConnectAndSubscribeAsync(_targetBluetoothAddress, ct);
                    if (ok) return;
                }
                else
                {
                    // Fall back to scan
                    await ScanAndConnectAsync(ct);
                    return;
                }

                delay = Math.Min(delay * 2, 30_000); // exponential back-off, cap 30s
            }
        }

        // ── Notification Source Handler ──────────────────────────────────────
        // Notification Source packet (8 bytes):
        //  [0]  EventID
        //  [1]  EventFlags
        //  [2]  CategoryID
        //  [3]  CategoryCount
        //  [4-7] NotificationUID (little-endian)

        private void OnNotificationSourceValueChanged(
            GattCharacteristic sender,
            GattValueChangedEventArgs args)
        {
            try
            {
                var reader = DataReader.FromBuffer(args.CharacteristicValue);
                reader.ByteOrder = ByteOrder.LittleEndian;

                if (args.CharacteristicValue.Length < 8) return;

                byte eventId       = reader.ReadByte();
                byte eventFlags    = reader.ReadByte();
                byte categoryId    = reader.ReadByte();
                byte categoryCount = reader.ReadByte();
                uint uid           = reader.ReadUInt32();

                var ev = (AncsEventId)eventId;

                // We only enrich Added/Modified (not Removed)
                if (ev == AncsEventId.NotificationRemoved)
                {
                    // Fire minimal notification
                    var removed = new AncsNotification
                    {
                        NotificationUid = uid,
                        EventId         = ev,
                        EventFlags      = eventFlags,
                        Category        = (AncsCategory)categoryId,
                    };
                    OnNotificationReceived?.Invoke(this, removed);
                    return;
                }

                // Request attributes via Control Point (Get Notification Attributes)
                // CommandID=0, UID(4), then list of attribute IDs with max lengths
                _ = RequestNotificationAttributesAsync(uid, eventId, eventFlags, categoryId);
            }
            catch (Exception ex)
            {
                RaiseStatus($"[ANCS] NS handler error: {ex.Message}");
            }
        }

        private async Task RequestNotificationAttributesAsync(
            uint uid, byte eventId, byte eventFlags, byte categoryId)
        {
            if (_controlPoint == null) return;

            // Build Get Notification Attributes command
            using var writer = new DataWriter();
            writer.ByteOrder = ByteOrder.LittleEndian;
            writer.WriteByte(0x00);  // CommandID = GetNotificationAttributes
            writer.WriteUInt32(uid);

            // AppIdentifier (no max length)
            writer.WriteByte((byte)AncsNotificationAttributeId.AppIdentifier);

            // Title (max 256)
            writer.WriteByte((byte)AncsNotificationAttributeId.Title);
            writer.WriteUInt16(256);

            // Subtitle (max 256)
            writer.WriteByte((byte)AncsNotificationAttributeId.Subtitle);
            writer.WriteUInt16(256);

            // Message (max 2048)
            writer.WriteByte((byte)AncsNotificationAttributeId.Message);
            writer.WriteUInt16(2048);

            // Date
            writer.WriteByte((byte)AncsNotificationAttributeId.Date);

            // Positive Action Label
            writer.WriteByte((byte)AncsNotificationAttributeId.PositiveActionLabel);
            writer.WriteUInt16(64);

            // Negative Action Label
            writer.WriteByte((byte)AncsNotificationAttributeId.NegativeActionLabel);
            writer.WriteUInt16(64);

            // Create buffer for this UID
            _dsBuffers[uid] = new DataSourceBuffer(uid, eventId, eventFlags, categoryId);

            var status = await _controlPoint.WriteValueAsync(writer.DetachBuffer(),
                GattWriteOption.WriteWithResponse);

            if (status != GattCommunicationStatus.Success)
                RaiseStatus($"[ANCS] WriteValueAsync failed: {status}");
        }

        // ── Data Source Handler ──────────────────────────────────────────────
        // Data Source response for GetNotificationAttributes (CommandID=0):
        //  [0]   CommandID (0x00)
        //  [1-4] NotificationUID (little-endian)
        //  Then repeated: [AttrID][Length(2 LE)][Value(Length bytes)]

        private void OnDataSourceValueChanged(
            GattCharacteristic sender,
            GattValueChangedEventArgs args)
        {
            try
            {
                var reader = DataReader.FromBuffer(args.CharacteristicValue);
                reader.ByteOrder = ByteOrder.LittleEndian;

                byte commandId = reader.ReadByte();
                if (commandId != 0x00) return; // Only handle GetNotificationAttributes

                uint uid = reader.ReadUInt32();

                if (!_dsBuffers.TryGetValue(uid, out var buf))
                    return;

                // Append remaining bytes
                uint remaining = reader.UnconsumedBufferLength;
                byte[] chunk = new byte[remaining];
                reader.ReadBytes(chunk);
                buf.Append(chunk);

                // Attempt to parse; it may span multiple packets
                if (buf.TryParse(out var notification))
                {
                    _dsBuffers.TryRemove(uid, out _);
                    OnNotificationReceived?.Invoke(this, notification!);
                }
            }
            catch (Exception ex)
            {
                RaiseStatus($"[ANCS] DS handler error: {ex.Message}");
            }
        }

        // ── Perform Action ───────────────────────────────────────────────────
        // Control Point: CommandID=2, UID(4), ActionID(1)

        public async Task PerformActionAsync(uint notificationUid, AncsActionId action)
        {
            if (_controlPoint == null)
                throw new InvalidOperationException("Not connected.");

            using var writer = new DataWriter();
            writer.ByteOrder = ByteOrder.LittleEndian;
            writer.WriteByte(0x02);  // CommandID = PerformNotificationAction
            writer.WriteUInt32(notificationUid);
            writer.WriteByte((byte)action);

            var status = await _controlPoint.WriteValueAsync(writer.DetachBuffer(),
                GattWriteOption.WriteWithResponse);

            if (status != GattCommunicationStatus.Success)
                throw new InvalidOperationException($"PerformAction failed: {status}");
        }

        // ── Cleanup ──────────────────────────────────────────────────────────

        private void Cleanup()
        {
            if (_notificationSource != null)
            {
                _notificationSource.ValueChanged -= OnNotificationSourceValueChanged;
                _notificationSource = null;
            }
            if (_dataSource != null)
            {
                _dataSource.ValueChanged -= OnDataSourceValueChanged;
                _dataSource = null;
            }
            _controlPoint = null;

            if (_device != null)
            {
                _device.ConnectionStatusChanged -= OnDeviceConnectionStatusChanged;
                _device.Dispose();
                _device = null;
            }

            _watcher?.Stop();
            _watcher = null;
        }

        private void RaiseStatus(string msg)
        {
            OnStatusChanged?.Invoke(this, msg);
        }

        public void Dispose()
        {
            _cts.Cancel();
            Cleanup();
            _cts.Dispose();
        }
    }

    // ─────────────────────────── Internal Buffer ─────────────────────────────

    /// <summary>
    /// Accumulates Data Source packets for a single notification UID
    /// and parses the attribute list once complete.
    /// </summary>
    internal sealed class DataSourceBuffer
    {
        private readonly uint   _uid;
        private readonly byte   _eventId;
        private readonly byte   _eventFlags;
        private readonly byte   _categoryId;
        private readonly List<byte> _bytes = new();

        public DataSourceBuffer(uint uid, byte eventId, byte eventFlags, byte categoryId)
        {
            _uid        = uid;
            _eventId    = eventId;
            _eventFlags = eventFlags;
            _categoryId = categoryId;
        }

        public void Append(byte[] chunk) => _bytes.AddRange(chunk);

        /// <summary>
        /// Attempts to parse accumulated bytes into a complete AncsNotification.
        /// Returns false if more data is needed.
        /// </summary>
        public bool TryParse(out AncsNotification? notification)
        {
            notification = null;
            int pos      = 0;
            byte[] data  = _bytes.ToArray();

            var result = new AncsNotification
            {
                NotificationUid = _uid,
                EventId         = (AncsEventId)_eventId,
                EventFlags      = _eventFlags,
                Category        = (AncsCategory)_categoryId,
            };

            while (pos < data.Length)
            {
                if (pos + 3 > data.Length) return false; // Need attr id + 2-byte length

                byte attrId = data[pos++];
                ushort len  = BitConverter.ToUInt16(data, pos); pos += 2;

                if (pos + len > data.Length) return false; // Not enough data yet

                string value = Encoding.UTF8.GetString(data, pos, len);
                pos += len;

                switch ((AncsNotificationAttributeId)attrId)
                {
                    case AncsNotificationAttributeId.AppIdentifier:
                        result.AppId = value;
                        break;
                    case AncsNotificationAttributeId.Title:
                        result.Title = value;
                        break;
                    case AncsNotificationAttributeId.Subtitle:
                        result.Subtitle = value;
                        break;
                    case AncsNotificationAttributeId.Message:
                        result.Message = value;
                        break;
                    case AncsNotificationAttributeId.Date:
                        // Format: "YYYYMMDDTHHmmSS"
                        if (DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss",
                            null, System.Globalization.DateTimeStyles.None, out var dt))
                        {
                            result.EventDate = dt;
                        }
                        break;
                    case AncsNotificationAttributeId.PositiveActionLabel:
                        result.PositiveActionLabel = value;
                        break;
                    case AncsNotificationAttributeId.NegativeActionLabel:
                        result.NegativeActionLabel = value;
                        break;
                }
            }

            notification = result;
            return true;
        }
    }
}
