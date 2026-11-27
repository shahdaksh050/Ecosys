using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ecosys.Core.Crypto;
using Ecosys.Core.Transport;
using Ecosys.Shared;
using Ecosys.Transport;

namespace Ecosys.AirDrop;

public sealed record ReceivedFileEventArgs(string FileId, string FileName, string FilePath, string MimeType, long SizeBytes);
public sealed record StagedDownloadFile(string Id, string FileName, string FilePath, long SizeBytes);

/// <summary>
/// Zero-admin TcpListener(0.0.0.0) AirDrop HTTP server:
/// - Rejects non-LAN traffic (403)
/// - Supports AES-256-GCM encrypted chunked transfers (/transfer/*)
/// - Supports Apple Shortcuts Share Sheet direct 1-tap upload (/airdrop/drop) &amp; latest staged file pull (/airdrop/latest)
/// - Supports Token-authenticated Safari Drop Portal (/, /web/*)
/// </summary>
public sealed class AirDropServer : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private readonly ConcurrentDictionary<string, PendingTransfer> _pending = new();
    private readonly ConcurrentDictionary<string, StagedDownloadFile> _stagedForPhone = new();
    private StagedDownloadFile? _latestStaged;
    private readonly Func<byte[]?>? _sessionKeyProvider;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private string _downloadFolder;

    public int Port { get; private set; } = 53317;
    public bool IsRunning { get; private set; }
    public bool AutoAcceptTrusted { get; set; } = true;
    public string PortalToken { get; private set; }

    public event EventHandler<ReceivedFileEventArgs>? FileReceived;
    public event EventHandler<(string FileId, double Progress)>? TransferProgress;
    public event EventHandler<StagedDownloadFile>? FileStagedForPhone;

    public AirDropServer(string? downloadFolder = null, Func<byte[]?>? sessionKeyProvider = null)
    {
        _sessionKeyProvider = sessionKeyProvider;
        _downloadFolder = downloadFolder ?? LoadConfiguredFolder();
        EnsureCategoryFolders(_downloadFolder);
        PortalToken = LoadOrCreatePersistentToken();
    }

    public string DownloadFolder => _downloadFolder;

    private static string LoadConfiguredFolder()
    {
        var defaultPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "Ecosys AirDrop");
        try
        {
            var cfgFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ecosys", "airdrop_folder.txt");
            if (File.Exists(cfgFile))
            {
                var saved = File.ReadAllText(cfgFile).Trim();
                if (!string.IsNullOrWhiteSpace(saved)) return saved;
            }
        }
        catch { }
        return defaultPath;
    }

    private static void EnsureCategoryFolders(string root)
    {
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "Photos"));
        Directory.CreateDirectory(Path.Combine(root, "Videos"));
        Directory.CreateDirectory(Path.Combine(root, "Documents"));
        Directory.CreateDirectory(Path.Combine(root, "Files"));
    }

    private string GetCategorizedDestinationPath(string safeFileName)
    {
        string ext = Path.GetExtension(safeFileName).ToLowerInvariant();
        string sub = ext switch
        {
            ".jpg" or ".jpeg" or ".png" or ".heic" or ".webp" or ".gif" or ".dng" or ".raw" => "Photos",
            ".mp4" or ".mov" or ".m4v" or ".avi" or ".mkv" => "Videos",
            ".pdf" or ".doc" or ".docx" or ".txt" or ".md" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".csv" => "Documents",
            _ => "Files"
        };
        var folder = Path.Combine(_downloadFolder, sub);
        Directory.CreateDirectory(folder);
        return GetUniqueFilePath(Path.Combine(folder, safeFileName));
    }

    private static string LoadOrCreatePersistentToken()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ecosys");
            Directory.CreateDirectory(dir);
            var tokenFile = Path.Combine(dir, "airdrop_token.txt");
            if (File.Exists(tokenFile))
            {
                var existing = File.ReadAllText(tokenFile).Trim();
                if (existing.Length >= 16) return existing;
            }
            var created = GeneratePortalToken();
            File.WriteAllText(tokenFile, created);
            return created;
        }
        catch
        {
            return GeneratePortalToken();
        }
    }

    public string GetZeroAppPortalUrl()
        => $"http://{MdnsService.GetLocalIpAddress()}:{Port}/?token={PortalToken}";

    public string GetShortcutUploadUrl()
        => $"http://{MdnsService.GetLocalIpAddress()}:{Port}/airdrop/drop?token={PortalToken}";

    public string GetShortcutDownloadLatestUrl()
        => $"http://{MdnsService.GetLocalIpAddress()}:{Port}/airdrop/latest?token={PortalToken}";

    public StagedDownloadFile StageFileForPhone(string filePath)
    {
        var fi = new FileInfo(filePath);
        var id = Guid.NewGuid().ToString("N")[..12];
        var staged = new StagedDownloadFile(id, fi.Name, fi.FullName, fi.Length);
        _stagedForPhone[id] = staged;
        _latestStaged = staged;
        FileStagedForPhone?.Invoke(this, staged);
        return staged;
    }

    public IReadOnlyList<StagedDownloadFile> GetStagedFiles() => _stagedForPhone.Values.ToArray();

    public void SetDownloadFolder(string path)
    {
        _downloadFolder = path;
        EnsureCategoryFolders(_downloadFolder);
        try
        {
            var cfgDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ecosys");
            Directory.CreateDirectory(cfgDir);
            File.WriteAllText(Path.Combine(cfgDir, "airdrop_folder.txt"), path);
        }
        catch { }
    }

    public Task StartAsync(int port = 53317, CancellationToken ct = default)
    {
        if (IsRunning) return Task.CompletedTask;
        Port = port;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        IsRunning = true;
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token), _cts.Token);
        return Task.CompletedTask;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null && IsRunning)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                if (!EcosysWebSocketServer.IsLocalLanAddress(remoteIp))
                {
                    client.Close();
                    continue;
                }
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AirDropServer] Accept error: {ex.Message}");
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        await using (var stream = client.GetStream())
        {
            try
            {
                var req = await ReadHttpRequestAsync(stream, ct);
                if (req is null) return;

                await RouteRequestAsync(req, stream, ct);
            }
            catch (CryptographicException)
            {
                await WriteJsonAsync(stream, 401, new { error = "AEAD authentication failed" });
            }
            catch (Exception ex)
            {
                try { await WriteJsonAsync(stream, 500, new { error = ex.Message }); } catch { }
            }
        }
    }

    private async Task RouteRequestAsync(HttpReq req, NetworkStream stream, CancellationToken ct)
    {
        string path = req.Path;

        // ── 1. Direct Apple Shortcuts Share Sheet Endpoint (No Safari / No QR!) ──
        if (req.Method == "POST" && path == "/airdrop/drop")
        {
            if (!IsTokenAuthorized(req))
            {
                await WriteJsonAsync(stream, 401, new { error = "Invalid token" });
                return;
            }
            var rawName = req.GetQuery("name") ?? req.GetHeader("X-File-Name") ?? $"AirDrop_{DateTime.Now:yyyyMMdd_HHmmss}.bin";
            var safeName = Path.GetFileName(Uri.UnescapeDataString(rawName));
            var destPath = GetCategorizedDestinationPath(safeName);
            await File.WriteAllBytesAsync(destPath, req.Body, ct);

            FileReceived?.Invoke(this, new ReceivedFileEventArgs(Guid.NewGuid().ToString("N"), safeName, destPath, "application/octet-stream", req.Body.LongLength));
            await WriteJsonAsync(stream, 200, new { ok = true, fileName = safeName, size = req.Body.LongLength });
            return;
        }

        if (req.Method == "GET" && path == "/airdrop/latest")
        {
            if (!IsTokenAuthorized(req))
            {
                await WriteJsonAsync(stream, 401, new { error = "Invalid token" });
                return;
            }
            if (_latestStaged is null || !File.Exists(_latestStaged.FilePath))
            {
                await WriteJsonAsync(stream, 404, new { error = "No file staged from PC yet" });
                return;
            }
            await WriteFileDownloadAsync(stream, _latestStaged.FilePath, _latestStaged.FileName, ct);
            return;
        }

        // ── 2. Safari Drop Portal ───────────────────────────────────────────────
        if (req.Method == "GET" && path == "/")
        {
            if (!IsTokenAuthorized(req))
            {
                await WriteTextAsync(stream, 401, "text/plain", "Unauthorized: scan the QR code or use the Ecosys token.");
                return;
            }
            await WriteTextAsync(stream, 200, "text/html; charset=utf-8", BuildSafariPortalHtml());
            return;
        }

        if (req.Method == "GET" && path == "/web/files")
        {
            if (!IsTokenAuthorized(req))
            {
                await WriteJsonAsync(stream, 401, new { error = "Unauthorized" });
                return;
            }
            var list = _stagedForPhone.Values.Select(f => new { f.Id, f.FileName, f.SizeBytes });
            await WriteJsonAsync(stream, 200, list);
            return;
        }

        if (req.Method == "GET" && path.StartsWith("/web/download/", StringComparison.Ordinal))
        {
            if (!IsTokenAuthorized(req))
            {
                await WriteTextAsync(stream, 401, "text/plain", "Unauthorized");
                return;
            }
            var id = path["/web/download/".Length..];
            if (!_stagedForPhone.TryGetValue(id, out var staged) || !File.Exists(staged.FilePath))
            {
                await WriteTextAsync(stream, 404, "text/plain", "Not Found");
                return;
            }
            await WriteFileDownloadAsync(stream, staged.FilePath, staged.FileName, ct);
            return;
        }

        if (req.Method == "POST" && path == "/web/upload")
        {
            if (!IsTokenAuthorized(req))
            {
                await WriteJsonAsync(stream, 401, new { error = "Unauthorized" });
                return;
            }
            var rawName = req.GetQuery("name") ?? $"iphone_{DateTime.Now:yyyyMMdd_HHmmss}.bin";
            var safeName = Path.GetFileName(Uri.UnescapeDataString(rawName));
            var destPath = GetCategorizedDestinationPath(safeName);
            await File.WriteAllBytesAsync(destPath, req.Body, ct);

            FileReceived?.Invoke(this, new ReceivedFileEventArgs(Guid.NewGuid().ToString("N"), safeName, destPath, "application/octet-stream", req.Body.LongLength));
            await WriteJsonAsync(stream, 200, new { ok = true, fileName = safeName, size = req.Body.LongLength });
            return;
        }

        // ── 3. Native Ecosys Chunked AirDrop Protocol ───────────────────────────
        var bodyStr = Encoding.UTF8.GetString(req.Body);

        if (req.Method == "POST" && path == "/transfer/request")
        {
            var tReq = JsonSerializer.Deserialize<FileTransferRequestPayload>(bodyStr, JsonOpts);
            if (tReq is null)
            {
                await WriteJsonAsync(stream, 400, new { accepted = false, error = "Invalid request" });
                return;
            }

            var tempDir = Path.Combine(Path.GetTempPath(), "EcosysIncoming", tReq.FileId);
            Directory.CreateDirectory(tempDir);
            _pending[tReq.FileId] = new PendingTransfer(tReq, tempDir);

            await WriteJsonAsync(stream, 200, new { accepted = AutoAcceptTrusted || tReq.AutoAccept, fileId = tReq.FileId });
            return;
        }

        if (req.Method == "POST" && path == "/transfer/chunk")
        {
            var chunk = JsonSerializer.Deserialize<FileChunkPayload>(bodyStr, JsonOpts);
            if (chunk is null || !_pending.TryGetValue(chunk.FileId, out var transfer))
            {
                await WriteJsonAsync(stream, 404, new { ok = false });
                return;
            }

            var rawBytes = Convert.FromBase64String(chunk.DataBase64);
            byte[] plaintext;

            var nonceHeader = req.GetHeader("X-Ecosys-Nonce");
            var key = _sessionKeyProvider?.Invoke();
            if (!string.IsNullOrEmpty(nonceHeader) && key is { Length: 32 })
            {
                var nonce = Convert.FromBase64String(nonceHeader);
                var aad = Encoding.UTF8.GetBytes($"{chunk.FileId}|{chunk.ChunkIndex}");
                plaintext = EcosysCrypto.DecryptAesGcm(key, nonce, rawBytes, aad);
            }
            else if (req.GetHeader("X-Ecosys-Encrypted") == "1")
            {
                await WriteJsonAsync(stream, 401, new { ok = false, error = "Missing session key for encrypted chunk" });
                return;
            }
            else
            {
                plaintext = rawBytes;
            }

            var chunkPath = Path.Combine(transfer.TempDir, $"{chunk.ChunkIndex:D8}.part");
            await File.WriteAllBytesAsync(chunkPath, plaintext, ct);

            var received = transfer.IncrementReceived();
            var progress = chunk.TotalChunks > 0 ? (double)received / chunk.TotalChunks * 100.0 : 100.0;
            TransferProgress?.Invoke(this, (chunk.FileId, progress));

            await WriteJsonAsync(stream, 200, new { ok = true });
            return;
        }

        if (req.Method == "POST" && path == "/transfer/complete")
        {
            var complete = JsonSerializer.Deserialize<FileTransferCompletePayload>(bodyStr, JsonOpts);
            if (complete is null || !_pending.TryRemove(complete.FileId, out var transfer))
            {
                await WriteJsonAsync(stream, 404, new { ok = false });
                return;
            }

            var safeName = Path.GetFileName(transfer.Request.FileName);
            var destPath = GetCategorizedDestinationPath(safeName);

            await using (var outStream = File.Create(destPath))
            {
                var partFiles = Directory.GetFiles(transfer.TempDir, "*.part").OrderBy(f => f, StringComparer.Ordinal);
                foreach (var part in partFiles)
                {
                    await using var inStream = File.OpenRead(part);
                    await inStream.CopyToAsync(outStream, ct);
                }
            }

            try { Directory.Delete(transfer.TempDir, true); } catch { }

            var fi = new FileInfo(destPath);
            FileReceived?.Invoke(this, new ReceivedFileEventArgs(
                transfer.Request.FileId,
                safeName,
                destPath,
                transfer.Request.MimeType,
                fi.Length));

            await WriteJsonAsync(stream, 200, new { ok = true, savedPath = destPath });
            return;
        }

        await WriteJsonAsync(stream, 404, new { error = "Not found" });
    }

    private static async Task<HttpReq?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        using var headerMs = new MemoryStream();
        var one = new byte[1];
        int match = 0;
        while (headerMs.Length < 64 * 1024)
        {
            int n = await stream.ReadAsync(one, 0, 1, ct);
            if (n == 0) return null;
            byte b = one[0];
            headerMs.WriteByte(b);
            if ((match == 0 && b == '\r') || (match == 1 && b == '\n') || (match == 2 && b == '\r') || (match == 3 && b == '\n'))
            {
                match++;
                if (match == 4) break;
            }
            else
            {
                match = b == '\r' ? 1 : 0;
            }
        }
        if (match < 4) return null;

        var headerStr = Encoding.ASCII.GetString(headerMs.ToArray());
        var lines = headerStr.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2) return null;

        string method = requestLine[0].ToUpperInvariant();
        string rawTarget = requestLine[1];
        string path = rawTarget;
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        int qIdx = rawTarget.IndexOf('?');
        if (qIdx >= 0)
        {
            path = rawTarget[..qIdx];
            var qStr = rawTarget[(qIdx + 1)..];
            foreach (var part in qStr.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq > 0)
                    query[Uri.UnescapeDataString(part[..eq])] = Uri.UnescapeDataString(part[(eq + 1)..]);
            }
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon > 0)
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        byte[] body = [];
        if (headers.TryGetValue("Transfer-Encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            body = await ReadChunkedBodyAsync(stream, ct);
        }
        else if (headers.TryGetValue("Content-Length", out var clStr) && int.TryParse(clStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cl) && cl > 0)
        {
            body = new byte[cl];
            int offset = 0;
            while (offset < cl)
            {
                int read = await stream.ReadAsync(body, offset, cl - offset, ct);
                if (read == 0) break;
                offset += read;
            }
        }

        return new HttpReq(method, path, query, headers, body);
    }

    private static async Task<byte[]> ReadChunkedBodyAsync(NetworkStream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        while (true)
        {
            var sizeLine = await ReadAsciiLineAsync(stream, ct);
            if (sizeLine is null) break;
            var semi = sizeLine.IndexOf(';');
            var hex = (semi >= 0 ? sizeLine[..semi] : sizeLine).Trim();
            if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int chunkSize) || chunkSize == 0)
            {
                await ReadAsciiLineAsync(stream, ct);
                break;
            }

            var buf = new byte[chunkSize];
            int off = 0;
            while (off < chunkSize)
            {
                int r = await stream.ReadAsync(buf, off, chunkSize - off, ct);
                if (r == 0) break;
                off += r;
            }
            ms.Write(buf, 0, off);
            await ReadAsciiLineAsync(stream, ct);
        }
        return ms.ToArray();
    }

    private static async Task<string?> ReadAsciiLineAsync(NetworkStream stream, CancellationToken ct)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            int n = await stream.ReadAsync(one, 0, 1, ct);
            if (n == 0) return bytes.Count == 0 ? null : Encoding.ASCII.GetString(bytes.ToArray());
            if (one[0] == '\n') break;
            if (one[0] != '\r') bytes.Add(one[0]);
        }
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private bool IsTokenAuthorized(HttpReq req)
    {
        var token = req.GetQuery("token") ?? req.GetHeader("X-Ecosys-Token");
        if (string.IsNullOrEmpty(token)) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(token),
            Encoding.UTF8.GetBytes(PortalToken));
    }

    private static string GeneratePortalToken()
    {
        byte[] bytes = new byte[12];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string BuildSafariPortalHtml() => """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Ecosys AirDrop</title>
<style>
  body{font-family:-apple-system,BlinkMacSystemFont,sans-serif;background:#000;color:#fff;margin:0;padding:24px;max-width:520px;margin:auto}
  .card{background:rgba(44,44,46,.8);border:1px solid rgba(255,255,255,.12);border-radius:18px;padding:20px;margin-bottom:16px}
  h1{font-size:26px;margin:0 0 6px} p{color:#aeaeb2;font-size:14px;margin:0 0 14px}
  .btn{display:block;width:100%;padding:14px;border-radius:12px;border:0;background:#0a84ff;color:#fff;font-size:16px;font-weight:600;text-align:center;text-decoration:none;box-sizing:border-box}
  .item{display:flex;justify-content:space-between;align-items:center;padding:10px 0;border-bottom:1px solid rgba(255,255,255,.08)}
  .dl{color:#0a84ff;text-decoration:none;font-weight:600}
</style>
</head>
<body>
  <h1>Ecosys AirDrop</h1>
  <p>Local Wi-Fi · Direct Transfer</p>
  <div class="card">
    <input id="f" type="file" multiple style="display:none" onchange="uploadFiles(this.files)">
    <button class="btn" onclick="document.getElementById('f').click()">Send Photos / Files to PC</button>
    <p id="st" style="margin-top:10px;margin-bottom:0"></p>
  </div>
  <div class="card">
    <h2 style="font-size:17px;margin:0 0 10px">Files from PC</h2>
    <div id="list">Loading…</div>
  </div>
<script>
const tok=new URLSearchParams(location.search).get('token');
async function uploadFiles(files){
  const st=document.getElementById('st');
  for(const file of files){
    st.textContent='Sending '+file.name+'…';
    const r=await fetch('/web/upload?token='+tok+'&name='+encodeURIComponent(file.name),{method:'POST',body:file});
    st.textContent=r.ok?'Sent '+file.name+' ✓':'Failed';
  }
}
async function refresh(){
  const r=await fetch('/web/files?token='+tok);
  const items=await r.json();
  const el=document.getElementById('list');
  el.innerHTML=items.length?items.map(i=>`<div class="item"><span>${i.fileName}</span><a class="dl" href="/web/download/${i.id}?token=${tok}">Save</a></div>`).join(''):'<p style="margin:0">Drop files on Ecosys PC to send them here.</p>';
}
refresh(); setInterval(refresh,3000);
</script>
</body>
</html>
""";

    private static string GetUniqueFilePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        int i = 1;
        while (File.Exists(Path.Combine(dir, $"{name} ({i}){ext}"))) i++;
        return Path.Combine(dir, $"{name} ({i}){ext}");
    }

    private static async Task WriteFileDownloadAsync(NetworkStream stream, string filePath, string fileName, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(filePath, ct);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\n" +
            $"Content-Type: application/octet-stream\r\n" +
            $"Content-Disposition: attachment; filename=\"{fileName}\"\r\n" +
            $"Content-Length: {bytes.Length}\r\n" +
            $"Connection: close\r\n\r\n");
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    private static async Task WriteTextAsync(NetworkStream stream, int statusCode, string contentType, string text)
    {
        var body = Encoding.UTF8.GetBytes(text);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {statusCode} {(statusCode == 200 ? "OK" : "Error")}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            $"Connection: close\r\n\r\n");
        await stream.WriteAsync(header);
        await stream.WriteAsync(body);
        await stream.FlushAsync();
    }

    private static Task WriteJsonAsync(NetworkStream stream, int statusCode, object payload)
        => WriteTextAsync(stream, statusCode, "application/json", JsonSerializer.Serialize(payload));

    public async Task StopAsync()
    {
        IsRunning = false;
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        if (_acceptTask is not null) { try { await _acceptTask; } catch { } }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _cts?.Dispose();
    }

    private sealed record HttpReq(
        string Method,
        string Path,
        Dictionary<string, string> Query,
        Dictionary<string, string> Headers,
        byte[] Body)
    {
        public string? GetQuery(string key) => Query.TryGetValue(key, out var v) ? v : null;
        public string? GetHeader(string key) => Headers.TryGetValue(key, out var v) ? v : null;
    }

    private sealed class PendingTransfer(FileTransferRequestPayload request, string tempDir)
    {
        public FileTransferRequestPayload Request { get; } = request;
        public string TempDir { get; } = tempDir;
        private int _received;
        public int IncrementReceived() => Interlocked.Increment(ref _received);
    }

    private sealed record FileTransferCompletePayload(string FileId);
}
