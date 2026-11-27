using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Ecosys.Core.Protocol;

namespace Ecosys.Transport;

/// <summary>
/// Auto-reconnecting WebSocket client for connecting to a peer Ecosys endpoint.
/// </summary>
public sealed class EcosysWebSocketClient : IAsyncDisposable
{
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public bool IsConnected => _socket?.State == WebSocketState.Open;
    public event EventHandler<EcosysEnvelope>? MessageReceived;
    public event EventHandler<bool>? ConnectionStateChanged;

    public Task ConnectAsync(string host, int port, CancellationToken ct = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _loopTask = Task.Run(() => RunWithReconnectAsync(host, port, _cts.Token), _cts.Token);
        return Task.CompletedTask;
    }

    private async Task RunWithReconnectAsync(string host, int port, CancellationToken ct)
    {
        var backoffMs = 1000;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                _socket = new ClientWebSocket();
                var uri = new Uri($"ws://{host}:{port}/ecosys/");
                await _socket.ConnectAsync(uri, ct);
                backoffMs = 1000;
                ConnectionStateChanged?.Invoke(this, true);

                var buffer = new byte[64 * 1024];
                while (_socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    using var ms = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                        if (result.MessageType == WebSocketMessageType.Close) return;
                        ms.Write(buffer, 0, result.Count);
                    } while (!result.EndOfMessage);

                    var json = Encoding.UTF8.GetString(ms.ToArray());
                    var envelope = JsonSerializer.Deserialize<EcosysEnvelope>(json, ProtocolJson.Options);
                    if (envelope is not null)
                        MessageReceived?.Invoke(this, envelope);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[EcosysWSClient] Reconnect in {backoffMs}ms: {ex.Message}");
            }
            finally
            {
                ConnectionStateChanged?.Invoke(this, false);
                _socket?.Dispose();
                _socket = null;
            }

            try { await Task.Delay(backoffMs, ct); } catch (OperationCanceledException) { break; }
            backoffMs = Math.Min(backoffMs * 2, 30_000);
        }
    }

    public async Task SendAsync(EcosysEnvelope envelope, CancellationToken ct = default)
    {
        if (_socket?.State != WebSocketState.Open) return;
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, ProtocolJson.Options));
        await _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        if (_socket?.State == WebSocketState.Open)
        {
            try { await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Dispose", CancellationToken.None); } catch { }
        }
        _socket?.Dispose();
        if (_loopTask is not null) { try { await _loopTask; } catch { } }
        _cts?.Dispose();
    }
}
