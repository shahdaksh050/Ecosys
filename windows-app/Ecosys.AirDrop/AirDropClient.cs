using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Ecosys.Core.Crypto;
using Ecosys.Shared;

namespace Ecosys.AirDrop;

/// <summary>
/// High-speed parallel chunked AirDrop client for sending files from Windows to iPhone,
/// with optional AES-256-GCM chunk encryption when a 32-byte session key is provided.
/// </summary>
public sealed class AirDropClient : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private const int ChunkSizeBytes = 256 * 1024; // 256 KB

    public async Task<bool> SendFileAsync(
        string filePath,
        string targetHost,
        int targetPort,
        IProgress<double>? progress = null,
        CancellationToken ct = default,
        byte[]? sessionKey = null)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("File not found", filePath);

        var fi = new FileInfo(filePath);
        var fileId = Guid.NewGuid().ToString("N");
        var totalChunks = (int)Math.Max(1, Math.Ceiling((double)fi.Length / ChunkSizeBytes));
        var mimeType = GuessMimeType(fi.Extension);
        var baseUrl = $"http://{targetHost}:{targetPort}";

        var reqPayload = new FileTransferRequestPayload
        {
            FileId = fileId,
            FileName = fi.Name,
            FileSizeBytes = fi.Length,
            MimeType = mimeType,
            AutoAccept = true
        };

        var reqResp = await _http.PostAsJsonAsync($"{baseUrl}/transfer/request", reqPayload, ct);
        if (!reqResp.IsSuccessStatusCode) return false;

        int completedChunks = 0;
        using var semaphore = new SemaphoreSlim(4);
        var tasks = new List<Task>(totalChunks);

        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSizeBytes, useAsync: true);
        for (int idx = 0; idx < totalChunks; idx++)
        {
            var buffer = new byte[Math.Min(ChunkSizeBytes, fi.Length - (long)idx * ChunkSizeBytes)];
            int read = await fs.ReadAsync(buffer, ct);
            if (read < buffer.Length) Array.Resize(ref buffer, read);

            int chunkIndex = idx;
            byte[] chunkData = buffer;

            await semaphore.WaitAsync(ct);
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    byte[] payloadBytes = chunkData;
                    string? nonceB64 = null;

                    if (sessionKey is { Length: 32 })
                    {
                        byte[] nonce = new byte[EcosysCrypto.NonceLength];
                        RandomNumberGenerator.Fill(nonce);
                        byte[] aad = Encoding.UTF8.GetBytes($"{fileId}|{chunkIndex}");
                        payloadBytes = EcosysCrypto.EncryptAesGcm(sessionKey, nonce, chunkData, aad);
                        nonceB64 = Convert.ToBase64String(nonce);
                    }

                    var chunkPayload = new FileChunkPayload
                    {
                        FileId = fileId,
                        ChunkIndex = chunkIndex,
                        TotalChunks = totalChunks,
                        DataBase64 = Convert.ToBase64String(payloadBytes)
                    };

                    using var msg = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/transfer/chunk")
                    {
                        Content = JsonContent.Create(chunkPayload)
                    };
                    if (nonceB64 is not null)
                    {
                        msg.Headers.Add("X-Ecosys-Encrypted", "1");
                        msg.Headers.Add("X-Ecosys-Nonce", nonceB64);
                    }

                    var resp = await _http.SendAsync(msg, ct);
                    resp.EnsureSuccessStatusCode();

                    var done = Interlocked.Increment(ref completedChunks);
                    progress?.Report((double)done / totalChunks * 100.0);
                }
                finally
                {
                    semaphore.Release();
                }
            }, ct));
        }

        await Task.WhenAll(tasks);

        var completeResp = await _http.PostAsJsonAsync($"{baseUrl}/transfer/complete", new { FileId = fileId }, ct);
        return completeResp.IsSuccessStatusCode;
    }

    private static string GuessMimeType(string ext) => ext.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".heic" => "image/heic",
        ".mp4" => "video/mp4",
        ".mov" => "video/quicktime",
        ".pdf" => "application/pdf",
        ".txt" => "text/plain",
        ".zip" => "application/zip",
        _ => "application/octet-stream"
    };

    public void Dispose() => _http.Dispose();
}
