using System.IO.Compression;
using System.Text.Json;
using Armchro.Core.Data;

namespace Armchro.Core.Settings;

public sealed class BackupManifest
{
    public string Format { get; set; } = BackupService.Format;

    public int Version { get; set; } = 1;

    public DateTime Created { get; set; } = DateTime.Now;

    public string ProfileName { get; set; } = string.Empty;

    public string AppVersion { get; set; } = string.Empty;
}

public sealed record BackupContents(BackupManifest Manifest, BrowserSettings Settings, string? BookmarksHtml);

/// <summary>
/// Settings backup and restore: a .zip with the profile's settings (including custom themes) and bookmarks.
/// Passwords, cookies and history are never included.
/// </summary>
public static class BackupService
{
    public const string Format = "armchro-settings-backup";
    private const long MaxEntryBytes = 20L * 1024 * 1024;

    public static void Export(string zipPath, string profileName, BrowserSettings settings, BookmarkRepository? bookmarks, string appVersion)
    {
        var temp = zipPath + ".tmp";
        using (var stream = File.Create(temp))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            WriteEntry(zip, "manifest.json", JsonStore.Serialize(new BackupManifest { ProfileName = profileName, AppVersion = appVersion }));
            WriteEntry(zip, "settings.json", JsonStore.Serialize(settings));
            if (bookmarks != null)
            {
                WriteEntry(zip, "bookmarks.html", BookmarkHtml.Export(bookmarks));
            }
        }

        File.Move(temp, zipPath, overwrite: true);
    }

    public static BackupContents Read(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var manifestText = ReadEntry(zip, "manifest.json") ?? throw new InvalidDataException("This is not an Armchro backup (manifest missing).");
        BackupManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<BackupManifest>(manifestText, JsonStore.Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The backup manifest is damaged.", ex);
        }

        if (manifest is null || manifest.Format != Format)
        {
            throw new InvalidDataException("This is not an Armchro settings backup.");
        }

        if (manifest.Version > 1)
        {
            throw new InvalidDataException("This backup was made by a newer version of Armchro.");
        }

        var settingsText = ReadEntry(zip, "settings.json") ?? throw new InvalidDataException("The backup has no settings.");
        BrowserSettings settings;
        try
        {
            settings = (JsonSerializer.Deserialize<BrowserSettings>(settingsText, JsonStore.Options) ?? new BrowserSettings()).Normalize();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The settings in the backup are damaged.", ex);
        }

        return new BackupContents(manifest, settings, ReadEntry(zip, "bookmarks.html"));
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }

    private static string? ReadEntry(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry is null)
        {
            return null;
        }

        if (entry.Length > MaxEntryBytes)
        {
            throw new InvalidDataException($"'{name}' in the backup is too large.");
        }

        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }
}
