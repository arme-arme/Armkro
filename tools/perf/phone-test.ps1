# Phone test (user's Redmi 13, Android 16, connected over USB; the user offered it). Only the package
# com.armchro.browser is installed, started, cleared and measured; nothing else on the phone is touched.
# Released 0.4.0 APK against the 0.4.1 test build:
#   first start with a new profile (fresh install: the app downloads its lists, then parses them),
#   normal starts (compiled filter cache), first start after an update (0.4.1 installed over 0.4.0: outdated cache).
# Per start: launch to first frame (am start -W), the process's CPU time over its first 20 s, memory (PSS) at 20 s.
param([int]$Cycles = 2, [int]$NormalStarts = 5, [string]$Out)
$ErrorActionPreference = 'Stop'
$adb = "$env:LOCALAPPDATA\Android\Sdk\platform-tools\adb.exe"
$pkg = 'com.armchro.browser'
$apk040 = 'C:\Armchro\dist\Armchro-0.4.0-android.apk'
$apk041 = 'C:\Armchro\dist\Armchro-0.4.1-android.apk'
New-Item -ItemType Directory -Force $Out | Out-Null
$results = [System.Collections.Generic.List[object]]::new()
function Say($t) { $line = "$(Get-Date -Format s) $t"; $line | Add-Content "$Out\log.txt"; Write-Host $line }

function Activity {
    (& $adb shell cmd package resolve-activity --brief $pkg | Select-Object -Last 1).Trim()
}

function Wait-Unlocked {
    # The phone must be awake and unlocked for a start to be drawn; never unlocked by this script.
    $deadline = (Get-Date).AddMinutes(10)
    while ($true) {
        & $adb shell input keyevent KEYCODE_WAKEUP | Out-Null
        $locked = (& $adb shell dumpsys window | Select-String 'isKeyguardShowing=true' -Quiet)
        if (-not $locked) { return }
        if ((Get-Date) -gt $deadline) { throw 'The phone stayed locked for 10 minutes.' }
        Say 'waiting for the phone to be unlocked'
        Start-Sleep -Seconds 15
    }
}

function Install-Apk($apk, [switch]$Replace) {
    # Xiaomi phones ask on the screen before every installation over USB; that is the user's to confirm.
    $ErrorActionPreference = 'Continue' # adb writes failures to stderr; they are read, not thrown
    $deadline = (Get-Date).AddMinutes(10)
    while ($true) {
        Wait-Unlocked
        $result = if ($Replace) { & $adb install -r $apk 2>&1 } else { & $adb install $apk 2>&1 }
        if ($result -match 'Success') { Say "installed $(Split-Path $apk -Leaf)"; return }
        if ((Get-Date) -gt $deadline) { throw "Not installed after 10 minutes: $result" }
        Say "waiting for the installation to be confirmed on the phone ($($result -join ' '))"
        Start-Sleep -Seconds 10
    }
}

function Measure-Start($version, $kind) {
    $total = $null
    foreach ($attempt in 1..2) {
        Wait-Unlocked
        & $adb shell am force-stop $pkg | Out-Null
        Start-Sleep -Seconds 2
        $start = & $adb shell am start -W -n (Activity)
        $match = $start | Select-String 'TotalTime:\s*(\d+)'
        if ($match) { $total = [int]$match.Matches[0].Groups[1].Value; break }
        Say "no launch time reported (attempt $attempt): $($start -join ' ')"
    }

    if ($null -eq $total) { throw "No launch time for $version $kind." }
    Start-Sleep -Seconds 20
    $procId = (& $adb shell pidof $pkg).Trim()
    $cpu = (& $adb shell ps -o TIME+ -p $procId | Select-Object -Last 1).Trim()
    $mem = & $adb shell dumpsys meminfo $pkg
    $pss = [int](($mem | Select-String 'TOTAL PSS:\s*(\d+)').Matches[0].Groups[1].Value)
    $native = [int](($mem | Select-String '^\s*Native Heap:\s*(\d+)').Matches[0].Groups[1].Value)
    $r = [pscustomobject]@{ Version = $version; Kind = $kind; LaunchMs = $total; CpuFirst20s = $cpu; PssMB = [math]::Round($pss / 1024, 1); NativeHeapMB = [math]::Round($native / 1024, 1) }
    $results.Add($r)
    Say ("{0} {1}: launch {2} ms, CPU {3}, PSS {4} MB, native heap {5} MB" -f $version, $kind, $r.LaunchMs, $r.CpuFirst20s, $r.PssMB, $r.NativeHeapMB)
}

& $adb shell svc power stayon usb | Out-Null # the user allowed it for the test; switched off again at the end
try {
Say ("phone: " + (& $adb shell getprop ro.product.marketname).Trim() + ", Android " + (& $adb shell getprop ro.build.version.release).Trim())
foreach ($cycle in 1..$Cycles) {
    # 0.4.0: fresh install, first start (lists downloaded and parsed), then normal starts.
    & $adb uninstall $pkg 2>$null | Out-Null
    Install-Apk $apk040
    Measure-Start 'v040' 'first start (new profile)'
    Start-Sleep -Seconds 40 # lists downloaded, parsed and cached
    foreach ($i in 1..$NormalStarts) { Measure-Start 'v040' 'normal start' }

    # 0.4.1 over 0.4.0: the first start after an update finds an outdated compiled cache.
    Install-Apk $apk041 -Replace
    Measure-Start 'v041' 'first start after update'
    Start-Sleep -Seconds 20
    foreach ($i in 1..$NormalStarts) { Measure-Start 'v041' 'normal start' }

    # 0.4.1 with a new profile (its own data cleared: lists downloaded and parsed again).
    & $adb shell pm clear $pkg | Out-Null
    Measure-Start 'v041' 'first start (new profile)'
    Start-Sleep -Seconds 40
}

}
finally { & $adb shell svc power stayon false | Out-Null }
$results | Export-Csv "$Out\phone-results.csv" -NoTypeInformation
Say 'done'


