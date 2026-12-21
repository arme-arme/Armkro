using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Armkro.Core.Updates;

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
/// Armkro's GitHub releases. The public repository is read over plain HTTPS (no account, no program needed). While the
/// repository is still private, GitHub answers 404 to anonymous requests; then the GitHub command-line program (gh),
/// signed in by the user, is used instead, if it is installed. Either way, a download is trusted only after the
/// signature check (UpdateManifest.Verify), never because of where it came from.
/// </summary>
public sealed class ReleaseUpdateSource : IUpdateSource
{
    public const string Repository = "arme-arme/Armkro";

    private readonly HttpUpdateSource _http = new(Repository);
    private readonly GitHubUpdateSource _gh = new(Repository);
    private IUpdateSource? _used;

    public async Task<UpdateOffer?> FindAsync(string workFolder, CancellationToken cancellation)
    {
        try
        {
            var offer = await _http.FindAsync(workFolder, cancellation).ConfigureAwait(false);
            _used = _http;
            return offer;
        }
        catch (UpdateException) when (_http.LastStatus is System.Net.HttpStatusCode.NotFound && GitHubUpdateSource.FindProgram() is not null)
        {
            _used = _gh; // private repository: only a signed-in gh can see it
            return await _gh.FindAsync(workFolder, cancellation).ConfigureAwait(false);
        }
    }

    public Task DownloadAsync(UpdateOffer offer, string fileName, string folder, CancellationToken cancellation)
        => (_used ?? _http).DownloadAsync(offer, fileName, folder, cancellation);
}

/// <summary>Releases of a public GitHub repository, read anonymously over HTTPS.</summary>
public sealed class HttpUpdateSource(string repository) : IUpdateSource
{
    private static readonly HttpClient Http = CreateClient();

    /// <summary>The HTTP status of the last failed request (404: the repository is private or does not exist).</summary>
    public System.Net.HttpStatusCode? LastStatus { get; private set; }

    public async Task<UpdateOffer?> FindAsync(string workFolder, CancellationToken cancellation)
    {
        var json = await GetStringAsync($"https://api.github.com/repos/{repository}/releases?per_page=30", cancellation).ConfigureAwait(false);
        if (GitHubUpdateSource.NewestTag(json) is not { } tag)
        {
            return null;
        }

        var offer = new UpdateOffer([], [], tag);
        await DownloadAsync(offer, UpdateManifest.FileName, workFolder, cancellation).ConfigureAwait(false);
        await DownloadAsync(offer, UpdateManifest.SignatureFileName, workFolder, cancellation).ConfigureAwait(false);
        return offer with
        {
            Manifest = GitHubUpdateSource.ReadSmall(Path.Combine(workFolder, UpdateManifest.FileName)),
            Signature = GitHubUpdateSource.ReadSmall(Path.Combine(workFolder, UpdateManifest.SignatureFileName)),
        };
    }

    public async Task DownloadAsync(UpdateOffer offer, string fileName, string folder, CancellationToken cancellation)
    {
        if (!UpdateManifest.SafeName().IsMatch(fileName) || !UpdateManifest.SafeName().IsMatch(offer.Location))
        {
            throw new UpdateException("The release has an unexpected name.");
        }

        var target = Path.Combine(folder, fileName);
        var url = $"https://github.com/{repository}/releases/download/{Uri.EscapeDataString(offer.Location)}/{Uri.EscapeDataString(fileName)}";
        try
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            Check(response);
            await using var input = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[1 << 16];
            long total = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > UpdateManifest.MaxFileBytes)
                {
                    throw new UpdateException("The download is larger than any Armkro release.");
                }

                await output.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
            }
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException("GitHub could not be reached (" + ex.Message + ").", ex);
        }
    }

    private async Task<string> GetStringAsync(string url, CancellationToken cancellation)
    {
        try
        {
            using var response = await Http.GetAsync(url, cancellation).ConfigureAwait(false);
            Check(response);
            return await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException("GitHub could not be reached (" + ex.Message + ").", ex);
        }
    }

    private void Check(HttpResponseMessage response)
    {
        // Redirects (release files live on GitHub's download servers) stay on HTTPS: HttpClient never follows a
        // redirect from https to http.
        if (response.RequestMessage?.RequestUri is { Scheme: not "https" })
        {
            throw new UpdateException("GitHub answered over an insecure connection.");
        }

        if (!response.IsSuccessStatusCode)
        {
            LastStatus = response.StatusCode;
            throw new UpdateException($"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        }
    }

    private static HttpClient CreateClient()
    {
        var client = Net.PrivateHttp.Create(TimeSpan.FromMinutes(10), "Armkro-Updater");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }
}

/// <summary>
/// Releases read through the GitHub command-line program (gh) that the user signed in themselves (needed while the
/// repository is private). Armkro never sees, stores or ships an access token. gh only talks to GitHub over HTTPS.
/// </summary>
public sealed class GitHubUpdateSource(string repository) : IUpdateSource
{
    public GitHubUpdateSource()
        : this(ReleaseUpdateSource.Repository)
    {
    }

    private string Repository => repository;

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
        var program = FindProgram() ?? throw new UpdateException("Automatic updates need the GitHub command-line program (gh), signed in on this PC, because Armkro's releases are private.");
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
