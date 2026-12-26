using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nearclip.Core;

/// <summary>The newest version on GitHub, for the edition that replaces itself (PROTOCOL.md §17.2). Nothing that is said about it is trusted.</summary>
/// <param name="File">The ZIP for this processor.</param>
/// <param name="Sums">SHA256SUMS.txt.</param>
public sealed record AppRelease(Version Version, Uri File, long Size, Uri Sums, Uri Signature)
{
    const string Repository = "ivLis-Studio/nearclip";
    public static readonly Uri Feed = new($"https://api.github.com/repos/{Repository}/releases/latest");
    /// <summary>Whoever has the other half of this key makes the versions. It is the same one in the Mac app.</summary>
    public const string Key = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEEwKLvhi0av7zbLtu0e5vPw/YMOaOlUmVIS+Lpv2ML8EwBq+r2C/x72CDtYuujYS13cZRka9sS/n0D6DYCbLqbw==";
    /// <summary>Nobody has to download more than this before it turns out to be something else.</summary>
    const long MostBytes = 1 << 30;

    /// <summary>The page of a version, for people.</summary>
    public static Uri Page(Version version) => new($"https://github.com/{Repository}/releases/tag/v{version}");

    /// <summary>"1.10.0" and nothing else. The three numbers are compared one by one, so this is newer than "1.9.1".</summary>
    public static Version? ParseVersion(string text)
    {
        var parts = text.Split('.');
        return parts.Length == 3 && parts.All(p => p.Length is >= 1 and <= 6 && p.All(char.IsAsciiDigit)) ? new Version(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2])) : null;
    }

    /// <summary>The answer of GitHub. Null when it is not a version for everybody, or when something of it is missing.</summary>
    /// <param name="file">The name of the ZIP for this processor.</param>
    /// <param name="feed">Where the answer comes from.</param>
    public static AppRelease? Read(ReadOnlyMemory<byte> answer, string file, Uri feed)
    {
        try
        {
            using var json = JsonDocument.Parse(answer);
            return Read(json.RootElement, file, feed);
        }
        catch (JsonException) { return null; }
    }

    static AppRelease? Read(JsonElement release, string file, Uri feed)
    {
        if (WireJson.Bool(release, "draft") == true || WireJson.Bool(release, "prerelease") == true ||
            WireJson.Str(release, "tag_name") is not ['v', .. var number] || ParseVersion(number) is not { } version) return null;
        return Asset(file) is var (zip, size) && Asset("SHA256SUMS.txt") is var (sums, _) && Asset("SHA256SUMS.txt.sig") is var (signature, _)
            ? new(version, zip, size, sums, signature) : null;

        (Uri Address, long Size)? Asset(string name) =>
            WireJson.Arr(release, "assets").Where(a => WireJson.Str(a, "name") == name).Select(a => (JsonElement?)a).FirstOrDefault() is { } asset &&
            Uri.TryCreate(WireJson.Str(asset, "browser_download_url"), UriKind.Absolute, out var address) && IsAllowed(address, feed) &&
            WireJson.Long(asset, "size") is { } bytes and > 0 and <= MostBytes ? (address, bytes) : null;
    }

    /// <summary>Only https, also after a redirect. A server for tests on this PC has no certificate.</summary>
    public static bool IsAllowed(Uri address, Uri feed) => address.Scheme == Uri.UriSchemeHttps || (IsHere(address) && IsHere(feed));

    static bool IsHere(Uri address) => address.Scheme == Uri.UriSchemeHttp && address.IsLoopback;

    /// <summary>Whether the file with this name and this SHA-256 is one of the version: the list of sums is signed and has it, once.</summary>
    /// <param name="signature">ECDSA, DER in Base64, as "openssl dgst -sha256 -sign" and "openssl base64" write it.</param>
    public static bool IsGenuine(ReadOnlySpan<byte> digest, string name, byte[] sums, byte[] signature, string key = Key)
    {
        try
        {
            using var signer = ECDsa.Create();
            signer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            if (!signer.VerifyData(sums, Convert.FromBase64String(Encoding.ASCII.GetString(signature)), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)) return false;
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { return false; }
        // "<sum>  <name>", or "<sum> *<name>" where it was read as binary.
        var lines = Encoding.UTF8.GetString(sums).Split('\n').Select(line => line.TrimEnd('\r'))
            .Where(line => line.EndsWith("  " + name, StringComparison.Ordinal) || line.EndsWith(" *" + name, StringComparison.Ordinal)).ToList();
        return lines.Count == 1 && lines[0][..^(name.Length + 2)] == Hex.Encode(digest);
    }
}
