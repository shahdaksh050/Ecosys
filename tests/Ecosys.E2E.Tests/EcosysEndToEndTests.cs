using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Ecosys.AirDrop;
using Ecosys.AirDrop.Shell;
using Ecosys.Core.Otp;
using Ecosys.Core.Protocol;
using Ecosys.Transport;
using Xunit;

namespace Ecosys.E2E.Tests;

public sealed class EcosysEndToEndTests
{
    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [Fact]
    public async Task AirDrop_EncryptedAeadMultiChunkTransfer_PreservesExactBytes()
    {
        int port = GetFreeTcpPort();
        byte[] sessionKey = new byte[32];
        RandomNumberGenerator.Fill(sessionKey);

        string tempRoot = Path.Combine(Path.GetTempPath(), $"ecosys_e2e_enc_{Guid.NewGuid():N}");
        string recvDir = Path.Combine(tempRoot, "Downloads");
        string srcFile = Path.Combine(tempRoot, "sample_600kb.bin");
        Directory.CreateDirectory(tempRoot);

        try
        {
            byte[] payload = new byte[600 * 1024];
            RandomNumberGenerator.Fill(payload);
            await File.WriteAllBytesAsync(srcFile, payload);

            await using var server = new AirDropServer(recvDir, () => sessionKey);
            var tcs = new TaskCompletionSource<ReceivedFileEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            server.FileReceived += (_, e) => tcs.TrySetResult(e);
            await server.StartAsync(port);

            using var client = new AirDropClient();
            bool sent = await client.SendFileAsync(srcFile, "localhost", port, sessionKey: sessionKey);
            Assert.True(sent);

            var received = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("sample_600kb.bin", received.FileName);
            byte[] actualBytes = await File.ReadAllBytesAsync(received.FilePath);
            Assert.Equal(payload, actualBytes);
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task ZeroAppPortal_TokenAuth_UploadAndDownload_WorksBidirectionally()
    {
        int port = GetFreeTcpPort();
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ecosys_portal_{Guid.NewGuid():N}");
        string recvDir = Path.Combine(tempRoot, "Downloads");
        string stagedSrc = Path.Combine(tempRoot, "from_pc.txt");
        Directory.CreateDirectory(tempRoot);
        await File.WriteAllTextAsync(stagedSrc, "Hello from Windows PC!");

        try
        {
            await using var server = new AirDropServer(recvDir);
            await server.StartAsync(port);
            var staged = server.StageFileForPhone(stagedSrc);

            using var http = new HttpClient();
            // 1. Unauthorized without token
            var unauth = await http.GetAsync($"http://localhost:{port}/");
            Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

            // 2. Authorized download (Windows -> iPhone Safari)
            var dl = await http.GetStringAsync($"http://localhost:{port}/web/download/{staged.Id}?token={server.PortalToken}");
            Assert.Equal("Hello from Windows PC!", dl);

            // 3. Authorized upload (iPhone Safari -> Windows)
            var tcs = new TaskCompletionSource<ReceivedFileEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            server.FileReceived += (_, e) => tcs.TrySetResult(e);
            var uploadResp = await http.PostAsync(
                $"http://localhost:{port}/web/upload?token={server.PortalToken}&name=photo.jpg",
                new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0]));
            Assert.True(uploadResp.IsSuccessStatusCode);

            var recv = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("photo.jpg", recv.FileName);

            // 4. Apple Shortcuts Share Sheet direct 1-tap drop & latest pull over real LAN IP (no Host header 400!)
            var lanIp = Ecosys.Core.Transport.MdnsService.GetLocalIpAddress();
            var scTcs = new TaskCompletionSource<ReceivedFileEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            server.FileReceived += (_, e) => scTcs.TrySetResult(e);
            using var reqMsg = new HttpRequestMessage(HttpMethod.Post, $"http://{lanIp}:{port}/airdrop/drop?token={server.PortalToken}");
            reqMsg.Headers.Add("X-File-Name", "shortcut_clip.png");
            reqMsg.Content = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47]);
            var scResp = await http.SendAsync(reqMsg);
            Assert.True(scResp.IsSuccessStatusCode);

            var scRecv = await scTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("shortcut_clip.png", scRecv.FileName);

            var latest = await http.GetStringAsync($"http://{lanIp}:{port}/airdrop/latest?token={server.PortalToken}");
            Assert.Equal("Hello from Windows PC!", latest);
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task WebSocket_EncryptedEnvelope_AndReplayProtection_Works()
    {
        int port = GetFreeTcpPort();
        byte[] sessionKey = new byte[32];
        RandomNumberGenerator.Fill(sessionKey);

        await using var server = new EcosysWebSocketServer(() => sessionKey);
        int receivedCount = 0;
        var firstTcs = new TaskCompletionSource<EcosysEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.MessageReceived += (_, env) =>
        {
            Interlocked.Increment(ref receivedCount);
            firstTcs.TrySetResult(env);
        };
        await server.StartAsync(port);

        await using var client = new EcosysWebSocketClient();
        var connectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ConnectionStateChanged += (_, up) => { if (up) connectedTcs.TrySetResult(true); };
        await client.ConnectAsync("localhost", port);
        await connectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var clipboardPayload = new ClipboardSyncPayload(
            ChangeId: Guid.NewGuid().ToString("N"),
            ContentType: "text/plain",
            Text: "Ecosys E2E Clipboard Sync",
            DataB64: null,
            OriginDeviceId: "iphone-e2e",
            CreatedAtMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        var sealedEnv = EcosysEnvelope.Seal(
            clipboardPayload,
            Guid.NewGuid().ToString("D"),
            "iphone-e2e",
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            EcosysMessageTypes.ClipboardSync,
            sessionKey);

        // Send once + replay same MsgId
        await client.SendAsync(sealedEnv);
        await client.SendAsync(sealedEnv);

        var receivedEnv = await firstTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(150);
        Assert.Equal(1, receivedCount); // Replay blocked

        var opened = receivedEnv.Open<ClipboardSyncPayload>(sessionKey);
        Assert.Equal("Ecosys E2E Clipboard Sync", opened.Text);
    }

    [Fact]
    public async Task ExplorerShellIpc_NamedPipe_DeliversSelectedFilePaths()
    {
        string testPipe = $"Ecosys_Explorer_IPC_Test_{Guid.NewGuid():N}";
        await using var pipeServer = new NamedPipeControlServer(testPipe);
        var tcs = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        pipeServer.AirDropFilesRequested += (_, paths) => tcs.TrySetResult(paths);
        pipeServer.Start();

        string[] expected = [@"C:\Users\Demo\photo1.heic", @"C:\Users\Demo\report.pdf"];
        bool dispatched = await EcosysContextMenu.DispatchToRunningDaemonAsync(expected, pipeName: testPipe);
        Assert.True(dispatched);

        string[] actual = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task ExplorerShellIpc_ShowCommand_FiresShowWindowRequested()
    {
        string testPipe = $"Ecosys_Explorer_IPC_Test_{Guid.NewGuid():N}";
        await using var pipeServer = new NamedPipeControlServer(testPipe);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pipeServer.ShowWindowRequested += (_, _) => tcs.TrySetResult(true);
        pipeServer.Start();

        bool dispatched = await EcosysContextMenu.DispatchToRunningDaemonAsync([NamedPipeControlServer.ShowCommand], pipeName: testPipe);
        Assert.True(dispatched);
        Assert.True(await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Theory]
    [InlineData("Your Apple ID code is: 482910. Do not share it with anyone.", "482910")]
    [InlineData("OTP for HDFC Bank txn is 739104. Valid for 5 mins.", "739104")]
    [InlineData("G-654321 is your Google verification code.", "654321")]
    public void AncsOtpPipeline_ExtractsVerificationCodes(string messageBody, string expectedOtp)
    {
        string? extracted = OtpExtractor.ExtractCode(messageBody);
        Assert.Equal(expectedOtp, extracted);
    }
}
