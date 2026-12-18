using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Armchro.Core.Security;

public enum DownloadRisk
{
    None,
    Caution,
    Dangerous,
}

/// <summary>
/// Result of checking a download. <see cref="Warn"/> is true when the user should be warned before opening
/// the file: always for <see cref="DownloadRisk.Dangerous"/>, and for cautions that point to a disguised file.
/// </summary>
public sealed record DownloadRiskReport(DownloadRisk Risk, string? Reason)
{
    public bool Disguise { get; init; }

    public IReadOnlyList<string> Signals { get; init; } = Array.Empty<string>();

    public bool Warn => Risk == DownloadRisk.Dangerous || (Risk == DownloadRisk.Caution && Disguise);
}

/// <summary>
/// Flags downloads that can run code or hide what they are. Several independent signals are combined:
/// the extension Windows will actually use, a look-alike form of the name (Unicode compatibility forms and
/// invisible characters removed), double extensions, the server's MIME type, the file's content (Windows
/// program header, programs inside ZIP archives) and an insecure source. This is a warning heuristic;
/// malware detection itself is left to Microsoft Defender and SmartScreen.
/// </summary>
public static class DownloadRiskAnalyzer
{
    /// <summary>
    /// Types Windows runs, installs, mounts, follows as shortcuts or uses to change settings: Microsoft's
    /// Outlook "Level 1" blocked-attachment list plus shortcut, package and disk-image types.
    /// </summary>
    private static readonly HashSet<string> Executable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".msi", ".msp", ".mst", ".msu", ".msix", ".msixbundle", ".appx", ".appxbundle",
        ".appinstaller", ".application", ".appref-ms", ".xbap", ".jar", ".jnlp", ".js", ".jse", ".vbs", ".vbe", ".vb", ".vbp", ".wsf",
        ".wsh", ".ws", ".wsc", ".hta", ".htc", ".ps1", ".ps1xml", ".ps2", ".ps2xml", ".psc1", ".psc2", ".psd1", ".psm1", ".psdm1", ".msh",
        ".msh1", ".msh2", ".mshxml", ".msh1xml", ".msh2xml", ".cpl", ".msc", ".inf", ".reg", ".dll", ".ocx", ".sys", ".drv", ".gadget",
        ".diagcab", ".lnk", ".url", ".website", ".scf", ".shb", ".shs", ".library-ms", ".search-ms", ".searchconnector-ms",
        ".settingcontent-ms", ".iso", ".img", ".vhd", ".vhdx", ".chm", ".hlp", ".hpj", ".xll", ".sct", ".ins", ".isp", ".its", ".mde",
        ".ade", ".adp", ".mdb", ".mda", ".mdt", ".mdw", ".mdz", ".accde", ".accdr", ".py", ".pyw", ".pyz", ".pyzw", ".pyc", ".pyo", ".pl",
        ".rb", ".wsb", ".theme", ".themepack", ".deskthemepack", ".rdp", ".grp", ".cnt", ".crx", ".bgi", ".ksh", ".csh", ".mcf",
        ".osd", ".prf", ".prg", ".vsmacros", ".vsw", ".webpnp", ".xnk", ".printerexport", ".mof", ".mmc",
        ".msrcincident", ".glk", ".appcontent-ms", ".udl", ".cer", ".crt", ".der",
    };

    private static readonly HashSet<string> MacroDocuments = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docm", ".dotm", ".xlsm", ".xltm", ".xlam", ".pptm", ".potm", ".ppam", ".ppsm", ".sldm", ".one", ".xla", ".slk", ".iqy",
    };

    private static readonly HashSet<string> Decoy = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".mp3", ".mp4",
        ".mov", ".avi", ".wav", ".csv", ".rtf", ".html", ".htm", ".zip", ".rar", ".7z", ".odt", ".heic", ".webp",
    };

    private static readonly HashSet<string> ExecutableMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/x-msdownload", "application/x-msdos-program", "application/x-dosexec", "application/x-ms-dos-executable",
        "application/vnd.microsoft.portable-executable", "application/x-executable", "application/x-msi", "application/x-ms-installer",
        "application/x-ms-shortcut", "application/hta", "application/x-bat", "application/x-sh", "application/java-archive",
        "application/x-java-archive", "application/x-java-jnlp-file", "application/x-ms-application", "application/x-msdownload-installer",
        "application/x-ms-wim", "application/x-iso9660-image",
    };

    private static readonly string[] ReservedNames =
    [
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "CONIN$", "CONOUT$",
    ];

    /// <summary>True for bidirectional override/embedding/isolate characters (U+202A..U+202E, U+2066..U+2069).</summary>
    public static bool IsBidiControl(char c) => c is (>= (char)0x202A and <= (char)0x202E) or (>= (char)0x2066 and <= (char)0x2069);

    /// <summary>
    /// Characters that display as nothing (or as blank space while not being whitespace): Unicode format and
    /// control characters (bidirectional controls, zero-width characters, soft hyphen, word joiner, BOM, tags),
    /// the Hangul fillers, the braille blank, the combining grapheme joiner and variation selectors.
    /// </summary>
    public static bool IsInvisible(char c)
    {
        if (c is (char)0x115F or (char)0x1160 or (char)0x3164 or (char)0xFFA0 or (char)0x2800 or (char)0x034F or (char)0x17B4 or (char)0x17B5 or (char)0x180E
            || c is >= (char)0xFE00 and <= (char)0xFE0F || char.IsSurrogate(c))
        {
            return true; // surrogates: only rare symbols, tag characters and variation selectors live there
        }

        var category = CharUnicodeInfo.GetUnicodeCategory(c);
        return category is UnicodeCategory.Format or UnicodeCategory.Control or UnicodeCategory.PrivateUse;
    }

    /// <summary>
    /// Makes a download name safe and honest: canonical Unicode composition; invisible and bidirectional
    /// characters made visible as "_" (removing them could join "e_xe" into "exe"); unusual spaces turned into
    /// ordinary spaces and runs of spaces collapsed (no padding that pushes the real extension out of view);
    /// characters Windows does not allow replaced; trailing dots and spaces removed; reserved device names
    /// prefixed; very long names shortened while keeping the extension.
    /// </summary>
    public static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "download";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        var normalized = name.Normalize(NormalizationForm.FormC);
        for (var i = 0; i < normalized.Length; i++)
        {
            var c = normalized[i];
            if (char.IsHighSurrogate(c) && i + 1 < normalized.Length && char.IsLowSurrogate(normalized[i + 1]))
            {
                var category = CharUnicodeInfo.GetUnicodeCategory(normalized, i);
                if (category is UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.NonSpacingMark)
                {
                    sb.Append('_'); // tag characters, supplementary variation selectors, private use
                }
                else
                {
                    sb.Append(c).Append(normalized[i + 1]);
                }

                i++;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0 && sb[^1] != ' ')
                {
                    sb.Append(' ');
                }
            }
            else if (IsInvisible(c) || invalid.Contains(c))
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(c);
            }
        }

        var result = sb.ToString().Trim().TrimEnd('.', ' ').Replace(" .", ".", StringComparison.Ordinal);
        if (result.Length == 0 || result.All(ch => ch is '.' or '_'))
        {
            return "download";
        }

        var stem = result.Split('.')[0].TrimEnd();
        if (ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase))
        {
            result = "_" + result;
        }

        if (result.Length > 180)
        {
            var ext = Path.GetExtension(result);
            ext = ext.Length > 20 ? ext[..20] : ext;
            result = result[..(180 - ext.Length)].TrimEnd('.', ' ') + ext;
        }

        return result;
    }

    /// <summary>The extension Windows uses for this name (it ignores trailing dots and spaces).</summary>
    public static string EffectiveExtension(string fileName)
        => Path.GetExtension(Path.GetFileName(fileName).TrimEnd('.', ' ')).ToLowerInvariant();

    /// <summary>True when Windows runs, installs, mounts or follows files with this name.</summary>
    public static bool IsExecutableName(string fileName) => Executable.Contains(EffectiveExtension(fileName));

    /// <summary>What a person would read: compatibility forms folded (full-width letters, ligatures), invisible characters dropped.</summary>
    public static string LookAlike(string fileName)
    {
        var folded = fileName.Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(folded.Length);
        foreach (var c in folded)
        {
            if (!IsInvisible(c) && c != '_')
            {
                sb.Append(c is (char)0x2024 or (char)0xFE52 or (char)0xFF0E or (char)0x2E31 or (char)0x00B7 ? '.' : c); // dot look-alikes
            }
        }

        return sb.ToString().Trim();
    }

    /// <summary>Checks a download before it is saved (name, source, server MIME type).</summary>
    public static DownloadRiskReport Analyze(string fileName, string? sourceUrl, string? mimeType = null)
    {
        var name = Path.GetFileName(fileName);
        var extension = EffectiveExtension(name);
        var inner = Path.GetExtension(Path.GetFileNameWithoutExtension(name.TrimEnd('.', ' ')).TrimEnd()).ToLowerInvariant();
        var signals = new List<string>();
        var hidden = name.Any(IsInvisible);
        var padded = name.Contains("  ", StringComparison.Ordinal) || name.Any(c => char.IsWhiteSpace(c) && c != ' ');

        if (Executable.Contains(extension))
        {
            signals.Add("executable type " + extension);
            string reason;
            if (Decoy.Contains(inner))
            {
                reason = $"The file name hides a program behind a document extension ('{inner}{extension}').";
                signals.Add("double extension");
            }
            else if (hidden || name.Any(IsBidiControl))
            {
                reason = "The file name uses invisible or right-to-left characters to disguise its type.";
                signals.Add("hidden characters");
            }
            else if (padded)
            {
                reason = $"The file name uses extra spaces to hide that it is a '{extension}' program.";
                signals.Add("padding");
            }
            else
            {
                reason = $"'{extension}' files can run programs or change settings on your computer.";
            }

            return new DownloadRiskReport(DownloadRisk.Dangerous, reason) { Disguise = signals.Count > 1, Signals = signals };
        }

        var lookAlikeExtension = EffectiveExtension(LookAlike(name));
        if (Executable.Contains(lookAlikeExtension))
        {
            signals.Add("look-alike extension " + lookAlikeExtension);
            return new DownloadRiskReport(DownloadRisk.Caution,
                $"The file name imitates a '{lookAlikeExtension}' program with look-alike or invisible characters.") { Disguise = true, Signals = signals };
        }

        var mime = mimeType?.Split(';')[0].Trim();
        if (mime != null && ExecutableMimeTypes.Contains(mime))
        {
            signals.Add("program MIME type " + mime);
            return new DownloadRiskReport(DownloadRisk.Caution,
                $"The server describes this file as a program ({mime}), but its name ends in '{(extension.Length > 0 ? extension : "(no extension)")}'.") { Disguise = true, Signals = signals };
        }

        if (hidden)
        {
            // Informational only: the type is harmless and the characters are made visible when the name is
            // sanitized; a warning prompt would be a false alarm.
            signals.Add("hidden characters");
            return new DownloadRiskReport(DownloadRisk.Caution, "The file name contained invisible characters (shown as '_').") { Signals = signals };
        }

        if (MacroDocuments.Contains(extension))
        {
            return new DownloadRiskReport(DownloadRisk.Caution, $"'{extension}' documents can contain macros.") { Signals = ["macro document"] };
        }

        if (sourceUrl != null && sourceUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return new DownloadRiskReport(DownloadRisk.Caution, "Downloaded over an unencrypted (HTTP) connection.") { Signals = ["insecure source"] };
        }

        return new DownloadRiskReport(DownloadRisk.None, null);
    }

    /// <summary>
    /// Second look once the file is complete: a Windows program inside a file whose name says otherwise, and
    /// ZIP archives that contain programs or disguised names. Returns the stronger of the two reports.
    /// </summary>
    public static DownloadRiskReport AnalyzeContent(string path, DownloadRiskReport atStart)
    {
        if (atStart.Risk == DownloadRisk.Dangerous || !File.Exists(path))
        {
            return atStart;
        }

        try
        {
            if (IsWindowsProgram(path) && !IsExecutableName(path))
            {
                return new DownloadRiskReport(DownloadRisk.Caution,
                    $"This file contains a Windows program although its name ends in '{EffectiveExtension(path)}'.")
                {
                    Disguise = true,
                    Signals = [.. atStart.Signals, "program content"],
                };
            }

            if (EffectiveExtension(path) is ".zip" or ".jar" or ".appx" or ".msix" && IsZip(path))
            {
                using var zip = ZipFile.OpenRead(path);
                var programs = zip.Entries.Select(e => e.Name).Where(n => n.Length > 0 && (IsExecutableName(n) || Analyze(n, null).Disguise))
                    .Take(4).ToList();
                if (programs.Count > 0)
                {
                    return new DownloadRiskReport(DownloadRisk.Caution, "This archive contains programs: " + string.Join(", ", programs.Select(SanitizeFileName)) + ".")
                    {
                        Disguise = programs.Any(p => Analyze(p, null).Disguise),
                        Signals = [.. atStart.Signals, "archive with programs"],
                    };
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // Unreadable or damaged: the start-of-download verdict stands.
        }

        return atStart;
    }

    /// <summary>True for a Windows PE file ("MZ" header pointing at a "PE\0\0" signature).</summary>
    public static bool IsWindowsProgram(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var header = new byte[64];
        if (stream.Read(header, 0, 64) < 64 || header[0] != 'M' || header[1] != 'Z')
        {
            return false;
        }

        var peOffset = BitConverter.ToInt32(header, 0x3C);
        if (peOffset < 64 || peOffset > 64 * 1024 || peOffset + 4 > stream.Length)
        {
            return false;
        }

        stream.Position = peOffset;
        var signature = new byte[4];
        return stream.Read(signature, 0, 4) == 4 && signature[0] == 'P' && signature[1] == 'E' && signature[2] == 0 && signature[3] == 0;
    }

    private static bool IsZip(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> magic = stackalloc byte[4];
        return stream.Read(magic) == 4 && magic[0] == 'P' && magic[1] == 'K' && magic[2] == 3 && magic[3] == 4;
    }
}
