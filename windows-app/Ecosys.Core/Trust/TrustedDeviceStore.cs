using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ecosys.Core.Crypto;

namespace Ecosys.Core.Trust;

public sealed record TrustedDevice(
    string DeviceId,
    string DeviceName,
    string Platform,
    byte[] PeerPublicKey,
    byte[] SessionKey,
    bool AutoAcceptTransfers,
    bool IsRevoked,
    DateTimeOffset PairedAtUtc,
    DateTimeOffset? LastSeenUtc = null);

public interface IDataProtector
{
    byte[] Protect(ReadOnlySpan<byte> plaintext);
    byte[] Unprotect(ReadOnlySpan<byte> protectedData);
}

[SupportedOSPlatform("windows")]
public sealed class WindowsDpapiDataProtector : IDataProtector
{
    private static readonly byte[] AppEntropy = "Ecosys.TrustedDeviceStore.v1"u8.ToArray();

    public byte[] Protect(ReadOnlySpan<byte> plaintext)
        => ProtectedData.Protect(plaintext.ToArray(), AppEntropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(ReadOnlySpan<byte> protectedData)
        => ProtectedData.Unprotect(protectedData.ToArray(), AppEntropy, DataProtectionScope.CurrentUser);
}

public sealed class AesGcmKeyDataProtector : IDataProtector
{
    private static readonly byte[] MagicHeader = "ECOSYS_ENC1"u8.ToArray();
    private readonly byte[] _key32;

    public AesGcmKeyDataProtector(ReadOnlySpan<byte> key32)
    {
        if (key32.Length != EcosysCrypto.KeyLength)
        {
            throw new ArgumentException($"Protection key must be {EcosysCrypto.KeyLength} bytes.", nameof(key32));
        }

        _key32 = key32.ToArray();
    }

    public byte[] Protect(ReadOnlySpan<byte> plaintext)
    {
        byte[] nonce = new byte[EcosysCrypto.NonceLength];
        RandomNumberGenerator.Fill(nonce);

        byte[] ciphertextPlusTag = EcosysCrypto.EncryptAesGcm(_key32, nonce, plaintext, MagicHeader);
        byte[] output = new byte[MagicHeader.Length + nonce.Length + ciphertextPlusTag.Length];

        MagicHeader.CopyTo(output, 0);
        nonce.CopyTo(output, MagicHeader.Length);
        ciphertextPlusTag.CopyTo(output, MagicHeader.Length + nonce.Length);
        return output;
    }

    public byte[] Unprotect(ReadOnlySpan<byte> protectedData)
    {
        int minLength = MagicHeader.Length + EcosysCrypto.NonceLength + EcosysCrypto.TagLength;
        if (protectedData.Length < minLength)
        {
            throw new CryptographicException("Protected trust store payload is truncated.");
        }

        if (!protectedData[..MagicHeader.Length].SequenceEqual(MagicHeader))
        {
            throw new CryptographicException("Protected trust store payload has an invalid header.");
        }

        ReadOnlySpan<byte> nonce = protectedData.Slice(MagicHeader.Length, EcosysCrypto.NonceLength);
        ReadOnlySpan<byte> ciphertextPlusTag = protectedData[(MagicHeader.Length + EcosysCrypto.NonceLength)..];
        return EcosysCrypto.DecryptAesGcm(_key32, nonce, ciphertextPlusTag, MagicHeader);
    }
}

public interface ITrustedDeviceStore
{
    Task UpsertAsync(TrustedDevice device, CancellationToken cancellationToken = default);
    Task<TrustedDevice?> GetByIdAsync(string deviceId, CancellationToken cancellationToken = default);
    Task<TrustedDevice?> GetActiveByIdAsync(string deviceId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TrustedDevice>> ListAsync(CancellationToken cancellationToken = default);
    Task<bool> RevokeAsync(string deviceId, CancellationToken cancellationToken = default);
    Task<bool> RemoveAsync(string deviceId, CancellationToken cancellationToken = default);
}

public sealed class TrustedDeviceStore : ITrustedDeviceStore, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private readonly string _storeFilePath;
    private readonly IDataProtector _protector;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TrustedDeviceStore(string storeFilePath, IDataProtector? protector = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeFilePath);
        _storeFilePath = Path.GetFullPath(storeFilePath);
        _protector = protector ?? CreateDefaultProtector();
    }

    public static IDataProtector CreateDefaultProtector(byte[]? nonWindowsKey32 = null)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsDpapiDataProtector();
        }

        if (nonWindowsKey32 is null)
        {
            throw new PlatformNotSupportedException(
                "DPAPI is only available on Windows. Provide an explicit AesGcmKeyDataProtector on non-Windows platforms.");
        }

        return new AesGcmKeyDataProtector(nonWindowsKey32);
    }

    public async Task UpsertAsync(TrustedDevice device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        string normalizedId = NormalizeId(device.DeviceId);
        TrustedDevice normalizedDevice = device with { DeviceId = normalizedId };

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<string, TrustedDevice> devices = await LoadInternalAsync(cancellationToken).ConfigureAwait(false);
            devices[normalizedId] = normalizedDevice;
            await SaveInternalAsync(devices, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TrustedDevice?> GetByIdAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        string normalizedId = NormalizeId(deviceId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<string, TrustedDevice> devices = await LoadInternalAsync(cancellationToken).ConfigureAwait(false);
            return devices.GetValueOrDefault(normalizedId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TrustedDevice?> GetActiveByIdAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        TrustedDevice? device = await GetByIdAsync(deviceId, cancellationToken).ConfigureAwait(false);
        return device is { IsRevoked: false } ? device : null;
    }

    public async Task<IReadOnlyList<TrustedDevice>> ListAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<string, TrustedDevice> devices = await LoadInternalAsync(cancellationToken).ConfigureAwait(false);
            return devices.Values
                .OrderBy(d => d.PairedAtUtc)
                .ThenBy(d => d.DeviceId, StringComparer.Ordinal)
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RevokeAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        string normalizedId = NormalizeId(deviceId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<string, TrustedDevice> devices = await LoadInternalAsync(cancellationToken).ConfigureAwait(false);
            if (!devices.TryGetValue(normalizedId, out TrustedDevice? existing))
            {
                return false;
            }

            devices[normalizedId] = existing with { IsRevoked = true };
            await SaveInternalAsync(devices, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RemoveAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        string normalizedId = NormalizeId(deviceId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<string, TrustedDevice> devices = await LoadInternalAsync(cancellationToken).ConfigureAwait(false);
            if (!devices.Remove(normalizedId))
            {
                return false;
            }

            await SaveInternalAsync(devices, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task<Dictionary<string, TrustedDevice>> LoadInternalAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_storeFilePath))
        {
            return new Dictionary<string, TrustedDevice>(StringComparer.Ordinal);
        }

        byte[] protectedBytes = await File.ReadAllBytesAsync(_storeFilePath, cancellationToken).ConfigureAwait(false);
        if (protectedBytes.Length == 0)
        {
            return new Dictionary<string, TrustedDevice>(StringComparer.Ordinal);
        }

        byte[] plaintextBytes = _protector.Unprotect(protectedBytes);
        string json = Encoding.UTF8.GetString(plaintextBytes);
        List<TrustedDevice>? list = JsonSerializer.Deserialize<List<TrustedDevice>>(json, JsonOptions);
        if (list is null)
        {
            return new Dictionary<string, TrustedDevice>(StringComparer.Ordinal);
        }

        var map = new Dictionary<string, TrustedDevice>(StringComparer.Ordinal);
        foreach (TrustedDevice item in list)
        {
            string id = NormalizeId(item.DeviceId);
            map[id] = item with { DeviceId = id };
        }

        return map;
    }

    private async Task SaveInternalAsync(Dictionary<string, TrustedDevice> devices, CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(_storeFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        List<TrustedDevice> list = devices.Values.ToList();
        byte[] plaintextBytes = JsonSerializer.SerializeToUtf8Bytes(list, JsonOptions);
        byte[] protectedBytes = _protector.Protect(plaintextBytes);

        string tempPath = $"{_storeFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(tempPath, protectedBytes, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, _storeFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static string NormalizeId(string deviceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        return deviceId.Trim().ToLowerInvariant();
    }
}

public sealed class InMemoryTrustedDeviceStore : ITrustedDeviceStore
{
    private readonly Dictionary<string, TrustedDevice> _devices = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    public Task UpsertAsync(TrustedDevice device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        cancellationToken.ThrowIfCancellationRequested();
        string id = device.DeviceId.Trim().ToLowerInvariant();
        lock (_sync)
        {
            _devices[id] = device with { DeviceId = id };
        }

        return Task.CompletedTask;
    }

    public Task<TrustedDevice?> GetByIdAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        cancellationToken.ThrowIfCancellationRequested();
        string id = deviceId.Trim().ToLowerInvariant();
        lock (_sync)
        {
            return Task.FromResult(_devices.GetValueOrDefault(id));
        }
    }

    public Task<TrustedDevice?> GetActiveByIdAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        cancellationToken.ThrowIfCancellationRequested();
        string id = deviceId.Trim().ToLowerInvariant();
        lock (_sync)
        {
            TrustedDevice? found = _devices.GetValueOrDefault(id);
            return Task.FromResult(found is { IsRevoked: false } ? found : null);
        }
    }

    public Task<IReadOnlyList<TrustedDevice>> ListAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            IReadOnlyList<TrustedDevice> snapshot = _devices.Values
                .OrderBy(d => d.PairedAtUtc)
                .ThenBy(d => d.DeviceId, StringComparer.Ordinal)
                .ToArray();
            return Task.FromResult(snapshot);
        }
    }

    public Task<bool> RevokeAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        cancellationToken.ThrowIfCancellationRequested();
        string id = deviceId.Trim().ToLowerInvariant();
        lock (_sync)
        {
            if (!_devices.TryGetValue(id, out TrustedDevice? existing))
            {
                return Task.FromResult(false);
            }

            _devices[id] = existing with { IsRevoked = true };
            return Task.FromResult(true);
        }
    }

    public Task<bool> RemoveAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        cancellationToken.ThrowIfCancellationRequested();
        string id = deviceId.Trim().ToLowerInvariant();
        lock (_sync)
        {
            return Task.FromResult(_devices.Remove(id));
        }
    }
}
