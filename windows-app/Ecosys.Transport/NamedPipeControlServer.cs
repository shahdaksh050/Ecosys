using System.IO.Pipes;
using System.Text;

namespace Ecosys.Transport;

/// <summary>
/// Named-pipe IPC server allowing Windows Explorer Shell Extension and secondary launches
/// to dispatch AirDrop files or bring the existing Ecosys window to foreground.
/// </summary>
public sealed class NamedPipeControlServer : IAsyncDisposable
{
    public const string PipeName = "Ecosys_Explorer_IPC_v1";
    public const string ShowCommand = "__SHOW__";
    private readonly string _pipeName;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;

    public NamedPipeControlServer(string pipeName = PipeName)
    {
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? PipeName : pipeName;
    }

    public event EventHandler<string[]>? AirDropFilesRequested;
    public event EventHandler? ShowWindowRequested;

    public void Start(CancellationToken ct = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token), _cts.Token);
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(server, Encoding.UTF8);
                var payload = await reader.ReadToEndAsync(ct);
                if (!string.IsNullOrWhiteSpace(payload))
                {
                    if (payload.Trim() == ShowCommand)
                    {
                        ShowWindowRequested?.Invoke(this, EventArgs.Empty);
                        continue;
                    }

                    var paths = payload.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (paths.Length > 0)
                        AirDropFilesRequested?.Invoke(this, paths);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[NamedPipe] Error: {ex.Message}");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        if (_listenTask is not null) { try { await _listenTask; } catch { } }
        _cts?.Dispose();
    }
}
