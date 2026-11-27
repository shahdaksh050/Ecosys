using System.Diagnostics;
using System.Net;
using System.Text;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;
using Ecosys.Core.Transport;

namespace Ecosys.BleAncs;

/// <summary>
/// Manages the embedded AirPlay 2 receiver (FDH2/UxPlay 1.74 CLI) + native Apple AirPlay BLE Beacon
/// so iPhone Control Center discovers 'Ecosys' immediately when Mirroring is ON and hides it when OFF.
/// </summary>
public sealed class AirPlayMirrorService : IAsyncDisposable
{
    private Process? _uxPlayProcess;
    private BluetoothLEAdvertisementPublisher? _blePublisher;

    public bool IsRunning => _uxPlayProcess is { HasExited: false };
    public string ServerName { get; set; } = "Ecosys";

    public event EventHandler<bool>? MirrorStateChanged;
    public event EventHandler<string>? StatusMessage;

    public static void CleanupOrphanedProcesses()
    {
        foreach (var procName in new[] { "uxplay", "uxplay-windows", "uxplay-bluetooth-beacon" })
        {
            foreach (var proc in Process.GetProcessesByName(procName))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                finally { proc.Dispose(); }
            }
        }
    }

    public async Task StartAsync(IntPtr hostWindowHandle = default, CancellationToken ct = default)
    {
        if (IsRunning) return;
        CleanupOrphanedProcesses();

        var nativeDir = Path.Combine(AppContext.BaseDirectory, "Native");
        var uxPlayExe = Path.Combine(nativeDir, "uxplay.exe");

        if (!File.Exists(uxPlayExe))
        {
            StatusMessage?.Invoke(this, "AirPlay receiver missing: place uxplay.exe in Native/ to enable Screen Mirroring.");
            MirrorStateChanged?.Invoke(this, false);
            return;
        }

        string homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string bleFile = Path.Combine(homeDir, ".uxplay.ble");
        try { if (File.Exists(bleFile)) File.Delete(bleFile); } catch { }

        string lanIp = MdnsService.GetLocalIpAddress();
        var psi = new ProcessStartInfo
        {
            FileName = uxPlayExe,
            Arguments = $"-n \"{ServerName}\" -nh -i {lanIp} -p -ble -as wasapisink -fps 60 -nohold -nofreeze",
            WorkingDirectory = nativeDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.Environment["HOME"] = homeDir;

        _uxPlayProcess = Process.Start(psi);
        if (_uxPlayProcess is not null)
        {
            _uxPlayProcess.EnableRaisingEvents = true;
            _uxPlayProcess.Exited += (_, _) =>
            {
                StopBleBeacon();
                MirrorStateChanged?.Invoke(this, false);
                StatusMessage?.Invoke(this, "AirPlay receiver stopped.");
            };
            _uxPlayProcess.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    Debug.WriteLine($"[UxPlay] {e.Data}");
            };
            _uxPlayProcess.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    Debug.WriteLine($"[UxPlay:err] {e.Data}");
            };
            _uxPlayProcess.BeginOutputReadLine();
            _uxPlayProcess.BeginErrorReadLine();

            // Wait briefly for UxPlay to write ~/.uxplay.ble (port 7000) and start native Apple AirPlay BLE beacon
            ushort airPlayPort = 7000;
            for (int i = 0; i < 15 && !ct.IsCancellationRequested; i++)
            {
                if (File.Exists(bleFile))
                {
                    try
                    {
                        var bytes = File.ReadAllBytes(bleFile);
                        if (bytes.Length >= 2)
                        {
                            airPlayPort = BitConverter.ToUInt16(bytes, 0);
                            break;
                        }
                    }
                    catch { }
                }
                await Task.Delay(150, ct);
            }

            StartBleBeacon(lanIp, airPlayPort);
            MirrorStateChanged?.Invoke(this, true);
            StatusMessage?.Invoke(this, $"AirPlay '{ServerName}' active ({lanIp}:{airPlayPort}) — open Control Center > Screen Mirroring on iPhone.");
        }
    }

    private void StartBleBeacon(string ipv4Str, ushort port)
    {
        StopBleBeacon();
        try
        {
            if (!IPAddress.TryParse(ipv4Str, out var ip)) return;
            var ipBytes = ip.GetAddressBytes();
            if (ipBytes.Length != 4) return;

            byte[] mfgPayload =
            [
                0x09, 0x08, 0x13, 0x30,
                ipBytes[0], ipBytes[1], ipBytes[2], ipBytes[3],
                (byte)(port >> 8), (byte)(port & 0xFF)
            ];

            using var writer = new DataWriter();
            writer.WriteBytes(mfgPayload);

            var mfg = new BluetoothLEManufacturerData
            {
                CompanyId = 0x004C,
                Data = writer.DetachBuffer()
            };

            var adv = new BluetoothLEAdvertisement();
            adv.ManufacturerData.Add(mfg);

            _blePublisher = new BluetoothLEAdvertisementPublisher(adv);
            _blePublisher.Start();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AirPlayBLE] Beacon error: {ex.Message}");
        }
    }

    private void StopBleBeacon()
    {
        if (_blePublisher is null) return;
        try { _blePublisher.Stop(); } catch { }
        _blePublisher = null;
    }

    public Task StopAsync()
    {
        StopBleBeacon();
        if (_uxPlayProcess is { HasExited: false })
        {
            try { _uxPlayProcess.Kill(entireProcessTree: true); } catch { }
        }
        _uxPlayProcess?.Dispose();
        _uxPlayProcess = null;
        CleanupOrphanedProcesses();
        MirrorStateChanged?.Invoke(this, false);
        StatusMessage?.Invoke(this, "AirPlay receiver stopped — hidden from Control Center.");
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}
