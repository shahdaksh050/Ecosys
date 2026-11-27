using Ecosys.Core.Crypto;
using Ecosys.Core.Pairing;
using Xunit;

namespace Ecosys.Core.Tests;

public sealed class PairingQrPayloadTests
{
    [Fact]
    public void RoundTrip_PreservesBase64PlusSlashEquals_SpecialDeviceNames_AndLeadingZeroCode()
    {
        // Craft a 32-byte key whose Base64 encoding contains '+', '/', and '='
        byte[] pk = Convert.FromBase64String("hSDw+Ykwp1R0i33ctD73Wg2/Og0mOBr066SpjqqbTmo=");
        Assert.Contains("+", Convert.ToBase64String(pk));
        Assert.Contains("/", Convert.ToBase64String(pk));
        Assert.EndsWith("=", Convert.ToBase64String(pk));

        var original = new PairingQrPayload(
            1,
            "550e8400-e29b-41d4-a716-446655440000",
            "Daksh's iPhone 16 Pro & Studio",
            8443,
            pk,
            "004219");

        string uri = original.ToUriString();
        bool ok = PairingQrPayload.TryParse(uri, out PairingQrPayload? parsed, out string? error);

        Assert.True(ok, error);
        Assert.NotNull(parsed);
        Assert.Equal(1, parsed!.Version);
        Assert.Equal(original.DeviceId, parsed.DeviceId);
        Assert.Equal(original.DeviceName, parsed.DeviceName);
        Assert.Equal(original.Port, parsed.Port);
        Assert.Equal(original.PublicKey, parsed.PublicKey);
        Assert.Equal("004219", parsed.PairingCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://pair?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=8443&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=123456")]
    [InlineData("ecosys://other?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=8443&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=123456")]
    [InlineData("ecosys://pair?v=2&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=8443&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=123456")]
    [InlineData("ecosys://pair?v=1&id=not-a-uuid&name=PC&port=8443&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=123456")]
    [InlineData("ecosys://pair?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=0&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=123456")]
    [InlineData("ecosys://pair?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=70000&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=123456")]
    [InlineData("ecosys://pair?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=8443&pk=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA%3D&code=123456")]
    [InlineData("ecosys://pair?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=8443&pk=AAAA&code=123456")]
    [InlineData("ecosys://pair?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=8443&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=12345")]
    [InlineData("ecosys://pair?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=8443&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=1234567")]
    [InlineData("ecosys://pair?v=1&id=550e8400-e29b-41d4-a716-446655440000&name=PC&port=8443&pk=hSDwCYkwp1R0i33ctD73Wg2%2FOg0mOBr066SpjqqbTmo%3D&code=12ab56")]
    public void TryParse_RejectsMalformedInputs(string badUri)
    {
        bool ok = PairingQrPayload.TryParse(badUri, out PairingQrPayload? parsed, out string? error);
        Assert.False(ok);
        Assert.Null(parsed);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void GeneratedKeyPair_RoundTripsCleanly()
    {
        X25519KeyPair kp = EcosysCrypto.GenerateX25519KeyPair();
        var qr = new PairingQrPayload(1, Guid.NewGuid().ToString("D"), "Workstation", 9443, kp.PublicKey, "908172");
        Assert.True(PairingQrPayload.TryParse(qr.ToUriString(), out PairingQrPayload? parsed, out _));
        Assert.Equal(kp.PublicKey, parsed!.PublicKey);
    }
}
