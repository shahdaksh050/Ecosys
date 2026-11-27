// MdnsService.cs — mDNS / Zeroconf service advertising and discovery for Ecosys.
// Uses the Zeroconf NuGet package (Heijden.Dns / ZeroconfResolver).

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

using Zeroconf;

namespace Ecosys.Core.Transport
{
    /// <summary>
    /// A peer found on the local network via mDNS.
    /// </summary>
    public sealed record DiscoveredDevice
    {
        /// <summary>Human-readable device name from the TXT record.</summary>
        public string DeviceName { get; init; } = string.Empty;

        /// <summary>IPv4 address of the peer.</summary>
        public string IpAddress { get; init; } = string.Empty;

        /// <summary>TCP port on which the peer's WebSocket server is listening.</summary>
        public int Port { get; init; }

        /// <summary>Base-64-encoded X25519 public key from the TXT record.</summary>
        public string PublicKeyBase64 { get; init; } = string.Empty;
    }

    /// <summary>
    /// Advertises the local Ecosys service over mDNS and discovers remote peers.
    /// Service type: <c>_ecosys._tcp.local.</c>
    /// </summary>
    public sealed class MdnsService : IDisposable
    {
        // ── Service type constants ───────────────────────────────────────────
        private const string ServiceType = "_ecosys._tcp.local.";

        // ── State ────────────────────────────────────────────────────────────
        private CancellationTokenSource? _cts;
        private Task? _discoveryTask;
        private bool _disposed;

        private Makaretu.Dns.ServiceDiscovery? _sd;
        private Makaretu.Dns.ServiceProfile? _profile;

        // ── Advertising ──────────────────────────────────────────────────────

        /// <summary>
        /// Begins advertising this device as an Ecosys peer on the local network.
        /// </summary>
        public Task StartAdvertisingAsync(
            string deviceName,
            int port,
            string publicKeyBase64 = "",
            CancellationToken ct = default)
        {
            ThrowIfDisposed();
            StopAdvertising();

            _profile = new Makaretu.Dns.ServiceProfile(deviceName, "_ecosys._tcp", (ushort)port);
            _profile.AddProperty("name", deviceName);
            _profile.AddProperty("pk", publicKeyBase64);
            _profile.AddProperty("v", "1");

            _sd = new Makaretu.Dns.ServiceDiscovery();
            _sd.Advertise(_profile);
            return Task.CompletedTask;
        }

        /// <summary>Synchronous façade over <see cref="StartAdvertisingAsync"/>.</summary>
        public void StartAdvertising(string deviceName, int port, string publicKeyBase64 = "")
            => StartAdvertisingAsync(deviceName, port, publicKeyBase64).GetAwaiter().GetResult();

        // ── Discovery ────────────────────────────────────────────────────────

        /// <summary>
        /// Begins continuous discovery of Ecosys peers.
        /// <paramref name="onFound"/> is called on the thread-pool for each newly found device.
        /// </summary>
        public void StartDiscovery(Action<DiscoveredDevice> onFound)
        {
            ThrowIfDisposed();
            StopDiscovery();

            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            _discoveryTask = Task.Run(
                () => DiscoveryLoopAsync(onFound, token), token);
        }

        private async Task DiscoveryLoopAsync(
            Action<DiscoveredDevice> onFound,
            CancellationToken ct)
        {
            // Keep a local set so we don't fire the callback for the same host repeatedly
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    IReadOnlyList<IZeroconfHost> results =
                        await ZeroconfResolver.ResolveAsync(ServiceType, cancellationToken: ct)
                                              .ConfigureAwait(false);

                    foreach (IZeroconfHost host in results)
                    {
                        if (ct.IsCancellationRequested) break;

                        // Zeroconf returns all services on the host; we only care about ours
                        if (!host.Services.TryGetValue(ServiceType, out IService? svc)) continue;

                        string key = $"{host.IPAddress}:{svc.Port}";
                        if (!seen.Add(key)) continue;   // already reported

                        // Extract TXT record values (Zeroconf stores them as Property sets)
                        string deviceName      = string.Empty;
                        string publicKeyBase64 = string.Empty;

                        foreach (var propSet in svc.Properties)
                        {
                            propSet.TryGetValue("name", out deviceName!);
                            propSet.TryGetValue("pk",   out publicKeyBase64!);
                        }

                        var device = new DiscoveredDevice
                        {
                            DeviceName      = deviceName      ?? host.DisplayName,
                            IpAddress       = host.IPAddress,
                            Port            = svc.Port,
                            PublicKeyBase64 = publicKeyBase64 ?? string.Empty,
                        };

                        try { onFound(device); }
                        catch { /* swallow caller exceptions */ }
                    }

                    // Poll every 5 seconds
                    await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    // Log and retry after a backoff
                    System.Diagnostics.Debug.WriteLine($"[MdnsService] Discovery error: {ex.Message}");
                    await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                }
            }
        }

        // ── Teardown ─────────────────────────────────────────────────────────

        /// <summary>Stops advertising and discovery.</summary>
        public void StopAll()
        {
            StopAdvertising();
            StopDiscovery();
        }

        private void StopAdvertising()
        {
            if (_sd is not null && _profile is not null)
            {
                try { _sd.Unadvertise(_profile); } catch { }
            }
            _sd?.Dispose();
            _sd = null;
            _profile = null;
        }

        private void StopDiscovery()
        {
            _cts?.Cancel();
            try { _discoveryTask?.Wait(TimeSpan.FromSeconds(2)); } catch { }
            _cts?.Dispose();
            _cts = null;
            _discoveryTask = null;
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private static string SanitiseHostname(string raw)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in raw)
            {
                if (char.IsLetterOrDigit(c) || c == '-') sb.Append(char.ToLowerInvariant(c));
                else if (c == ' ') sb.Append('-');
            }
            return sb.Length > 0 ? sb.ToString() : "ecosys-device";
        }

        // ── IDisposable ──────────────────────────────────────────────────────

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            StopAll();
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(MdnsService));
        }

        // ── Helper: get local LAN IPv4 ───────────────────────────────────────

        /// <summary>Returns the preferred local IPv4 address (non-loopback).</summary>
        public static string GetLocalIpAddress()
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback
                    or NetworkInterfaceType.Tunnel) continue;

                foreach (UnicastIPAddressInformation addr in
                    ni.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork)
                        return addr.Address.ToString();
                }
            }
            return "127.0.0.1";
        }
    }
}
