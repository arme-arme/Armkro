<#
.SYNOPSIS
    Clean-Windows installation test. Runs INSIDE Windows Sandbox (started by tools\sandbox-test.ps1).
.DESCRIPTION
    Windows Sandbox is a fresh, throw-away copy of Windows: no .NET SDK, no developer tools, nothing from earlier
    Armchro runs. This script installs the release package exactly as a user would, starts Armchro, lets it load a
    page and download its filter lists, closes it, starts it again (session restore), and uninstalls it.
    Everything it observes is written to the mapped results folder; nothing is changed on the host PC.

    The WebView2 Runtime is NOT installed by this script unless the host created install-webview2.txt in the
    package folder (tools\sandbox-test.ps1 -InstallWebView2). Without it, the test records what a user without the
    runtime sees.
#>
$ErrorActionPreference = 'Continue'
$desktop = Join-Path $env:USERPROFILE 'Desktop'
$in = Join-Path $desktop 'ArmchroPackage'
$out = Join-Path $desktop 'ArmchroResults'
$summary = [ordered]@{ started = (Get-Date).ToString('o') }
function Note([string]$text) { $line = '{0:HH:mm:ss} {1}' -f (Get-Date), $text; Add-Content -Path (Join-Path $out 'log.txt') -Value $line; Write-Host $line }
function Shot([string]$name) {
    try {
        Add-Type -AssemblyName System.Windows.Forms, System.Drawing
        $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
        $bmp.Save((Join-Path $out "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
        $g.Dispose(); $bmp.Dispose()
    } catch { Note "screenshot $name failed: $($_.Exception.Message)" }
}
function WebView2Version {
    # A runtime counts only if its files exist: Windows Sandbox inherits the host's registry entry for the runtime
    # (measured: version 141 listed) without the program files, and so may a damaged installation.
    foreach ($key in 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}',
                     'HKCU:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}') {
        $pv = (Get-ItemProperty -Path $key -Name pv -ErrorAction SilentlyContinue).pv
        if (-not $pv -or $pv -eq '0.0.0.0') { continue }
        foreach ($base in "${env:ProgramFiles(x86)}\Microsoft\EdgeWebView\Application", "$env:LOCALAPPDATA\Microsoft\EdgeWebView\Application") {
            if (Test-Path (Join-Path $base "$pv\msedgewebview2.exe")) { return $pv }
        }
        $script:registryOnlyRuntime = $pv
    }
    return $null
}
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class ArmchroDialogs {
    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder s, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder s, int max);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    static IntPtr Find(int pid) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) => {
            int owner; GetWindowThreadProcessId(h, out owner);
            var cls = new StringBuilder(64); GetClassName(h, cls, 64);
            if (owner == pid && IsWindowVisible(h) && cls.ToString() == "#32770") { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }
    // The text of a standard message box shown by the process ("" if none).
    public static string Text(int pid) {
        IntPtr dialog = Find(pid);
        if (dialog == IntPtr.Zero) return "";
        var text = new StringBuilder();
        EnumChildWindows(dialog, (c, _) => {
            var cls = new StringBuilder(64); GetClassName(c, cls, 64);
            if (cls.ToString() == "Static") { var s = new StringBuilder(2048); GetWindowText(c, s, 2048); if (s.Length > 0) text.Append(s).Append(' '); }
            return true;
        }, IntPtr.Zero);
        return text.ToString().Trim();
    }
    // Presses the dialog's "No" button (IDNO = 7).
    public static bool AnswerNo(int pid) {
        IntPtr dialog = Find(pid);
        if (dialog == IntPtr.Zero) return false;
        SendMessage(dialog, 0x0111, (IntPtr)7, IntPtr.Zero);
        return true;
    }
}
"@
function DialogText([int]$processId) { return [ArmchroDialogs]::Text($processId) }
function AnswerNo([int]$processId) { [void][ArmchroDialogs]::AnswerNo($processId) }
function RunArmchro([string]$exe, [string]$label, [string[]]$arguments, [int]$settleSeconds) {
    $result = [ordered]@{}
    $sw = [Diagnostics.Stopwatch]::StartNew()
    if ($arguments -and $arguments.Count -gt 0) { $p = Start-Process -FilePath $exe -ArgumentList $arguments -PassThru }
    else { $p = Start-Process -FilePath $exe -PassThru }
    if (-not $p) { $result.notStarted = $true; Note "${label}: Armchro could not be started"; return $result }
    $null = $p.Handle # keep the handle, otherwise Windows PowerShell cannot read the exit code later
    $title = ''
    $dialog = ''
    while ($sw.Elapsed.TotalSeconds -lt 60) {
        $p.Refresh()
        if ($p.HasExited) { break }
        $dialog = DialogText $p.Id
        if ($dialog) { break }
        if ($p.MainWindowHandle -ne 0 -and $p.MainWindowTitle -ne 'Armchro' -and $p.MainWindowTitle) { $title = $p.MainWindowTitle; break }
        Start-Sleep -Milliseconds 500
    }
    $result.windowAfterSeconds = [math]::Round($sw.Elapsed.TotalSeconds, 1)
    $result.firstTitle = $title
    if ($p.HasExited) { $result.exitedEarly = $true; $result.exitCode = $p.ExitCode; Note "${label}: exited early with code $($p.ExitCode)"; return $result }
    if (-not $dialog) {
        Start-Sleep -Seconds $settleSeconds
        $dialog = DialogText $p.Id
    }
    if ($dialog) {
        $result.messageBox = $dialog
        Note "${label}: message box after $($result.windowAfterSeconds) s: $dialog"
        Shot "$label-message"
        # Answer "No" (do not open the download page), the way a user who just wants to close it would.
        AnswerNo $p.Id
        if (-not $p.WaitForExit(15000)) { Stop-Process -Id $p.Id -Force; $result.killed = $true }
        else { $result.exitCode = $p.ExitCode }
        Note "${label}: after answering No: exit code $($result.exitCode)$(if ($result.killed) { ' (had to be ended)' })"
        return $result
    }
    $p.Refresh()
    $result.titleAfterSettle = $p.MainWindowTitle
    Shot $label
    $p.CloseMainWindow() | Out-Null
    if ($p.WaitForExit(30000)) { $result.exitCode = $p.ExitCode } else { Stop-Process -Id $p.Id -Force; $result.killed = $true }
    Note "${label}: window after $($result.windowAfterSeconds) s, title '$($result.titleAfterSettle)', exit code $($result.exitCode)$(if ($result.killed) { ' (had to be ended)' })"
    return $result
}
New-Item -ItemType Directory -Force $out | Out-Null
Start-Sleep -Seconds 8 # let the sandbox desktop finish starting
Note 'Clean-install test started'
$os = Get-CimInstance Win32_OperatingSystem
$summary.windows = "$($os.Caption) $($os.Version) build $($os.BuildNumber)"
$summary.dotnetOnPath = [bool](Get-Command dotnet -ErrorAction SilentlyContinue)
$summary.edgeInstalled = Test-Path "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
$summary.webView2Before = WebView2Version
$summary.webView2RegistryOnly = $script:registryOnlyRuntime
Note "Windows: $($summary.windows); dotnet on PATH: $($summary.dotnetOnPath); Edge: $($summary.edgeInstalled); WebView2 Runtime: $(if ($summary.webView2Before) { $summary.webView2Before } elseif ($summary.webView2RegistryOnly) { 'not installed (registry lists ' + $summary.webView2RegistryOnly + ', files missing)' } else { 'not installed' })"

# 1. Unpack and install, as a user would.
$zip = Get-ChildItem $in -Filter 'Armchro-*-win-x64.zip' | Select-Object -First 1
$pkg = Join-Path $env:TEMP 'armchro-package'
Expand-Archive -LiteralPath $zip.FullName -DestinationPath $pkg -Force
$summary.package = $zip.Name
$summary.packageSha256 = (Get-FileHash $zip.FullName -Algorithm SHA256).Hash
$installOutput = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $pkg 'install.ps1') 2>&1 | Out-String
$summary.installExitCode = $LASTEXITCODE
Set-Content -Path (Join-Path $out 'install-output.txt') -Value $installOutput
$flatInstall = $installOutput -replace '\s+', ' ' # undo console line wrapping
$summary.installSaysCannotStart = $flatInstall -match 'Armchro cannot start yet'
$summary.installReportsRuntime = if ($flatInstall -match 'Browser engine: Microsoft Edge WebView2 Runtime ([\d.]+\d)') { $Matches[1] } else { $null }
Note "install.ps1 exit code $($summary.installExitCode); says Armchro cannot start yet: $($summary.installSaysCannotStart); reports runtime: $($summary.installReportsRuntime)"
$exe = Join-Path $env:LOCALAPPDATA 'Programs\Armchro\Armchro.exe'
$summary.installedExe = Test-Path $exe
$summary.startMenuShortcut = Test-Path (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Armchro.lnk')

# 2. Optional: install the WebView2 Runtime (only when the host asked for it).
if ((-not $summary.webView2Before) -and (Test-Path (Join-Path $in 'install-webview2.txt'))) {
    $boot = Join-Path $env:TEMP 'MicrosoftEdgeWebview2Setup.exe'
    Note 'Downloading the WebView2 Runtime bootstrapper from Microsoft (requested by the host)'
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $boot -UseBasicParsing
        $sig = Get-AuthenticodeSignature $boot
        Note "bootstrapper signature: $($sig.Status), $($sig.SignerCertificate.Subject)"
        if ($sig.Status -eq 'Valid' -and $sig.SignerCertificate.Subject -like '*Microsoft*') {
            Start-Process -FilePath $boot -ArgumentList '/silent', '/install' -Wait
        }
    } catch { Note "WebView2 Runtime install failed: $($_.Exception.Message)" }
    $summary.webView2Installed = WebView2Version
    Note "WebView2 Runtime after install: $($summary.webView2Installed)"
}

# 3. First start, second start (session restore).
if ($summary.installedExe) {
    $summary.firstStart = RunArmchro $exe 'first-start' @('https://example.com/') 60
    $summary.secondStart = RunArmchro $exe 'second-start' @() 15
}
$logs = Join-Path $env:LOCALAPPDATA 'Armchro\Logs'
if (Test-Path $logs) { Copy-Item (Join-Path $logs '*.log') $out -ErrorAction SilentlyContinue }
$logText = if (Test-Path $logs) { (Get-ChildItem $logs -Filter *.log | ForEach-Object { Get-Content $_.FullName }) -join "`n" } else { '' }
$summary.logErrors = @($logText -split "`n" | Where-Object { $_ -match '\[ERROR\]' }).Count
$summary.filterEngineLines = @($logText -split "`n" | Where-Object { $_ -match 'Filter engine built' } | ForEach-Object { $_.Substring([Math]::Min(24, $_.Length)) })
$summary.testChannelInLog = $logText -match 'TEST BUILD'
# The first-run notice is replaced once the lists are active (its replacement closes by itself after 8 s).
$summary.firstDownloadLines = @($logText -split "`n" | Where-Object { $_ -match 'First download finished|could not be updated|All filter lists are active' } | ForEach-Object { $_.Substring([Math]::Min(24, $_.Length)) })

# 4. Uninstall, removing user data, and check what is left.
$uninstallOutput = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $env:LOCALAPPDATA 'Programs\Armchro\uninstall.ps1') -RemoveUserData 2>&1 | Out-String
$summary.uninstallExitCode = $LASTEXITCODE
Set-Content -Path (Join-Path $out 'uninstall-output.txt') -Value $uninstallOutput
Start-Sleep -Seconds 3
$summary.leftAfterUninstall = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Armchro'), (Join-Path $env:LOCALAPPDATA 'Armchro'),
    (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Armchro.lnk')) | Where-Object { Test-Path $_ }
$summary.uninstallRegistryLeft = Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ArmchroBrowser'
Note "uninstall.ps1 exit code $($summary.uninstallExitCode); left behind: $(@($summary.leftAfterUninstall | Where-Object { $_ }).Count) item(s)"

$summary.finished = (Get-Date).ToString('o')
$summary | ConvertTo-Json -Depth 5 | Set-Content -Path (Join-Path $out 'summary.json') -Encoding UTF8
Set-Content -Path (Join-Path $out 'done.txt') -Value 'done'
Note 'Clean-install test finished'
