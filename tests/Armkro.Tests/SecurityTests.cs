using Armkro.Core.Security;

namespace Armkro.Tests;

public class SecurityTests
{
    [Theory]
    [InlineData("setup.exe", "https://a.com/setup.exe", DownloadRisk.Dangerous)]
    [InlineData("invoice.pdf.exe", "https://a.com/x", DownloadRisk.Dangerous)]
    [InlineData("script.ps1", "https://a.com/x", DownloadRisk.Dangerous)]
    [InlineData("report.xlsm", "https://a.com/x", DownloadRisk.Caution)]
    [InlineData("photo.jpg", "http://a.com/photo.jpg", DownloadRisk.Caution)]
    [InlineData("photo.jpg", "https://a.com/photo.jpg", DownloadRisk.None)]
    [InlineData("archive.zip", "https://a.com/archive.zip", DownloadRisk.None)]
    public void RiskAnalyzer_FlagsRiskyFiles(string file, string url, DownloadRisk expected)
        => Assert.Equal(expected, DownloadRiskAnalyzer.Analyze(file, url).Risk);

    [Fact]
    public void DoubleExtension_IsExplained()
    {
        var report = DownloadRiskAnalyzer.Analyze("invoice.pdf.exe", null);
        Assert.Contains(".pdf.exe", report.Reason);
    }

    private static string C(int codePoint) => char.ConvertFromUtf32(codePoint);

    [Fact]
    public void SanitizeFileName_MakesDisguiseCharactersVisible()
    {
        var disguised = "invoice" + C(0x202E) + "fdp.exe";
        var safe = DownloadRiskAnalyzer.SanitizeFileName(disguised);
        Assert.Equal("invoice_fdp.exe", safe);
        Assert.DoesNotContain(safe, DownloadRiskAnalyzer.IsBidiControl);
        Assert.Equal("a_b.txt", DownloadRiskAnalyzer.SanitizeFileName("a:b.txt"));
        Assert.Equal("report", DownloadRiskAnalyzer.SanitizeFileName("report. . "));
        Assert.Equal("download", DownloadRiskAnalyzer.SanitizeFileName("   "));
        Assert.Equal(DownloadRisk.Dangerous, DownloadRiskAnalyzer.Analyze(disguised, null).Risk);
    }

    public static TheoryData<string, string> SanitizeCases() => new()
    {
        // invisible and bidirectional characters become a visible "_" (never silently joined)
        { "setup.e" + C(0x200B) + "xe", "setup.e_xe" },
        { "doc" + C(0x200F) + "fdp.exe", "doc_fdp.exe" },
        { "in" + C(0x00AD) + "voice.pdf", "in_voice.pdf" },
        { "data" + C(0xFEFF) + ".csv", "data_.csv" },
        { "scan" + C(0x180E) + ".pdf", "scan_.pdf" },
        { "photo" + C(0xE0041) + ".jpg", "photo_.jpg" },
        // Hangul fillers and the braille blank look like spaces but are letters: made visible
        { "statement.pdf" + C(0x3164) + C(0x3164) + ".exe", "statement.pdf__.exe" },
        { "notes" + C(0x115F) + C(0x1160) + C(0xFFA0) + ".txt", "notes___.txt" },
        { "memo" + C(0x2800) + ".pdf", "memo_.pdf" },
        // unusual whitespace becomes one ordinary space; padding before the extension disappears
        { "report.pdf" + new string(' ', 80) + ".exe", "report.pdf.exe" },
        { "report.pdf" + C(0x2003) + C(0x2003) + ".exe", "report.pdf.exe" },
        { "letter" + C(0x3000) + "draft.docx", "letter draft.docx" },
        { "tab" + C(0x0009) + "name.txt", "tab name.txt" },
        // canonical composition (NFC), compatibility forms kept as they are
        { "cafe" + C(0x0301) + ".pdf", "caf" + C(0x00E9) + ".pdf" },
        { "setup." + C(0xFF45) + C(0xFF58) + C(0xFF45), "setup." + C(0xFF45) + C(0xFF58) + C(0xFF45) },
        // Windows rules
        { "CON.txt", "_CON.txt" },
        { "lpt1", "_lpt1" },
        { "nul.tar.gz", "_nul.tar.gz" },
        { "setup.exe. . .", "setup.exe" },
    };

    [Theory]
    [MemberData(nameof(SanitizeCases))]
    public void SanitizeFileName_Cases(string input, string expected)
    {
        var result = DownloadRiskAnalyzer.SanitizeFileName(input);
        Assert.Equal(expected, result);
        Assert.True(result.IsNormalized(System.Text.NormalizationForm.FormC));
        Assert.DoesNotContain(result, DownloadRiskAnalyzer.IsInvisible);
    }

    [Fact]
    public void SanitizeFileName_ShortensLongNamesKeepingTheExtension()
    {
        var result = DownloadRiskAnalyzer.SanitizeFileName(new string('a', 400) + ".exe");
        Assert.True(result.Length <= 180);
        Assert.EndsWith(".exe", result);
    }

    public static TheoryData<string, string?, DownloadRisk, bool> AnalyzeCases() => new()
    {
        // name, MIME type, expected risk, expected warning before opening
        { "sample.website", null, DownloadRisk.Dangerous, true },
        { "sample.msu", null, DownloadRisk.Dangerous, true },
        { "sample.rdp", null, DownloadRisk.Dangerous, true },
        { "sample.searchconnector-ms", null, DownloadRisk.Dangerous, true },
        { "sample.accde", null, DownloadRisk.Dangerous, true },
        { "sample.ps1xml", null, DownloadRisk.Dangerous, true },
        { "sample.ocx", null, DownloadRisk.Dangerous, true },
        { "SAMPLE.EXE", null, DownloadRisk.Dangerous, true },
        { "setup.exe.", null, DownloadRisk.Dangerous, true },
        { "statement.pdf__.exe", null, DownloadRisk.Dangerous, true },
        // look-alike names: not executable as saved, but imitating a program
        { "setup." + C(0xFF45) + C(0xFF58) + C(0xFF45), null, DownloadRisk.Caution, true },
        { "setup" + C(0x2024) + "exe", null, DownloadRisk.Caution, true },
        { "setup.e_xe", null, DownloadRisk.Caution, true },
        // the server says "program" while the name says something else
        { "photo.jpg", "application/x-msdownload", DownloadRisk.Caution, true },
        { "invoice", "application/vnd.microsoft.portable-executable; charset=binary", DownloadRisk.Caution, true },
        // ordinary files
        { "notes.txt", "text/plain", DownloadRisk.None, false },
        { "Annual report 2026.pdf", "application/pdf", DownloadRisk.None, false },
        { "photos.zip", "application/zip", DownloadRisk.None, false },
        { "budget.xlsm", null, DownloadRisk.Caution, false },
        { "in_voice.pdf", null, DownloadRisk.None, false },
    };

    [Theory]
    [MemberData(nameof(AnalyzeCases))]
    public void Analyze_CombinesNameMimeAndLookAlikeSignals(string name, string? mime, DownloadRisk risk, bool warn)
    {
        var report = DownloadRiskAnalyzer.Analyze(name, "https://example.com/" + Uri.EscapeDataString(name), mime);
        Assert.Equal(risk, report.Risk);
        Assert.Equal(warn, report.Warn);
    }

    [Fact]
    public void AnalyzeContent_FindsProgramsBehindHarmlessNamesAndInsideArchives()
    {
        var dir = Path.Combine(Path.GetTempPath(), "armkro-content-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var none = new DownloadRiskReport(DownloadRisk.None, null);

            var disguised = Path.Combine(dir, "holiday.jpg");
            File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "whoami.exe"), disguised);
            var program = DownloadRiskAnalyzer.AnalyzeContent(disguised, none);
            Assert.True(program.Warn);
            Assert.Contains("Windows program", program.Reason);

            var fakeHeader = Path.Combine(dir, "notes.txt");
            File.WriteAllText(fakeHeader, "MZ but not a program");
            Assert.Same(none, DownloadRiskAnalyzer.AnalyzeContent(fakeHeader, none));

            var zip = Path.Combine(dir, "documents.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            {
                archive.CreateEntry("readme.txt");
                archive.CreateEntry("invoice.pdf.exe");
            }

            var archiveReport = DownloadRiskAnalyzer.AnalyzeContent(zip, none);
            Assert.True(archiveReport.Warn);
            Assert.Contains("invoice.pdf.exe", archiveReport.Reason);

            var plainZip = Path.Combine(dir, "photos.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(plainZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                archive.CreateEntry("a.jpg");
            }

            Assert.Same(none, DownloadRiskAnalyzer.AnalyzeContent(plainZip, none));

            var broken = Path.Combine(dir, "broken.zip");
            File.WriteAllBytes(broken, [(byte)'P', (byte)'K', 3, 4, 1, 2, 3]);
            Assert.Same(none, DownloadRiskAnalyzer.AnalyzeContent(broken, none));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void DefenderExitCodes_AreInterpreted()
    {
        Assert.Equal(DefenderScanOutcome.Clean, DefenderScanner.Interpret(0, "Scan finished.").Outcome);
        Assert.Equal(DefenderScanOutcome.ThreatFound, DefenderScanner.Interpret(2, "found 1 threats.").Outcome);
        Assert.Equal(DefenderScanOutcome.Failed, DefenderScanner.Interpret(5, "error").Outcome);
    }

    [Fact]
    public void DefenderExitCodeZero_WithThreatsFound_IsAThreat()
    {
        // MpCmdRun exits with 0 when it found malware and removed it.
        var output = "Scan starting...\r\nScan finished.\r\nScanning C:\\x\\setup.exe found 1 threats.\r\nCleaning started...\r\nCleaning finished.";
        Assert.Equal(DefenderScanOutcome.ThreatFound, DefenderScanner.Interpret(0, output).Outcome);
        Assert.Equal(DefenderScanOutcome.Clean, DefenderScanner.Interpret(0, "Scanning C:\\x\\a.txt found no threats.").Outcome);
        Assert.Equal(DefenderScanOutcome.Clean, DefenderScanner.Interpret(0, "Scanning C:\\x\\a.txt found 0 threats.").Outcome);
    }

    [Fact]
    public void DefenderExitCodeTwo_WithScanError_IsAFailureNotAThreat()
        => Assert.Equal(DefenderScanOutcome.Failed, DefenderScanner.Interpret(2, "Scan starting...\r\nCmdTool: Failed with hr = 0x80508023.").Outcome);

    [Fact]
    public async Task DefenderScan_OfHarmlessFile()
    {
        var file = Path.Combine(Path.GetTempPath(), "armkro-scan-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(file, "hello world");
        try
        {
            var result = await DefenderScanner.ScanFileAsync(file);
            // Clean on PCs with Defender; Unavailable/Failed when another antivirus replaces it. Never a false threat.
            Assert.NotEqual(DefenderScanOutcome.ThreatFound, result.Outcome);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void MarkOfTheWeb_IsWritten()
    {
        var file = Path.Combine(Path.GetTempPath(), "armkro-motw-" + Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllBytes(file, [1, 2, 3]);
        try
        {
            Assert.True(MarkOfTheWeb.Apply(file, "https://example.com/file.bin", null));
            Assert.True(MarkOfTheWeb.HasMark(file));
            Assert.Contains("ZoneId=3", File.ReadAllText(file + ":Zone.Identifier"));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
