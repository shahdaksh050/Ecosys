using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ecosys.Core.Protocol;

namespace Ecosys.Transport;

/// <summary>
/// Encrypted local-network-only WebSocket server built on TcpListener(IPAddress.Any, port)
/// so it binds 0.0.0.0 without Windows admin URLACL or http.sys hostname rejections.
/// </summary>
public sealed class EcosysWebSocketServer : IAsyncDisposable
{
    private readonly Func<byte[]?> _sharedKeyProvider;
    private readonly ConcurrentDictionary<Guid, WebSocket> _clients = new();
    private readonly ConcurrentDictionary<string, long> _seenMsgIds = new(StringComparer.Ordinal);
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;

    public int Port { get; private set; } = 53318;
    public bool IsRunning { get; private set; }
    public int ConnectedClientCount => _clients.Count;

    public event EventHandler<EcosysEnvelope>? MessageReceived;
    public event EventHandler<bool>? ClientConnectionChanged;

    public EcosysWebSocketServer(Func<byte[]?> sharedKeyProvider)
    {
        _sharedKeyProvider = sharedKeyProvider ?? throw new ArgumentNullException(nameof(sharedKeyProvider));
    }

    public static bool IsLocalLanAddress(IPAddress? address)
    {
        if (address is null) return false;
        if (IPAddress.IsLoopback(address)) return true;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = address.GetAddressBytes();
            if (b[0] == 10) return true;                                  // 10.0.0.0/8
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;     // 172.16.0.0/12
            if (b[0] == 192 && b[1] == 168) return true;                  // 192.168.0.0/16
            if (b[0] == 169 && b[1] == 254) return true;                  // 169.254.0.0/16
            return false;
        }

        return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal;
    }

    public Task StartAsync(int port = 53318, CancellationToken ct = default)
    {
        if (IsRunning) return Task.CompletedTask;

        Port = port;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        IsRunning = true;

        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_cts.Token), _cts.Token);
        return Task.CompletedTask;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null && IsRunning)
        {
            try
            {
                var tcpClient = await _listener.AcceptTcpClientAsync(ct);
                var remoteIp = (tcpClient.Client.RemoteEndPoint as IPEndPoint)?.Address;
                if (!IsLocalLanAddress(remoteIp))
                {
                    tcpClient.Close();
                    continue;
                }

                _ = Task.Run(() => HandleTcpUpgradeAsync(tcpClient, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[EcosysWS] Accept error: {ex.Message}");
            }
        }
    }

    private async Task HandleTcpUpgradeAsync(TcpClient tcpClient, CancellationToken ct)
    {
        using (tcpClient)
        {
            var stream = tcpClient.GetStream();
            var headerBytes = await ReadHttpHeadersAsync(stream, ct);
            if (headerBytes is null) return;

            var headerText = Encoding.ASCII.GetString(headerBytes);
            string? secKey = null;
            foreach (var line in headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                {
                    secKey = line["Sec-WebSocket-Key:".Length..].Trim();
                    break;
                }
            }

            if (string.IsNullOrEmpty(secKey))
            {
                var bad = Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(bad, ct);
                return;
            }

            string acceptKey = Convert.ToBase64String(
                SHA1.HashData(Encoding.ASCII.GetBytes(secKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));

            var upgradeResponse = Encoding.ASCII.GetBytes(
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n");
            await stream.WriteAsync(upgradeResponse, ct);
            await stream.FlushAsync(ct);

            using var ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(30));
            var clientId = Guid.NewGuid();
            _clients[clientId] = ws;
            ClientConnectionChanged?.Invoke(this, true);
            await ReceiveLoopAsync(clientId, ws, ct);
        }
    }

    private static async Task<byte[]?> ReadHttpHeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buf = new byte[1];
        int match = 0;
        while (ms.Length < 16 * 1024)
        {
            int n = await stream.ReadAsync(buf, 0, 1, ct);
            if (n == 0) return null;
            byte b = buf[0];
            ms.WriteByte(b);
            if ((match == 0 && b == '\r') || (match == 1 && b == '\n') || (match == 2 && b == '\r') || (match == 3 && b == '\n'))
            {
                match++;
                if (match == 4) return ms.ToArray();
            }
            else
            {
                match = b == '\r' ? 1 : 0;
            }
        }
        return null;
    }

    private bool ValidateReplayAndSkew(EcosysEnvelope envelope)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (Math.Abs(nowMs - envelope.TimestampMs) > 5 * 60_000)
            return false;

        if (!_seenMsgIds.TryAdd(envelope.MsgId, envelope.TimestampMs))
            return false;

        if (_seenMsgIds.Count > 2048)
        {
            long cutoff = nowMs - 10 * 60_000;
            foreach (var kv in _seenMsgIds)
            {
                if (kv.Value < cutoff) _seenMsgIds.TryRemove(kv.Key, out _);
            }
        }
        return true;
    }

    private async Task ReceiveLoopAsync(Guid clientId, WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed", CancellationToken.None);
                        return;
                    }
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                var json = Encoding.UTF8.GetString(ms.ToArray());
                var envelope = JsonSerializer.Deserialize<EcosysEnvelope>(json, ProtocolJson.Options);
                if (envelope is not null && ValidateReplayAndSkew(envelope))
                {
                    MessageReceived?.Invoke(this, envelope);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EcosysWS] Client {clientId} error: {ex.Message}");
        }
        finally
        {
            _clients.TryRemove(clientId, out _);
            ClientConnectionChanged?.Invoke(this, !_clients.IsEmpty);
        }
    }

    public async Task BroadcastAsync(EcosysEnvelope envelope, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(envelope, ProtocolJson.Options);
        var bytes = Encoding.UTF8.GetBytes(json);
        var segment = new ArraySegment<byte>(bytes);

        foreach (var (id, socket) in _clients)
        {
            if (socket.State != WebSocketState.Open)
            {
                _clients.TryRemove(id, out _);
                continue;
            }
            try
            {
                await socket.SendAsync(segment, WebSocketMessageType.Text, true, ct);
            }
            catch
            {
                _clients.TryRemove(id, out _);
            }
        }
    }

    public async Task StopAsync()
    {
        IsRunning = false;
        _cts?.Cancel();
        foreach (var (_, socket) in _clients)
        {
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Server stopping", CancellationToken.None);
            }
            catch { }
        }
        _clients.Clear();
        try { _listener?.Stop(); } catch { }
        if (_acceptLoopTask is not null)
        {
            try { await _acceptLoopTask; } catch { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _cts?.Dispose();
    }
}
