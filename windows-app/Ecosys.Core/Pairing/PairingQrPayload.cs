using System.Text.RegularExpressions;
using Ecosys.Core.Crypto;

namespace Ecosys.Core.Pairing;

public sealed partial record PairingQrPayload(
    int Version,
    string DeviceId,
    string DeviceName,
    int Port,
    byte[] PublicKey,
    string PairingCode)
{
    public const int CurrentVersion = 1;
    public const string Scheme = "ecosys";
    public const string Host = "pair";

    [GeneratedRegex("^[0-9]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex SixDigitCodeRegex();

    public string PublicKeyBase64 => Convert.ToBase64String(PublicKey);

    public string ToUriString()
    {
        if (Version != CurrentVersion)
        {
            throw new ArgumentOutOfRangeException(nameof(Version), $"Unsupported QR payload version {Version}.");
        }

        if (!Guid.TryParseExact(DeviceId, "D", out Guid parsedGuid))
        {
            throw new ArgumentException("DeviceId must be a valid canonical UUID.", nameof(DeviceId));
        }

        string trimmedName = DeviceName?.Trim() ?? string.Empty;
        if (trimmedName.Length == 0 || trimmedName.Length > 64)
        {
            throw new ArgumentException("DeviceName must be 1..64 characters.", nameof(DeviceName));
        }

        if (Port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(Port), "Port must be between 1 and 65535.");
        }

        if (PublicKey is null || PublicKey.Length != EcosysCrypto.KeyLength || EcosysCrypto.IsAllZero(PublicKey))
        {
            throw new ArgumentException("PublicKey must be 32 non-zero bytes.", nameof(PublicKey));
        }

        if (string.IsNullOrEmpty(PairingCode) || !SixDigitCodeRegex().IsMatch(PairingCode))
        {
            throw new ArgumentException("PairingCode must be exactly 6 ASCII digits.", nameof(PairingCode));
        }

        string normalizedId = parsedGuid.ToString("D").ToLowerInvariant();
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{Scheme}://{Host}?v={CurrentVersion}&id={Uri.EscapeDataString(normalizedId)}&name={Uri.EscapeDataString(trimmedName)}&port={Port}&pk={Uri.EscapeDataString(PublicKeyBase64)}&code={PairingCode}");
    }

    public static bool TryParse(string? uriString, out PairingQrPayload? payload, out string? error)
    {
        payload = null;
        error = null;

        if (string.IsNullOrWhiteSpace(uriString))
        {
            error = "QR URI cannot be empty.";
            return false;
        }

        if (!Uri.TryCreate(uriString.Trim(), UriKind.Absolute, out Uri? uri))
        {
            error = "Invalid URI format.";
            return false;
        }

        if (!string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase))
        {
            error = "URI must use ecosys://pair scheme and host.";
            return false;
        }

        var queryParams = new Dictionary<string, string>(StringComparer.Ordinal);
        string rawQuery = uri.Query.TrimStart('?');
        if (rawQuery.Length == 0)
        {
            error = "QR URI missing query parameters.";
            return false;
        }

        foreach (string segment in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eqIndex = segment.IndexOf('=', StringComparison.Ordinal);
            if (eqIndex <= 0)
            {
                error = $"Malformed query parameter '{segment}'.";
                return false;
            }

            string key = Uri.UnescapeDataString(segment[..eqIndex]);
            string value = Uri.UnescapeDataString(segment[(eqIndex + 1)..]);
            queryParams[key] = value;
        }

        if (!queryParams.TryGetValue("v", out string? vStr) ||
            !int.TryParse(vStr, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int version) ||
            version != CurrentVersion)
        {
            error = "Unsupported or missing QR version 'v'.";
            return false;
        }

        if (!queryParams.TryGetValue("id", out string? idStr) ||
            !Guid.TryParseExact(idStr, "D", out Guid parsedGuid))
        {
            error = "Invalid or missing UUID 'id'.";
            return false;
        }

        if (!queryParams.TryGetValue("name", out string? nameStr))
        {
            error = "Missing device name 'name'.";
            return false;
        }

        string trimmedName = nameStr.Trim();
        if (trimmedName.Length == 0 || trimmedName.Length > 64)
        {
            error = "Device name 'name' must be 1..64 characters.";
            return false;
        }

        if (!queryParams.TryGetValue("port", out string? portStr) ||
            !int.TryParse(portStr, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int port) ||
            port is < 1 or > 65535)
        {
            error = "Port 'port' must be between 1 and 65535.";
            return false;
        }

        if (!queryParams.TryGetValue("pk", out string? pkStr) || string.IsNullOrWhiteSpace(pkStr))
        {
            error = "Missing public key 'pk'.";
            return false;
        }

        byte[] publicKey;
        try
        {
            publicKey = Convert.FromBase64String(pkStr);
        }
        catch (FormatException)
        {
            error = "Public key 'pk' is not valid Base64.";
            return false;
        }

        if (publicKey.Length != EcosysCrypto.KeyLength || EcosysCrypto.IsAllZero(publicKey))
        {
            error = "Public key 'pk' must be 32 non-zero bytes.";
            return false;
        }

        if (!queryParams.TryGetValue("code", out string? codeStr) || !SixDigitCodeRegex().IsMatch(codeStr))
        {
            error = "Pairing code 'code' must be exactly 6 ASCII digits.";
            return false;
        }

        payload = new PairingQrPayload(
            version,
            parsedGuid.ToString("D").ToLowerInvariant(),
            trimmedName,
            port,
            publicKey,
            codeStr);
        return true;
    }
}
