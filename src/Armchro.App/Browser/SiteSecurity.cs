using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Armchro.App.Infrastructure;

namespace Armchro.App.Browser;

public enum ConnectionKind
{
    None,
    Secure,
    NotSecure,
    Broken,
    Internal,
    File,
}

public sealed record CertificateSummary(
    string Subject,
    string Issuer,
    DateTime ValidFrom,
    DateTime ValidTo,
    string SerialNumber,
    string Sha256,
    string SignatureAlgorithm,
    string PublicKey,
    IReadOnlyList<string> AlternativeNames,
    IReadOnlyList<string> Chain);

/// <summary>Connection and certificate state of the page in a tab (from the engine's security state).</summary>
public sealed record SiteSecurity(
    ConnectionKind Kind,
    string? Protocol,
    string? KeyExchange,
    string? Cipher,
    CertificateSummary? Certificate,
    string? Problem)
{
    public static readonly SiteSecurity None = new(ConnectionKind.None, null, null, null, null, null);

    public string Glyph => Kind switch
    {
        ConnectionKind.Secure => Glyphs.Lock,
        ConnectionKind.NotSecure or ConnectionKind.Broken => Glyphs.Warning,
        ConnectionKind.File => Glyphs.Page,
        _ => Glyphs.Info,
    };

    public string Headline => Kind switch
    {
        ConnectionKind.Secure => "Connection is secure",
        ConnectionKind.NotSecure => "Connection is not secure",
        ConnectionKind.Broken => "This site has a security problem",
        ConnectionKind.Internal => "Armchro page",
        ConnectionKind.File => "Local or shared file",
        _ => "Page information",
    };

    public string Description => Kind switch
    {
        ConnectionKind.Secure => "Information you send to this site (passwords, card numbers) is encrypted in transit.",
        ConnectionKind.NotSecure => "This page is not using HTTPS. Don't enter passwords or payment details here.",
        ConnectionKind.Broken => Problem ?? "The page is served over HTTPS but some content or the certificate is not trustworthy.",
        ConnectionKind.Internal => "This page is built into Armchro.",
        ConnectionKind.File => "This file is on your computer or network.",
        _ => string.Empty,
    };

    public static SiteSecurity ForUrl(string? url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return None;
        }

        if (Services.WebAssets.IsInternal(url))
        {
            return None with { Kind = ConnectionKind.Internal };
        }

        if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return None with { Kind = ConnectionKind.File };
        }

        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            var host = Core.Navigation.DomainUtils.GetHost(url);
            return host is "localhost" or "127.0.0.1" or "::1" ? None : None with { Kind = ConnectionKind.NotSecure };
        }

        return None;
    }

    /// <summary>Parses the DevTools "Security.visibleSecurityStateChanged" payload.</summary>
    public static SiteSecurity FromDevTools(string json, string? pageUrl)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("visibleSecurityState", out var state))
            {
                return ForUrl(pageUrl);
            }

            var level = state.TryGetProperty("securityState", out var s) ? s.GetString() : null;
            string? protocol = null, keyExchange = null, cipher = null, problem = null;
            CertificateSummary? certificate = null;
            if (state.TryGetProperty("certificateSecurityState", out var cert) && cert.ValueKind == JsonValueKind.Object)
            {
                protocol = Str(cert, "protocol");
                keyExchange = Str(cert, "keyExchangeGroup") is { Length: > 0 } group ? $"{Str(cert, "keyExchange")} {group}".Trim() : Str(cert, "keyExchange");
                cipher = Str(cert, "cipher");
                if (Str(cert, "certificateNetworkError") is { Length: > 0 } error)
                {
                    problem = "Certificate error: " + error;
                }
                else if (cert.TryGetProperty("certificateHasSha1Signature", out var sha1) && sha1.ValueKind == JsonValueKind.True)
                {
                    problem = "The certificate uses an obsolete SHA-1 signature.";
                }

                if (cert.TryGetProperty("certificate", out var chain) && chain.ValueKind == JsonValueKind.Array)
                {
                    certificate = ParseChain(chain.EnumerateArray().Select(e => e.GetString()).OfType<string>().ToList());
                }
            }

            var kind = level switch
            {
                "secure" => ConnectionKind.Secure,
                "insecure-broken" => ConnectionKind.Broken,
                "insecure" => ConnectionKind.NotSecure,
                _ => ForUrl(pageUrl).Kind,
            };
            if (kind == ConnectionKind.Secure && problem != null)
            {
                kind = ConnectionKind.Broken;
            }

            if (kind == ConnectionKind.Broken && problem is null)
            {
                problem = "Parts of this page are not secure (mixed content) or the connection uses outdated security.";
            }

            return new SiteSecurity(kind, protocol, keyExchange, cipher, certificate, problem);
        }
        catch (Exception)
        {
            return ForUrl(pageUrl);
        }
    }

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static CertificateSummary? ParseChain(IReadOnlyList<string> base64Chain)
    {
        if (base64Chain.Count == 0)
        {
            return null;
        }

        var certificates = new List<X509Certificate2>();
        try
        {
            foreach (var b64 in base64Chain)
            {
                certificates.Add(X509CertificateLoader.LoadCertificate(Convert.FromBase64String(b64)));
            }

            var leaf = certificates[0];
            var sans = new List<string>();
            foreach (var extension in leaf.Extensions)
            {
                if (extension.Oid?.Value == "2.5.29.17")
                {
                    var text = extension.Format(true);
                    sans.AddRange(text.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                }
            }

            var key = leaf.PublicKey.Oid.FriendlyName ?? leaf.PublicKey.Oid.Value ?? "unknown";
            var keySize = leaf.GetRSAPublicKey()?.KeySize ?? leaf.GetECDsaPublicKey()?.KeySize ?? 0;
            return new CertificateSummary(
                leaf.GetNameInfo(X509NameType.SimpleName, false),
                leaf.GetNameInfo(X509NameType.SimpleName, true),
                leaf.NotBefore,
                leaf.NotAfter,
                leaf.SerialNumber,
                Convert.ToHexString(SHA256.HashData(leaf.RawData)),
                leaf.SignatureAlgorithm.FriendlyName ?? leaf.SignatureAlgorithm.Value ?? "unknown",
                keySize > 0 ? $"{key} {keySize}-bit" : key,
                sans.Take(50).ToList(),
                certificates.Select(c => c.GetNameInfo(X509NameType.SimpleName, false)).ToList());
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            foreach (var c in certificates)
            {
                c.Dispose();
            }
        }
    }
}
