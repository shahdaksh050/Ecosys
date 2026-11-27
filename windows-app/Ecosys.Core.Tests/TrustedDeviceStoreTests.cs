using System.Security.Cryptography;
using System.Text;
using Ecosys.Core.Crypto;
using Ecosys.Core.Trust;
using Xunit;

namespace Ecosys.Core.Tests;

public sealed class TrustedDeviceStoreTests
{
    private static TrustedDevice MakeDevice(string id, string name = "Daksh iPhone")
    {
        X25519KeyPair kp = EcosysCrypto.GenerateX25519KeyPair();
        byte[] sessionKey = new byte[32];
        RandomNumberGenerator.Fill(sessionKey);
        return new TrustedDevice(
            id,
            name,
            "iOS",
            kp.PublicKey,
            sessionKey,
            AutoAcceptTransfers: true,
            IsRevoked: false,
            PairedAtUtc: DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task AesGcmStore_PersistsEncryptedDataAndSupportsRevokeAndRemove()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ecosys-trust-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string storePath = Path.Combine(tempDir, "trusted_devices.dat");
        byte[] protectionKey = new byte[32];
        RandomNumberGenerator.Fill(protectionKey);

        try
        {
            TrustedDevice device = MakeDevice("11111111-1111-4111-8111-111111111111", "SecretPhoneName");
            using (var store = new TrustedDeviceStore(storePath, new AesGcmKeyDataProtector(protectionKey)))
            {
                await store.UpsertAsync(device);
            }

            // Disk file must NOT contain plaintext JSON, device name, or raw session key
            byte[] rawOnDisk = await File.ReadAllBytesAsync(storePath);
            string diskText = Encoding.UTF8.GetString(rawOnDisk);
            Assert.DoesNotContain("SecretPhoneName", diskText, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToBase64String(device.SessionKey), diskText, StringComparison.Ordinal);

            // Re-open in a fresh store instance
            using (var reopened = new TrustedDeviceStore(storePath, new AesGcmKeyDataProtector(protectionKey)))
            {
                TrustedDevice? loaded = await reopened.GetActiveByIdAsync("11111111-1111-4111-8111-111111111111");
                Assert.NotNull(loaded);
                Assert.Equal("SecretPhoneName", loaded!.DeviceName);
                Assert.Equal(device.SessionKey, loaded.SessionKey);

                // Revoke blocks GetActiveByIdAsync but keeps audit record in GetByIdAsync
                Assert.True(await reopened.RevokeAsync(device.DeviceId));
                Assert.Null(await reopened.GetActiveByIdAsync(device.DeviceId));
                TrustedDevice? revoked = await reopened.GetByIdAsync(device.DeviceId);
                Assert.NotNull(revoked);
                Assert.True(revoked!.IsRevoked);

                // Remove deletes completely
                Assert.True(await reopened.RemoveAsync(device.DeviceId));
                Assert.Null(await reopened.GetByIdAsync(device.DeviceId));
                Assert.Empty(await reopened.ListAsync());
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task WindowsDpapiStore_PersistsWhenRunningOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string tempDir = Path.Combine(Path.GetTempPath(), $"ecosys-dpapi-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string storePath = Path.Combine(tempDir, "dpapi_devices.dat");

        try
        {
            TrustedDevice device = MakeDevice("22222222-2222-4222-8222-222222222222", "DpapiPhone");
            using (var store = new TrustedDeviceStore(storePath))
            {
                await store.UpsertAsync(device);
            }

            byte[] rawOnDisk = await File.ReadAllBytesAsync(storePath);
            Assert.DoesNotContain("DpapiPhone", Encoding.UTF8.GetString(rawOnDisk), StringComparison.Ordinal);

            using (var reopened = new TrustedDeviceStore(storePath))
            {
                TrustedDevice? loaded = await reopened.GetActiveByIdAsync(device.DeviceId);
                Assert.NotNull(loaded);
                Assert.Equal(device.SessionKey, loaded!.SessionKey);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ConcurrentUpserts_DoNotCorruptStore()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ecosys-conc-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string storePath = Path.Combine(tempDir, "conc_devices.dat");
        byte[] key = new byte[32];
        RandomNumberGenerator.Fill(key);

        try
        {
            using var store = new TrustedDeviceStore(storePath, new AesGcmKeyDataProtector(key));
            Task[] tasks = Enumerable.Range(0, 12)
                .Select(i => store.UpsertAsync(MakeDevice(Guid.NewGuid().ToString("D"), $"Device-{i}")))
                .ToArray();
            await Task.WhenAll(tasks);

            IReadOnlyList<TrustedDevice> list = await store.ListAsync();
            Assert.Equal(12, list.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task InMemoryStore_SupportsCrudLifecycle()
    {
        var store = new InMemoryTrustedDeviceStore();
        TrustedDevice device = MakeDevice("33333333-3333-4333-8333-333333333333");
        await store.UpsertAsync(device);
        Assert.NotNull(await store.GetActiveByIdAsync(device.DeviceId.ToUpperInvariant()));
        Assert.True(await store.RevokeAsync(device.DeviceId));
        Assert.Null(await store.GetActiveByIdAsync(device.DeviceId));
        Assert.True(await store.RemoveAsync(device.DeviceId));
        Assert.Empty(await store.ListAsync());
    }
}
