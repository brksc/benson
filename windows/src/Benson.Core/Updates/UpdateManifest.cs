using System.Reflection;
using System.Text.Json;
using Benson.Core.Networking;
using Org.BouncyCastle.Math.EC.Rfc8032;

namespace Benson.Core.Updates;

/// <summary>An update that failed a safety check. It is thrown away and never installed.</summary>
public sealed class UpdateRefusedException(string message) : Exception(message);

/// <summary>What this build trusts: the public key and the address of the update manifest, both fixed at build time.</summary>
public static class UpdateTrust
{
    private const string KeyResource = "update-public-key.txt";

    /// <summary>The key from Resources/update-public-key.txt, or null in a build made before it was set.</summary>
    public static byte[]? PublicKey { get; } = ReadKey();

    public static string ManifestUrl { get; } = typeof(UpdateTrust).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "BensonUpdateManifestUrl")?.Value ?? string.Empty;

    private static byte[]? ReadKey()
    {
        using var stream = typeof(UpdateTrust).Assembly.GetManifestResourceStream(KeyResource);
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return ParseKey(reader.ReadToEnd());
    }

    /// <summary>The key on the first line that is not a comment: 32 bytes in base64, as Sparkle prints it.</summary>
    public static byte[]? ParseKey(string text)
    {
        string? line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && l[0] != '#');
        if (line is null) return null;
        try
        {
            byte[] key = Convert.FromBase64String(line);
            return key.Length == Ed25519.PublicKeySize ? key : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

public sealed record UpdateFile(string Platform, string Name, Uri Url, long Size, string Sha256);

/// <summary>
/// The signed description of a release (benson-update.json, attached to every GitHub release): its version, and the
/// address, size and SHA-256 of each archive. The file holds the manifest and its Ed25519 signature side by side, so
/// the two can never come from different releases.
/// </summary>
public sealed record UpdateManifest(string Version, IReadOnlyList<UpdateFile> Files)
{
    public const int MaxBytes = 262_144;

    public string Tag => "v" + Version;

    public UpdateFile? FileFor(string platform) =>
        Files.FirstOrDefault(f => string.Equals(f.Platform, platform, StringComparison.Ordinal));

    /// <summary>Reads a manifest after checking its signature. Nothing in it is looked at before that.</summary>
    /// <exception cref="UpdateRefusedException">It is unsigned, wrongly signed, or not a Benson manifest.</exception>
    public static UpdateManifest Verify(ReadOnlySpan<byte> file, byte[] publicKey)
    {
        if (file.Length is 0 or > MaxBytes) throw new UpdateRefusedException("The update manifest has an unexpected size.");
        byte[] manifest, signature;
        try
        {
            using var envelope = JsonDocument.Parse(file.ToArray());
            manifest = envelope.RootElement.GetProperty("manifest").GetBytesFromBase64();
            signature = envelope.RootElement.GetProperty("signature").GetBytesFromBase64();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            throw new UpdateRefusedException("The update manifest is not signed.");
        }
        if (!IsSigned(manifest, signature, publicKey))
            throw new UpdateRefusedException("The update manifest has a wrong signature.");
        return Parse(manifest);
    }

    public static bool IsSigned(byte[] message, byte[] signature, byte[] publicKey) =>
        signature.Length == Ed25519.SignatureSize
        && publicKey.Length == Ed25519.PublicKeySize
        && Ed25519.Verify(signature, 0, publicKey, 0, message, 0, message.Length);

    private static UpdateManifest Parse(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.GetProperty("product").GetString() != "Benson" || root.GetProperty("format").GetInt32() != 1)
                throw new UpdateRefusedException("The update manifest is not for this app.");
            string version = root.GetProperty("version").GetString() ?? string.Empty;
            if (UpdateChecker.ParseVersion(version) is null || version[0] is 'v' or 'V')
                throw new UpdateRefusedException("The update manifest has no usable version.");
            var files = root.GetProperty("files").EnumerateArray().Select(f => new UpdateFile(
                f.GetProperty("platform").GetString()!,
                f.GetProperty("name").GetString()!,
                new Uri(f.GetProperty("url").GetString()!, UriKind.Absolute),
                f.GetProperty("size").GetInt64(),
                f.GetProperty("sha256").GetString()!)).ToList();
            foreach (var f in files)
            {
                bool safeUrl = f.Url.Scheme == Uri.UriSchemeHttps || (f.Url.Scheme == Uri.UriSchemeHttp && f.Url.IsLoopback);
                if (!safeUrl || f.Size <= 0 || f.Sha256.Length != 64 || f.Name != Path.GetFileName(f.Name))
                    throw new UpdateRefusedException("The update manifest lists an unusable file.");
            }
            return new UpdateManifest(version, files);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException or ArgumentException)
        {
            throw new UpdateRefusedException("The update manifest could not be read.");
        }
    }
}
