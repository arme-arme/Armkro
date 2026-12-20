using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Armchro.Core.Updates;

/// <summary>An update was refused or could not be installed. The message is shown to the user.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Describes one Windows build that can be installed as an update. Published next to the package in a GitHub release,
/// together with a signature over the exact bytes of this file (tools/sign-update.ps1). Nothing else about a release
/// (its title, tag, or the hash GitHub shows) is trusted.
/// </summary>
public sealed partial record UpdateManifest
{
    public const string FileName = "armchro-win-x64.update.json";
    public const string SignatureFileName = FileName + ".sig";
    public const string ExpectedProduct = "Armchro";
    public const string ExpectedPlatform = "win-x64";
    public const int MaxManifestBytes = 64 * 1024;
    public const long MaxFileBytes = 1024L * 1024 * 1024;

    public string Product { get; init; } = string.Empty;

    public string Platform { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public string BuildId { get; init; } = string.Empty;

    /// <summary>UTC build time as yyyyMMddHHmm. Only a higher number counts as newer, so an old release cannot be offered again.</summary>
    public long BuildNumber { get; init; }

    public string Package { get; init; } = string.Empty;

    public long PackageBytes { get; init; }

    public string PackageSha256 { get; init; } = string.Empty;

    public long ExeBytes { get; init; }

    public string ExeSha256 { get; init; } = string.Empty;

    /// <summary>
    /// Checks the signature over <paramref name="manifest"/> and then every field. Throws <see cref="UpdateException"/>
    /// unless everything is right; the content is not even parsed before the signature is verified.
    /// </summary>
    public static UpdateManifest Verify(byte[] manifest, byte[] signatureFile, IReadOnlyList<string> trustedKeys)
    {
        if (manifest.Length is 0 or > MaxManifestBytes || signatureFile.Length is 0 or > 1024)
        {
            throw new UpdateException("The update description is damaged.");
        }

        if (!IsSigned(manifest, signatureFile, trustedKeys))
        {
            throw new UpdateException("The update is not signed with Armchro's update key, so it was refused.");
        }

        UpdateManifest? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(manifest, UpdateJson.Default.UpdateManifest);
        }
        catch (JsonException ex)
        {
            throw new UpdateException("The update description is damaged.", ex);
        }

        if (parsed is null || parsed.Product != ExpectedProduct || parsed.Platform != ExpectedPlatform)
        {
            throw new UpdateException("The update is not for Armchro on Windows.");
        }

        if (parsed.BuildNumber <= 0
            || !SafeName().IsMatch(parsed.Package) || !parsed.Package.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            || !SafeName().IsMatch(parsed.Version) || !BuildIdText().IsMatch(parsed.BuildId)
            || !Sha256Text().IsMatch(parsed.PackageSha256) || !Sha256Text().IsMatch(parsed.ExeSha256)
            || parsed.PackageBytes is <= 0 or > MaxFileBytes || parsed.ExeBytes is <= 0 or > MaxFileBytes)
        {
            throw new UpdateException("The update description is incomplete.");
        }

        return parsed;
    }

    private static bool IsSigned(byte[] content, byte[] signatureFile, IReadOnlyList<string> trustedKeys)
    {
        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(Encoding.ASCII.GetString(signatureFile).Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        if (signature.Length != 64)
        {
            return false;
        }

        foreach (var key in trustedKeys)
        {
            var point = Convert.FromBase64String(key);
            using var ecdsa = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = point[..32], Y = point[32..] },
            });
            if (ecdsa.VerifyData(content, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A plain file name (no path, nothing a command line could read as an option).</summary>
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,99}\z")]
    internal static partial Regex SafeName();

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._+-]{0,99}\z")]
    private static partial Regex BuildIdText();

    [GeneratedRegex(@"\A[0-9a-fA-F]{64}\z")]
    private static partial Regex Sha256Text();
}

/// <summary>Public halves of the keys that may sign updates (base64 of the P-256 point X then Y).</summary>
public static class UpdateKeys
{
    /// <summary>
    /// The private half was created on the developer's PC by tools/sign-update.ps1 as a Windows key that cannot be
    /// exported; it is not in the repository or on GitHub.
    /// </summary>
    public static readonly IReadOnlyList<string> Trusted = ["YkAs1KL3uWtIhghpBbfCJIOtC4JoAhkJ9t5dvzmb0ehCjayk4VJ1pay5He8ng9zukFKcnUzBBRC907rmefE7Yw=="];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(UpdateManifest))]
[JsonSerializable(typeof(PendingAction))]
[JsonSerializable(typeof(InstalledUpdate))]
[JsonSerializable(typeof(BuildBackup))]
internal sealed partial class UpdateJson : JsonSerializerContext;
