using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Ecosys.E2E.Tests.Fixtures;

public enum MalformedFrameKind
{
    NegativeLength,
    ZeroLength,
    OversizedLength,
    TruncatedBody,
    InvalidUtf8Json
}

public sealed record NamedPipeCommand(string Command, JsonElement? Payload);

public sealed record NamedPipeResponse(
    bool Success,
    string? Message,
    JsonElement? Data,
    string RawJson);

public sealed record MalformedFrameOutcome(
    bool CleanlyRejectedOrClosed,
    string? RawResponseText,
    string Detail);

public sealed record PipeAccessRuleSummary(
    string IdentitySid,
    string AccessControlType,
    string PipeRights);

public sealed record PipeAclInspectionResult(
    string PipeName,
    string? OwnerSid,
    string? CurrentUserSid,
    bool AllowsCurrentUser,
    bool AllowsEveryone,
    bool AllowsAuthenticatedUsers,
    bool IsRestrictedToCurrentUserOrAdmin,
    IReadOnlyList<PipeAccessRuleSummary> Rules);

public sealed class NamedPipeProbeClient
{
    public const string DefaultPipeName = "EcosysDaemonIPC";
    public const string DefaultPipeFullPath = @"\\.\pipe\EcosysDaemonIPC";
    public const int MaxAllowedFrameBytes = 4 * 1024 * 1024;

    public static readonly IReadOnlyList<string> SupportedCommands =
    [
        "AirDropSendFiles",
        "HandoffUrl",
        "ToggleFocus",
        "PushClipboard",
        "StartMirroring",
        "GetStatus"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public NamedPipeProbeClient(string pipeName = DefaultPipeName)
    {
        PipeName = NormalizePipeName(pipeName);
    }

    public string PipeName { get; }
    public string FullPipePath => $@"\\.\pipe\{PipeName}";

    public static string NormalizePipeName(string pipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        string trimmed = pipeName.Trim();
        const string prefix = @"\\.\pipe\";
        return trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[prefix.Length..]
            : trimmed;
    }

    public async Task<NamedPipeResponse> SendCommandAsync(
        string command,
        object? payload = null,
        int timeoutMs = 5000,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        string json = JsonSerializer.Serialize(new { command, payload }, JsonOptions);
        byte[] bodyBytes = Encoding.UTF8.GetBytes(json);

        using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);

        await WriteLengthPrefixedFrameAsync(client, bodyBytes, ct).ConfigureAwait(false);
        byte[] responseBytes = await ReadLengthPrefixedFrameAsync(client, MaxAllowedFrameBytes, ct).ConfigureAwait(false);
        string responseJson = Encoding.UTF8.GetString(responseBytes);

        using JsonDocument doc = JsonDocument.Parse(responseJson);
        JsonElement root = doc.RootElement;
        bool success = root.TryGetProperty("success", out JsonElement successProp) &&
                       successProp.ValueKind == JsonValueKind.True;
        string? message = root.TryGetProperty("message", out JsonElement msgProp) &&
                          msgProp.ValueKind == JsonValueKind.String
            ? msgProp.GetString()
            : null;
        JsonElement? data = root.TryGetProperty("data", out JsonElement dataProp)
            ? dataProp.Clone()
            : null;

        return new NamedPipeResponse(success, message, data, responseJson);
    }

    public Task<NamedPipeResponse> GetStatusAsync(int timeoutMs = 5000, CancellationToken ct = default) =>
        SendCommandAsync("GetStatus", null, timeoutMs, ct);

    public Task<NamedPipeResponse> AirDropSendFilesAsync(
        IReadOnlyList<string> filePaths,
        string? targetDeviceId = null,
        int timeoutMs = 5000,
        CancellationToken ct = default) =>
        SendCommandAsync("AirDropSendFiles", new { filePaths, targetDeviceId }, timeoutMs, ct);

    public Task<NamedPipeResponse> HandoffUrlAsync(
        string url,
        string? targetDeviceId = null,
        int timeoutMs = 5000,
        CancellationToken ct = default) =>
        SendCommandAsync("HandoffUrl", new { url, targetDeviceId }, timeoutMs, ct);

    public Task<NamedPipeResponse> ToggleFocusAsync(
        bool enabled,
        string modeName = "Work",
        int timeoutMs = 5000,
        CancellationToken ct = default) =>
        SendCommandAsync("ToggleFocus", new { enabled, modeName }, timeoutMs, ct);

    public Task<NamedPipeResponse> PushClipboardAsync(
        int timeoutMs = 5000,
        CancellationToken ct = default) =>
        SendCommandAsync("PushClipboard", null, timeoutMs, ct);

    public Task<NamedPipeResponse> StartMirroringAsync(
        string? targetDeviceId = null,
        int timeoutMs = 5000,
        CancellationToken ct = default) =>
        SendCommandAsync("StartMirroring", new { targetDeviceId }, timeoutMs, ct);

    public async Task<byte[]?> SendRawFrameAsync(
        ReadOnlyMemory<byte> rawBytes,
        int timeoutMs = 5000,
        CancellationToken ct = default)
    {
        using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);

        if (!rawBytes.IsEmpty)
        {
            await client.WriteAsync(rawBytes, ct).ConfigureAwait(false);
            await client.FlushAsync(ct).ConfigureAwait(false);
        }

        using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readTimeoutCts.CancelAfter(Math.Min(timeoutMs, 2000));

        byte[] lenBuf = new byte[4];
        try
        {
            int read = await ReadAtMostAsync(client, lenBuf, readTimeoutCts.Token).ConfigureAwait(false);
            if (read == 0)
            {
                return null; // Server cleanly closed pipe
            }

            if (read < 4)
            {
                return lenBuf[..read];
            }

            int respLen = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
            if (respLen <= 0 || respLen > MaxAllowedFrameBytes)
            {
                return lenBuf;
            }

            byte[] respBody = new byte[respLen];
            await ReadExactAsync(client, respBody, readTimeoutCts.Token).ConfigureAwait(false);
            return respBody;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public async Task<MalformedFrameOutcome> SendMalformedFrameAsync(
        MalformedFrameKind kind,
        int timeoutMs = 5000,
        CancellationToken ct = default)
    {
        byte[] rawFrame = BuildMalformedFrame(kind);
        try
        {
            byte[]? response = await SendRawFrameAsync(rawFrame, timeoutMs, ct).ConfigureAwait(false);
            if (response is null)
            {
                return new MalformedFrameOutcome(true, null, $"Server closed connection on {kind}.");
            }

            string text = Encoding.UTF8.GetString(response);
            bool rejected = !text.Contains("\"success\":true", StringComparison.OrdinalIgnoreCase);
            return new MalformedFrameOutcome(rejected, text, $"Server returned response for {kind}.");
        }
        catch (IOException ex)
        {
            return new MalformedFrameOutcome(true, null, $"Broken pipe / IO rejection on {kind}: {ex.Message}");
        }
    }

    public static byte[] BuildMalformedFrame(MalformedFrameKind kind)
    {
        switch (kind)
        {
            case MalformedFrameKind.NegativeLength:
            {
                byte[] buf = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(buf, -1);
                return buf;
            }
            case MalformedFrameKind.ZeroLength:
            {
                byte[] buf = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(buf, 0);
                return buf;
            }
            case MalformedFrameKind.OversizedLength:
            {
                byte[] buf = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(buf, 128 * 1024 * 1024);
                return buf;
            }
            case MalformedFrameKind.TruncatedBody:
            {
                byte[] buf = new byte[4 + 8];
                BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), 128);
                Encoding.UTF8.GetBytes("{\"comm").CopyTo(buf, 4);
                return buf;
            }
            case MalformedFrameKind.InvalidUtf8Json:
            {
                byte[] bad = Encoding.UTF8.GetBytes("{not-valid-json");
                byte[] buf = new byte[4 + bad.Length];
                BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), bad.Length);
                bad.CopyTo(buf, 4);
                return buf;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    public PipeAclInspectionResult InspectPipeSecurity(int connectTimeoutMs = 3000)
    {
        using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.None);
        client.Connect(connectTimeoutMs);
        PipeSecurity security = client.GetAccessControl();
        return AnalyzePipeSecurity(PipeName, security);
    }

    public static PipeAclInspectionResult AnalyzePipeSecurity(string pipeName, PipeSecurity security)
    {
        ArgumentNullException.ThrowIfNull(security);

        SecurityIdentifier? currentUserSid = WindowsIdentity.GetCurrent().User;
        IdentityReference? ownerRef = security.GetOwner(typeof(SecurityIdentifier));
        string? ownerSid = ownerRef?.Value;

        var everyoneSid = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        var authUsersSid = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var localSystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

        AuthorizationRuleCollection rules = security.GetAccessRules(
            includeExplicit: true,
            includeInherited: true,
            targetType: typeof(SecurityIdentifier));

        bool allowsCurrentUser = false;
        bool allowsEveryone = false;
        bool allowsAuthUsers = false;
        bool hasUnexpectedBroadAllow = false;
        var summaries = new List<PipeAccessRuleSummary>();

        foreach (AuthorizationRule rule in rules)
        {
            if (rule is not PipeAccessRule pipeRule)
            {
                continue;
            }

            string sid = pipeRule.IdentityReference.Value;
            summaries.Add(new PipeAccessRuleSummary(
                sid,
                pipeRule.AccessControlType.ToString(),
                pipeRule.PipeAccessRights.ToString()));

            if (pipeRule.AccessControlType != AccessControlType.Allow)
            {
                continue;
            }

            if (currentUserSid is not null && string.Equals(sid, currentUserSid.Value, StringComparison.OrdinalIgnoreCase))
            {
                allowsCurrentUser = true;
            }
            else if (string.Equals(sid, everyoneSid.Value, StringComparison.OrdinalIgnoreCase))
            {
                allowsEveryone = true;
                hasUnexpectedBroadAllow = true;
            }
            else if (string.Equals(sid, authUsersSid.Value, StringComparison.OrdinalIgnoreCase))
            {
                allowsAuthUsers = true;
                hasUnexpectedBroadAllow = true;
            }
            else if (!string.Equals(sid, adminsSid.Value, StringComparison.OrdinalIgnoreCase) &&
                     !string.Equals(sid, localSystemSid.Value, StringComparison.OrdinalIgnoreCase))
            {
                hasUnexpectedBroadAllow = true;
            }
        }

        bool restricted = allowsCurrentUser && !allowsEveryone && !allowsAuthUsers && !hasUnexpectedBroadAllow;
        return new PipeAclInspectionResult(
            NormalizePipeName(pipeName),
            ownerSid,
            currentUserSid?.Value,
            allowsCurrentUser,
            allowsEveryone,
            allowsAuthUsers,
            restricted,
            summaries);
    }

    public static PipeSecurity CreateCurrentUserOnlyPipeSecurity()
    {
        SecurityIdentifier currentUser = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Unable to determine current Windows user SID.");

        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(currentUser, PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }

    public static async Task WriteLengthPrefixedFrameAsync(
        Stream stream,
        ReadOnlyMemory<byte> payload,
        CancellationToken ct = default)
    {
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        if (!payload.IsEmpty)
        {
            await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        }

        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<byte[]> ReadLengthPrefixedFrameAsync(
        Stream stream,
        int maxFrameBytes = MaxAllowedFrameBytes,
        CancellationToken ct = default)
    {
        byte[] header = new byte[4];
        await ReadExactAsync(stream, header, ct).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > maxFrameBytes)
        {
            throw new InvalidDataException($"Invalid Named Pipe frame length: {length}.");
        }

        byte[] body = new byte[length];
        await ReadExactAsync(stream, body, ct).ConfigureAwait(false);
        return body;
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException($"Pipe closed after {offset}/{buffer.Length} bytes.");
            }

            offset += read;
        }
    }

    private static async Task<int> ReadAtMostAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return offset;
            }

            offset += read;
        }

        return offset;
    }
}

public sealed class LoopbackNamedPipeServer : IAsyncDisposable, IDisposable
{
    private readonly string _pipeName;
    private readonly Func<NamedPipeCommand, Task<object>> _handler;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptTask;
    private bool _disposed;

    public LoopbackNamedPipeServer(string pipeName, Func<NamedPipeCommand, Task<object>> handler)
    {
        _pipeName = NamedPipeProbeClient.NormalizePipeName(pipeName);
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public string PipeName => _pipeName;

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        PipeSecurity security = NamedPipeProbeClient.CreateCurrentUserOnlyPipeSecurity();

        while (!ct.IsCancellationRequested)
        {
            var server = NamedPipeServerStreamAcl.Create(
                _pipeName,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                4096,
                4096,
                security);

            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => HandleClientAsync(server, ct), ct);
            }
            catch (OperationCanceledException)
            {
                await server.DisposeAsync().ConfigureAwait(false);
                break;
            }
            catch
            {
                await server.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        await using (server)
        {
            try
            {
                byte[] frame = await NamedPipeProbeClient.ReadLengthPrefixedFrameAsync(server, ct: ct).ConfigureAwait(false);
                string json = Encoding.UTF8.GetString(frame);
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;
                if (!root.TryGetProperty("command", out JsonElement cmdProp) ||
                    cmdProp.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(cmdProp.GetString()))
                {
                    await SendErrorAsync(server, "Missing command field.", ct).ConfigureAwait(false);
                    return;
                }

                string command = cmdProp.GetString()!;
                JsonElement? payload = root.TryGetProperty("payload", out JsonElement payloadProp)
                    ? payloadProp.Clone()
                    : null;

                object result = await _handler(new NamedPipeCommand(command, payload)).ConfigureAwait(false);
                string responseJson = JsonSerializer.Serialize(new { success = true, message = "OK", data = result });
                await NamedPipeProbeClient.WriteLengthPrefixedFrameAsync(
                    server,
                    Encoding.UTF8.GetBytes(responseJson),
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or JsonException)
            {
                // Safely reject malformed frames without crashing daemon
                try
                {
                    await SendErrorAsync(server, ex.Message, ct).ConfigureAwait(false);
                }
                catch
                {
                    // Client already disconnected
                }
            }
        }
    }

    private static Task SendErrorAsync(Stream stream, string error, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(new { success = false, message = error, data = (object?)null });
        return NamedPipeProbeClient.WriteLengthPrefixedFrameAsync(stream, Encoding.UTF8.GetBytes(json), ct);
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
            await _acceptTask.ConfigureAwait(false);
        }
        catch
        {
            // Ignore
        }

        _cts.Dispose();
    }
}
