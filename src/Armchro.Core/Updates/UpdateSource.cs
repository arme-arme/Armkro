using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Armchro.Core.Updates;

/// <summary>A published update: its description and signature (not verified yet) and where the package is.</summary>
public sealed record UpdateOffer(byte[] Manifest, byte[] Signature, string Location);

public interface IUpdateSource
{
    /// <summary>The newest published update, or null if nothing has been published.</summary>
    Task<UpdateOffer?> FindAsync(string workFolder, CancellationToken cancellation);

    /// <summary>Downloads one file of the release into <paramref name="folder"/>.</summary>
    Task DownloadAsync(UpdateOffer offer, string fileName, string folder, CancellationToken cancellation);
}

/// <summary>
/// Releases of the private repository, read through the GitHub command-line program (gh) that the user signed in
/// themselves. The repository stays private and Armchro never sees, stores or ships an access token. gh only talks to
/// GitHub over HTTPS; what it downloads is trusted only after the signature check.
/// </summary>
public sealed class GitHubUpdateSource : IUpdateSource
{
    public const string Repository = "arme-arme/Armchro-browser";

    /// <summary>Only the copy in Program Files (writable by administrators only), never one found through PATH.</summary>
    public static string? FindProgram()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI", "gh.exe");
        return File.Exists(path) ? path : null;
    }

    public async Task<UpdateOffer?> FindAsync(string workFolder, CancellationToken cancellation)
    {
        var json = await RunAsync(["api", $"repos/{Repository}/releases?per_page=30"], cancellation).ConfigureAwait(false);
        if (NewestTag(json) is not { } tag)
        {
            return null;
        }

        var offer = new UpdateOffer([], [], tag);
        await DownloadAsync(offer, UpdateManifest.FileName, workFolder, cancellation).ConfigureAwait(false);
        await DownloadAsync(offer, UpdateManifest.SignatureFileName, workFolder, cancellation).ConfigureAwait(false);
        return offer with
        {
            Manifest = ReadSmall(Path.Combine(workFolder, UpdateManifest.FileName)),
            Signature = ReadSmall(Path.Combine(workFolder, UpdateManifest.SignatureFileName)),
        };
    }

    public async Task DownloadAsync(UpdateOffer offer, string fileName, string folder, CancellationToken cancellation)
    {
        if (!UpdateManifest.SafeName().IsMatch(fileName) || !UpdateManifest.SafeName().IsMatch(offer.Location))
        {
            throw new UpdateException("The release has an unexpected name.");
        }

        await RunAsync(["release", "download", offer.Location, "--repo", Repository, "--pattern", fileName, "--dir", folder, "--clobber"], cancellation).ConfigureAwait(false);
        if (!File.Exists(Path.Combine(folder, fileName)))
        {
            throw new UpdateException("The release is incomplete.");
        }
    }

    internal static byte[] ReadSmall(string file)
        => new FileInfo(file).Length <= UpdateManifest.MaxManifestBytes ? File.ReadAllBytes(file) : throw new UpdateException("The update description is damaged.");

    /// <summary>Tag of the newest finished release that carries a Windows update (Android releases have none).</summary>
    internal static string? NewestTag(string releasesJson)
    {
        try
        {
            using var document = JsonDocument.Parse(releasesJson);
            return document.RootElement.EnumerateArray()
                .Where(r => !r.GetProperty("draft").GetBoolean() && !r.GetProperty("prerelease").GetBoolean())
                .Where(r =>
                {
                    var names = r.GetProperty("assets").EnumerateArray().Select(a => a.GetProperty("name").GetString()).ToList();
                    return names.Contains(UpdateManifest.FileName) && names.Contains(UpdateManifest.SignatureFileName);
                })
                .OrderByDescending(r => r.GetProperty("published_at").GetDateTimeOffset())
                .Select(r => r.GetProperty("tag_name").GetString())
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new UpdateException("GitHub's answer could not be read.", ex);
        }
    }

    private static async Task<string> RunAsync(string[] arguments, CancellationToken cancellation)
    {
        var program = FindProgram() ?? throw new UpdateException("Automatic updates need the GitHub command-line program (gh), signed in on this PC, because Armchro's releases are private.");
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(program)!,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["GH_PROMPT_DISABLED"] = "1";
        start.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        start.Environment["GH_HOST"] = "github.com";
        start.Environment.Remove("GH_DEBUG"); // would print request details
        using var process = Process.Start(start) ?? throw new UpdateException("The GitHub command-line program could not be started.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(cancellation);
            var error = process.StandardError.ReadToEndAsync(cancellation);
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
            if (process.ExitCode == 0)
            {
                return await output.ConfigureAwait(false);
            }

            var message = (await error.ConfigureAwait(false)).Trim();
            throw new UpdateException(message.Contains("auth login", StringComparison.OrdinalIgnoreCase) || message.Contains("HTTP 401", StringComparison.Ordinal)
                ? "GitHub is not signed in on this PC (run \"gh auth login\")."
                : "GitHub could not be reached" + (message.Length > 0 ? " (" + message.Split('\n')[0].Trim() + ")" : string.Empty) + ".");
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }
}

/// <summary>Reads a release from a folder. Only the end-to-end tests use it.</summary>
public sealed class FolderUpdateSource(string folder) : IUpdateSource
{
    public Task<UpdateOffer?> FindAsync(string workFolder, CancellationToken cancellation)
    {
        var manifest = Path.Combine(folder, UpdateManifest.FileName);
        return Task.FromResult(File.Exists(manifest)
            ? new UpdateOffer(GitHubUpdateSource.ReadSmall(manifest), GitHubUpdateSource.ReadSmall(Path.Combine(folder, UpdateManifest.SignatureFileName)), "folder")
            : null);
    }

    public Task DownloadAsync(UpdateOffer offer, string fileName, string target, CancellationToken cancellation)
    {
        File.Copy(Path.Combine(folder, fileName), Path.Combine(target, fileName), overwrite: true);
        return Task.CompletedTask;
    }
}
