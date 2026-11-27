using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Ecosys.E2E.Tests.Fixtures;

public sealed record CapturedHttpChunk(
    string TransferId,
    IReadOnlyDictionary<string, string> Headers,
    byte[] Body,
    string ComputedSha256Hex,
    DateTimeOffset ReceivedAtUtc);

public sealed record CliProcessResult(
    int ExitCode,
    string StdOut,
    string StdErr,
    bool TimedOut,
    TimeSpan Duration);

public sealed class ManagedDaemonProcess : IAsyncDisposable, IDisposable
{
    private readonly Process _process;
    private readonly StringBuilder _stdOut = new();
    private readonly StringBuilder _stdErr = new();
    private readonly object _sync = new();
    private bool _disposed;

    internal ManagedDaemonProcess(Process process)
    {
        _process = process;
        _process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (_sync)
                {
                    _stdOut.AppendLine(e.Data);
                }
            }
        };
        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (_sync)
                {
                    _stdErr.AppendLine(e.Data);
                }
            }
        };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public int ProcessId => _process.Id;
    public bool HasExited => _process.HasExited;

    public string GetStdOut()
    {
        lock (_sync)
        {
            return _stdOut.ToString();
        }
    }

    public string GetStdErr()
    {
        lock (_sync)
        {
            return _stdErr.ToString();
        }
    }

    public async Task<bool> WaitForExitAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(3000);
            }
        }
        catch
        {
            // Best-effort cleanup during test teardown
        }
        finally
        {
            _process.Dispose();
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}

public static class CliProcessRunner
{
    public const string DefaultNugetPackages = @"D:\.nuget\packages";
    public const string DefaultDotnetCliHome = @"D:\.dotnet";

    public static async Task<CliProcessResult> RunAsync(
        string fileName,
        string arguments,
        string? workingDirectory = null,
        TimeSpan? timeout = null,
        IReadOnlyDictionary<string, string>? environmentOverrides = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromSeconds(30);
        var startInfo = BuildStartInfo(fileName, arguments, workingDirectory, environmentOverrides);

        var sw = Stopwatch.StartNew();
        using var process = new Process { StartInfo = startInfo };
        var stdOut = new StringBuilder();
        var stdErr = new StringBuilder();
        var sync = new object();

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (sync)
                {
                    stdOut.AppendLine(e.Data);
                }
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (sync)
                {
                    stdErr.AppendLine(e.Data);
                }
            }
        };

        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{fileName} {arguments}'.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        bool timedOut = false;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(effectiveTimeout);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            timedOut = true;
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignore if exited concurrently
            }
        }

        sw.Stop();
        int exitCode = timedOut ? -1 : process.ExitCode;

        lock (sync)
        {
            return new CliProcessResult(exitCode, stdOut.ToString(), stdErr.ToString(), timedOut, sw.Elapsed);
        }
    }

    public static ManagedDaemonProcess StartDaemon(
        string fileName,
        string arguments = "",
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environmentOverrides = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        var startInfo = BuildStartInfo(fileName, arguments, workingDirectory, environmentOverrides);
        var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException($"Failed to start daemon process '{fileName} {arguments}'.");
        }

        return new ManagedDaemonProcess(process);
    }

    private static ProcessStartInfo BuildStartInfo(
        string fileName,
        string arguments,
        string? workingDirectory,
        IReadOnlyDictionary<string, string>? environmentOverrides)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            psi.WorkingDirectory = workingDirectory;
        }

        psi.Environment["NUGET_PACKAGES"] = DefaultNugetPackages;
        psi.Environment["DOTNET_CLI_HOME"] = DefaultDotnetCliHome;
        psi.Environment["DOTNET_NOLOGO"] = "1";

        if (environmentOverrides is not null)
        {
            foreach (KeyValuePair<string, string> kvp in environmentOverrides)
            {
                psi.Environment[kvp.Key] = kvp.Value;
            }
        }

        return psi;
    }
}

public sealed class LoopbackPeerHarness : IAsyncDisposable, IDisposable
{
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _connectionTasks = [];
    private readonly object _sync = new();
    private Task? _acceptLoopTask;
    private WebSocket? _latestServerWebSocket;
    private bool _disposed;

    public LoopbackPeerHarness(SslProtocols tlsProtocols = SslProtocols.Tls13)
    {
        TlsProtocols = tlsProtocols;
        Certificate = CreateEphemeralServerCertificate();
        CertificateThumbprint = Certificate.Thumbprint;
        _listener = new TcpListener(IPAddress.Loopback, 0);
    }

    public SslProtocols TlsProtocols { get; }
    public X509Certificate2 Certificate { get; }
    public string CertificateThumbprint { get; }
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public Uri WebSocketUri => new($"wss://127.0.0.1:{Port}/ws");
    public Uri BaseHttpsUri => new($"https://127.0.0.1:{Port}");

    public ConcurrentQueue<string> ReceivedWebSocketMessages { get; } = new();
    public ConcurrentQueue<byte[]> ReceivedWebSocketBinaryMessages { get; } = new();
    public ConcurrentQueue<CapturedHttpChunk> CapturedChunks { get; } = new();
    public ConcurrentQueue<SslProtocols> NegotiatedTlsProtocols { get; } = new();

    public Func<string, Task<string?>>? WebSocketMessageHandler { get; set; }
    public Func<CapturedHttpChunk, (int StatusCode, string JsonBody)>? ChunkValidator { get; set; }

    public void Start()
    {
        if (_acceptLoopTask is not null)
        {
            return;
        }

        _listener.Start();
        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public static X509Certificate2 CreateEphemeralServerCertificate(string commonName = "ecosys-loopback.local")
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(
            $"CN={commonName}",
            ecdsa,
            HashAlgorithmName.SHA256);

        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddDnsName("localhost");
        sanBuilder.AddDnsName(commonName);
        sanBuilder.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(sanBuilder.Build());

        request.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                critical: false));
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(
                [new Oid("1.3.6.1.5.5.7.3.1")], // Server Authentication
                critical: false));

        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 ephemeral = request.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(4));
        byte[] pfxBytes = ephemeral.Export(X509ContentType.Pfx);
        return new X509Certificate2(pfxBytes, (string?)null, X509KeyStorageFlags.Exportable);
    }

    public HttpClient CreatePinnedHttpClient(TimeSpan? timeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = TlsProtocols,
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                    cert is not null &&
                    string.Equals(cert.GetCertHashString(), CertificateThumbprint, StringComparison.OrdinalIgnoreCase)
            }
        };

        return new HttpClient(handler)
        {
            BaseAddress = BaseHttpsUri,
            Timeout = timeout ?? TimeSpan.FromSeconds(15)
        };
    }

    public async Task<ClientWebSocket> ConnectPinnedWebSocketAsync(CancellationToken ct = default)
    {
        var ws = new ClientWebSocket();
        ws.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
            cert is not null &&
            string.Equals(cert.GetCertHashString(), CertificateThumbprint, StringComparison.OrdinalIgnoreCase);

        await ws.ConnectAsync(WebSocketUri, ct).ConfigureAwait(false);
        return ws;
    }

    public async Task SendServerWebSocketTextAsync(string text, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        WebSocket? ws = Volatile.Read(ref _latestServerWebSocket);
        if (ws is null || ws.State != WebSocketState.Open)
        {
            throw new InvalidOperationException("No active open server WebSocket connection is available.");
        }

        byte[] bytes = Encoding.UTF8.GetBytes(text);
        await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            Task connTask = Task.Run(() => HandleClientAsync(client, ct), ct);
            lock (_sync)
            {
                _connectionTasks.Add(connTask);
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        await using (NetworkStream networkStream = client.GetStream())
        await using (var sslStream = new SslStream(networkStream, leaveInnerStreamOpen: false))
        {
            try
            {
                var serverOptions = new SslServerAuthenticationOptions
                {
                    ServerCertificate = Certificate,
                    EnabledSslProtocols = TlsProtocols,
                    ClientCertificateRequired = false,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                };

                await sslStream.AuthenticateAsServerAsync(serverOptions, ct).ConfigureAwait(false);
                NegotiatedTlsProtocols.Enqueue(sslStream.SslProtocol);

                HttpHeadResult? head = await ReadHttpHeadAsync(sslStream, ct).ConfigureAwait(false);
                if (head is null)
                {
                    return;
                }

                if (IsWebSocketUpgrade(head.Headers, out string? secWebSocketKey))
                {
                    await HandleWebSocketSessionAsync(sslStream, secWebSocketKey!, ct).ConfigureAwait(false);
                    return;
                }

                await HandleHttpRequestAsync(sslStream, head, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on harness shutdown
            }
            catch (IOException)
            {
                // Client disconnected
            }
            catch (AuthenticationException)
            {
                // Expected in negative TLS downgrade tests
            }
        }
    }

    private async Task HandleWebSocketSessionAsync(SslStream sslStream, string secWebSocketKey, CancellationToken ct)
    {
        string acceptKey = Convert.ToBase64String(
            SHA1.HashData(Encoding.ASCII.GetBytes(secWebSocketKey.Trim() + WebSocketGuid)));

        string handshakeResponse =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n";

        byte[] handshakeBytes = Encoding.ASCII.GetBytes(handshakeResponse);
        await sslStream.WriteAsync(handshakeBytes, ct).ConfigureAwait(false);
        await sslStream.FlushAsync(ct).ConfigureAwait(false);

        using WebSocket webSocket = WebSocket.CreateFromStream(
            sslStream,
            new WebSocketCreationOptions
            {
                IsServer = true,
                KeepAliveInterval = TimeSpan.FromSeconds(30)
            });

        Volatile.Write(ref _latestServerWebSocket, webSocket);

        byte[] buffer = new byte[16 * 1024];
        using var messageBuffer = new MemoryStream();

        while (!ct.IsCancellationRequested && webSocket.State == WebSocketState.Open)
        {
            WebSocketReceiveResult result = await webSocket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                if (webSocket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", ct).ConfigureAwait(false);
                }

                break;
            }

            if (result.Count > 0)
            {
                messageBuffer.Write(buffer, 0, result.Count);
            }

            if (!result.EndOfMessage)
            {
                continue;
            }

            byte[] payloadBytes = messageBuffer.ToArray();
            messageBuffer.SetLength(0);

            if (result.MessageType == WebSocketMessageType.Text)
            {
                string text = Encoding.UTF8.GetString(payloadBytes);
                ReceivedWebSocketMessages.Enqueue(text);

                if (WebSocketMessageHandler is not null)
                {
                    string? reply = await WebSocketMessageHandler(text).ConfigureAwait(false);
                    if (reply is not null && webSocket.State == WebSocketState.Open)
                    {
                        byte[] replyBytes = Encoding.UTF8.GetBytes(reply);
                        await webSocket.SendAsync(replyBytes, WebSocketMessageType.Text, endOfMessage: true, ct)
                            .ConfigureAwait(false);
                    }
                }
            }
            else if (result.MessageType == WebSocketMessageType.Binary)
            {
                ReceivedWebSocketBinaryMessages.Enqueue(payloadBytes);
            }
        }
    }

    private async Task HandleHttpRequestAsync(SslStream sslStream, HttpHeadResult head, CancellationToken ct)
    {
        if (string.Equals(head.Method, "POST", StringComparison.OrdinalIgnoreCase) &&
            TryExtractTransferId(head.Path, out string? transferId))
        {
            byte[] body = await ReadHttpBodyAsync(sslStream, head.Headers, head.LeftoverBody, ct).ConfigureAwait(false);
            string sha256Hex = EcosysWireCrypto.ComputeChunkSha256Hex(body);
            var chunk = new CapturedHttpChunk(
                transferId!,
                head.Headers,
                body,
                sha256Hex,
                DateTimeOffset.UtcNow);
            CapturedChunks.Enqueue(chunk);

            (int statusCode, string jsonBody) = ChunkValidator is not null
                ? ChunkValidator(chunk)
                : (200, "{\"accepted\":true}");

            await WriteHttpJsonResponseAsync(sslStream, statusCode, jsonBody, ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(head.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            (head.Path.Equals("/health", StringComparison.OrdinalIgnoreCase) ||
             head.Path.Equals("/api/v1/status", StringComparison.OrdinalIgnoreCase)))
        {
            await WriteHttpJsonResponseAsync(sslStream, 200, "{\"status\":\"ok\"}", ct).ConfigureAwait(false);
            return;
        }

        await WriteHttpJsonResponseAsync(sslStream, 404, "{\"error\":\"not_found\"}", ct).ConfigureAwait(false);
    }

    private static bool TryExtractTransferId(string path, out string? transferId)
    {
        transferId = null;
        string cleanPath = path.Split('?', 2)[0].Trim('/');
        string[] parts = cleanPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // Expected: api/v1/transfer/{transferId}/chunk
        if (parts.Length == 5 &&
            string.Equals(parts[0], "api", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(parts[1], "v1", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(parts[2], "transfer", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(parts[4], "chunk", StringComparison.OrdinalIgnoreCase))
        {
            transferId = Uri.UnescapeDataString(parts[3]);
            return !string.IsNullOrWhiteSpace(transferId);
        }

        return false;
    }

    private static bool IsWebSocketUpgrade(IReadOnlyDictionary<string, string> headers, out string? secWebSocketKey)
    {
        secWebSocketKey = null;
        return headers.TryGetValue("Upgrade", out string? upgrade) &&
               upgrade.Contains("websocket", StringComparison.OrdinalIgnoreCase) &&
               headers.TryGetValue("Sec-WebSocket-Key", out secWebSocketKey) &&
               !string.IsNullOrWhiteSpace(secWebSocketKey);
    }

    private static async Task<HttpHeadResult?> ReadHttpHeadAsync(Stream stream, CancellationToken ct)
    {
        byte[] readBuf = new byte[4096];
        using var headerAcc = new MemoryStream();
        int headerEndIndex = -1;

        while (headerEndIndex < 0)
        {
            int read = await stream.ReadAsync(readBuf, ct).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            headerAcc.Write(readBuf, 0, read);
            if (headerAcc.Length > 64 * 1024)
            {
                throw new InvalidDataException("HTTP request header exceeded 64 KB limit.");
            }

            headerEndIndex = FindHeaderTerminator(headerAcc.GetBuffer(), (int)headerAcc.Length);
        }

        byte[] allBytes = headerAcc.GetBuffer();
        int totalLen = (int)headerAcc.Length;
        string headerText = Encoding.ASCII.GetString(allBytes, 0, headerEndIndex);

        int bodyStart = headerEndIndex + 4;
        byte[] leftover = new byte[totalLen - bodyStart];
        if (leftover.Length > 0)
        {
            Buffer.BlockCopy(allBytes, bodyStart, leftover, 0, leftover.Length);
        }

        string[] lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0)
        {
            return null;
        }

        string[] requestLine = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length < 2)
        {
            return null;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            string key = lines[i][..colon].Trim();
            string value = lines[i][(colon + 1)..].Trim();
            headers[key] = value;
        }

        return new HttpHeadResult(requestLine[0], requestLine[1], headers, leftover);
    }

    private static int FindHeaderTerminator(byte[] buffer, int length)
    {
        for (int i = 0; i <= length - 4; i++)
        {
            if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }

    private static async Task<byte[]> ReadHttpBodyAsync(
        Stream stream,
        IReadOnlyDictionary<string, string> headers,
        byte[] leftover,
        CancellationToken ct)
    {
        if (headers.TryGetValue("Content-Length", out string? contentLenStr) &&
            int.TryParse(contentLenStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int contentLength))
        {
            if (contentLength <= 0)
            {
                return [];
            }

            byte[] result = new byte[contentLength];
            int copied = Math.Min(leftover.Length, contentLength);
            if (copied > 0)
            {
                Buffer.BlockCopy(leftover, 0, result, 0, copied);
            }

            int offset = copied;
            while (offset < contentLength)
            {
                int read = await stream.ReadAsync(result.AsMemory(offset, contentLength - offset), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new EndOfStreamException("Unexpected EOF while reading HTTP request body.");
                }

                offset += read;
            }

            return result;
        }

        if (headers.TryGetValue("Transfer-Encoding", out string? te) &&
            te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            return await ReadChunkedBodyAsync(stream, leftover, ct).ConfigureAwait(false);
        }

        return leftover;
    }

    private static async Task<byte[]> ReadChunkedBodyAsync(Stream stream, byte[] leftover, CancellationToken ct)
    {
        var buffered = new List<byte>(leftover);
        using var output = new MemoryStream();
        byte[] temp = new byte[4096];

        while (true)
        {
            int crlfIdx;
            while ((crlfIdx = FindCrLf(buffered)) < 0)
            {
                int read = await stream.ReadAsync(temp, ct).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new EndOfStreamException("Unexpected EOF in chunked HTTP stream.");
                }

                for (int i = 0; i < read; i++)
                {
                    buffered.Add(temp[i]);
                }
            }

            string sizeLine = Encoding.ASCII.GetString(buffered.GetRange(0, crlfIdx).ToArray()).Split(';', 2)[0].Trim();
            buffered.RemoveRange(0, crlfIdx + 2);
            int chunkSize = int.Parse(sizeLine, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (chunkSize == 0)
            {
                break;
            }

            while (buffered.Count < chunkSize + 2)
            {
                int read = await stream.ReadAsync(temp, ct).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new EndOfStreamException("Unexpected EOF reading chunk payload.");
                }

                for (int i = 0; i < read; i++)
                {
                    buffered.Add(temp[i]);
                }
            }

            output.Write(buffered.GetRange(0, chunkSize).ToArray(), 0, chunkSize);
            buffered.RemoveRange(0, chunkSize + 2);
        }

        return output.ToArray();
    }

    private static int FindCrLf(List<byte> buffer)
    {
        for (int i = 0; i <= buffer.Count - 2; i++)
        {
            if (buffer[i] == '\r' && buffer[i + 1] == '\n')
            {
                return i;
            }
        }

        return -1;
    }

    private static async Task WriteHttpJsonResponseAsync(Stream stream, int statusCode, string jsonBody, CancellationToken ct)
    {
        string reason = statusCode switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            409 => "Conflict",
            _ => "Status"
        };

        byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
        string header =
            $"HTTP/1.1 {statusCode} {reason}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Connection: close\r\n\r\n";

        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();

        try
        {
            _listener.Stop();
        }
        catch
        {
            // Ignore
        }

        if (_acceptLoopTask is not null)
        {
            try
            {
                await _acceptLoopTask.ConfigureAwait(false);
            }
            catch
            {
                // Ignore
            }
        }

        Task[] tasks;
        lock (_sync)
        {
            tasks = _connectionTasks.ToArray();
        }

        if (tasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch
            {
                // Ignore
            }
        }

        _cts.Dispose();
        Certificate.Dispose();
    }

    private sealed record HttpHeadResult(
        string Method,
        string Path,
        IReadOnlyDictionary<string, string> Headers,
        byte[] LeftoverBody);
}
