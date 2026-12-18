<#
.SYNOPSIS
    Turns two sets of benchmark results (tools\perf-bench.ps1) into Markdown comparison tables.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\perf-compare.ps1 -Results benchmarks\perf -A v030 -B v040 > comparison.md
#>
[CmdletBinding()]
param(
    [string]$Results = (Join-Path (Split-Path -Parent $PSScriptRoot) 'benchmarks\perf'),
    [string]$A = 'v030',
    [string]$B = 'v040'
)

function Load($label, $name) {
    $file = Join-Path $Results "$label-$name.json"
    if (Test-Path $file) { Get-Content $file -Raw | ConvertFrom-Json } else { $null }
}

function Pct($old, $new) {
    if ($null -eq $old -or $null -eq $new -or [double]$old -eq 0) { return '' }
    $p = ([double]$new - [double]$old) / [double]$old * 100
    '{0:+0;-0;0}%' -f $p
}

function Row($name, $old, $new, $unit = '') {
    $o = if ($null -eq $old) { '-' } else { "$old$unit" }
    $n = if ($null -eq $new) { '-' } else { "$new$unit" }
    "| $name | $o | $n | $(Pct $old $new) |"
}

$header = "| | $A | $B | change |`n|---|---:|---:|---:|"

# Results merged from several rounds (tools\perf-merge.ps1) carry the number of rounds.
$anyTabs = Load $A 'tabs'
if ($anyTabs -and $anyTabs.rounds) {
    "Every value of the scenario suite is the median of $($anyTabs.rounds) rounds (see tools\perf-merge.ps1)."; ''
}

$sa = Load $A 'startup'; $sb = Load $B 'startup'
if ($sa -and $sb) {
    "### Startup (release builds; medians of $(@($sa.cold).Count) / $(@($sb.cold).Count) first starts, $(@($sa.warm).Count) / $(@($sb.warm).Count) warm starts, $(@($sa.restore5).Count) / $(@($sb.restore5).Count) starts with 5 restored tabs)"; ''
    $header
    Row 'Window visible, first start of a new profile' $sa.coldWindowMedianMs $sb.coldWindowMedianMs ' ms'
    Row 'Window visible, warm start' $sa.warmWindowMedianMs $sb.warmWindowMedianMs ' ms'
    Row 'Window visible, 5 restored tabs' $sa.restore5WindowMedianMs $sb.restore5WindowMedianMs ' ms'
    Row 'First page loaded, first start' $sa.coldFirstPageMedianMs $sb.coldFirstPageMedianMs ' ms'
    Row 'First page loaded, warm start' $sa.warmFirstPageMedianMs $sb.warmFirstPageMedianMs ' ms'
    Row 'First page loaded, 5 restored tabs' $sa.restore5FirstPageMedianMs $sb.restore5FirstPageMedianMs ' ms'
    Row 'Armchro.exe private memory 8 s after the first page (warm)' $sa.warmUiPrivateMedianMB $sb.warmUiPrivateMedianMB ' MB'
    Row 'Armchro.exe private memory (5 restored tabs)' $sa.restore5UiPrivateMedianMB $sb.restore5UiPrivateMedianMB ' MB'
    if (@($sa.update).Count -and @($sb.update).Count) {
        Row "Window visible, first start after an update ($(@($sa.update).Count) / $(@($sb.update).Count) starts)" $sa.updateWindowMedianMs $sb.updateWindowMedianMs ' ms'
        Row 'First page loaded, first start after an update' $sa.updateFirstPageMedianMs $sb.updateFirstPageMedianMs ' ms'
    }

    ''
    # Without a usable compiled cache the lists are parsed: what that costs the interface (0.4.1 work).
    $counters = @('GC pauses until main window shown (ms)', 'allocated until main window shown (MB)', 'GC pauses until first page loaded (ms)', 'allocated until first page loaded (MB)', 'full filter lists loaded', 'main window first rendered')
    foreach ($kind in 'cold', 'update', 'warm') {
        if (-not (@($sa.$kind).Count -and @($sb.$kind).Count)) { continue }
        "Runtime counters, $kind starts (median; 0.3.0 logs none of the GC and allocation counters):"; ''
        "| Counter | $A | $B |"; '|---|---:|---:|'
        foreach ($c in $counters) {
            $va = @($sa.$kind | ForEach-Object { $_.marks.$c } | Where-Object { $null -ne $_ } | Sort-Object)
            $vb = @($sb.$kind | ForEach-Object { $_.marks.$c } | Where-Object { $null -ne $_ } | Sort-Object)
            $ma = if ($va.Count) { $va[[int][math]::Floor(($va.Count - 1) / 2)] } else { '-' }
            $mb = if ($vb.Count) { $vb[[int][math]::Floor(($vb.Count - 1) / 2)] } else { '-' }
            "| $c | $ma | $mb |"
        }

        ''
    }
    'Startup phases (warm start, median, ms after process start):'; ''
    "| Phase | $A | $B |"; '|---|---:|---:|'
    $phases = @('.NET runtime and WPF ready (OnStartup)', 'WebView2 runtime checked', 'app services created', 'profile opened', 'window: constructor entered', 'window: XAML loaded',
                'window: first layout pass done', 'window: native window created', 'main window shown', 'full filter lists loaded', 'first web view created', 'first page loaded')
    foreach ($phase in $phases) {
        $va = @($sa.warm | ForEach-Object { $_.marks.$phase } | Where-Object { $null -ne $_ } | Sort-Object)
        $vb = @($sb.warm | ForEach-Object { $_.marks.$phase } | Where-Object { $null -ne $_ } | Sort-Object)
        $ma = if ($va.Count) { $va[[int][math]::Floor($va.Count / 2)] } else { '-' }
        $mb = if ($vb.Count) { $vb[[int][math]::Floor($vb.Count / 2)] } else { '-' }
        "| $phase | $ma | $mb |"
    }
    ''
}

$ta = Load $A 'tabs'; $tb = Load $B 'tabs'
if ($ta -and $tb) {
    foreach ($k in 'tabs1', 'tabs5', 'tabs10') {
        $ma = $ta.$k.measurement; $mb = $tb.$k.measurement
        "### $($ta.$k.tabs) tab(s), all loaded, 20 s settle, 30 s sample"; ''
        $header
        Row 'Processes' $ma.processes $mb.processes
        Row 'Private memory, all processes' $ma.privateMB $mb.privateMB ' MB'
        Row 'Working set, all processes' $ma.workingSetMB $mb.workingSetMB ' MB'
        Row 'Private working set, all processes' $ma.privateWorkingSetMB $mb.privateWorkingSetMB ' MB'
        Row 'Armchro.exe private memory' $ma.uiPrivateMB $mb.uiPrivateMB ' MB'
        Row 'CPU, all processes (% of all CPUs)' $ma.cpuPercent $mb.cpuPercent '%'
        Row 'CPU, Armchro.exe' $ma.uiCpuPercent $mb.uiCpuPercent '%'
        Row 'Time to open and load all tabs' $ta.$k.openAllMs $tb.$k.openAllMs ' ms'
        Row 'Script round trip (median)' $ta.$k.probe.evalMs $tb.$k.probe.evalMs ' ms'
        Row 'Frame round trip (median)' $ta.$k.probe.frameMs $tb.$k.probe.frameMs ' ms'
        Row 'Largest event-loop delay in the page' $ta.$k.probe.maxLagMs $tb.$k.probe.maxLagMs ' ms'
        if ($ta.$k.tabs -gt 1) {
            Row 'Tab switch until drawn (median)' $ta.$k.tabSwitchMedianMs $tb.$k.tabSwitchMedianMs ' ms'
            Row 'Tab switch until drawn (95th percentile)' $ta.$k.tabSwitchP95Ms $tb.$k.tabSwitchP95Ms ' ms'
        }

        ''
        "Private memory by process role ($A -> $B, MB):"; ''
        '| Role | Count | ' + $A + ' | ' + $B + ' |'; '|---|---:|---:|---:|'
        foreach ($role in 'ui', 'browser', 'gpu', 'renderer', 'utility', 'crashpad') {
            $ra = $ma.byRole.$role; $rb = $mb.byRole.$role
            "| $role | $($ra.count) / $($rb.count) | $($ra.privateMB) | $($rb.privateMB) |"
        }

        ''
    }
}

$pa = Load $A 'profiles'; $pb = Load $B 'profiles'
if ($pa -and $pb) {
    '### Two profiles (3 tabs each)'; ''
    $header
    Row 'One profile, 3 tabs: private memory' $pa.oneProfile.privateMB $pb.oneProfile.privateMB ' MB'
    Row 'Two profiles, 3 tabs each: private memory' $pa.twoProfiles.privateMB $pb.twoProfiles.privateMB ' MB'
    Row 'Added by the second profile' $pa.addedPrivateMB $pb.addedPrivateMB ' MB'
    Row 'Processes added by the second profile' $pa.addedProcesses $pb.addedProcesses
    Row 'Armchro.exe private memory (two profiles)' $pa.twoProfiles.uiPrivateMB $pb.twoProfiles.uiPrivateMB ' MB'
    ''
}

$la = Load $A 'sleep'; $lb = Load $B 'sleep'
if ($la -and $lb) {
    '### Sleeping and unloaded tabs (5 tabs, the 4 background tabs changed)'; ''
    $header
    foreach ($k in 'awake', 'asleep', 'unloaded', 'afterPolicy') {
        Row "Private memory: $k" $la.$k.privateMB $lb.$k.privateMB ' MB'
        Row "Working set: $k" $la.$k.workingSetMB $lb.$k.workingSetMB ' MB'
    }

    Row 'Waking a sleeping tab until drawn' $la.wakeSleepingTabMs $lb.wakeSleepingTabMs ' ms'
    Row 'Reloading an unloaded tab until drawn' $la.reloadUnloadedTabMs $lb.reloadUnloadedTabMs ' ms'
    "| Automatic policy (+16 min / +130 min) | $($la.policyLifecycles.after16min -join ',') / $($la.policyLifecycles.after130min -join ',') | $($lb.policyLifecycles.after16min -join ',') / $($lb.policyLifecycles.after130min -join ',') | |"
    ''
}

$ca = Load $A 'cpu'; $cb = Load $B 'cpu'
if ($ca -and $cb) {
    '### CPU (% of all 4 logical CPUs unless noted)'; ''
    $header
    Row 'Idle, 1 tab: all processes' $ca.idleOneTab.cpuPercent $cb.idleOneTab.cpuPercent '%'
    Row 'Idle, 1 tab: Armchro.exe' $ca.idleOneTab.uiCpuPercent $cb.idleOneTab.uiCpuPercent '%'
    Row 'Browsing (10 page loads): all processes' $ca.browsing.cpuPercent $cb.browsing.cpuPercent '%'
    Row 'Browsing: Armchro.exe' $ca.browsing.uiCpuPercent $cb.browsing.uiCpuPercent '%'
    Row 'Browsing: Armchro.exe interface thread (% of one CPU)' $ca.browsing.uiMainThreadPercentOfOneCpu $cb.browsing.uiMainThreadPercentOfOneCpu '%'
    Row 'Browsing: Armchro.exe other threads (% of one CPU)' $ca.browsing.uiOtherThreadsPercentOfOneCpu $cb.browsing.uiOtherThreadsPercentOfOneCpu '%'
    Row 'Browsing: page load (median)' $ca.browsing.navigationMedianMs $cb.browsing.navigationMedianMs ' ms'
    Row 'Browsing: page load (95th percentile)' $ca.browsing.navigationP95Ms $cb.browsing.navigationP95Ms ' ms'
    Row '200 MB download: all processes' $ca.download200MB.cpuPercent $cb.download200MB.cpuPercent '%'
    Row '200 MB download: Armchro.exe' $ca.download200MB.uiCpuPercent $cb.download200MB.uiCpuPercent '%'
    Row 'Tab switching (40 switches): all processes' $ca.tabSwitching.cpuPercent $cb.tabSwitching.cpuPercent '%'
    Row 'Tab switching: Armchro.exe' $ca.tabSwitching.uiCpuPercent $cb.tabSwitching.uiCpuPercent '%'
    Row 'Tab switching: median until drawn' $ca.tabSwitching.medianMs $cb.tabSwitching.medianMs ' ms'
    Row 'Animated page, window visible' $ca.animationVisible.cpuPercent $cb.animationVisible.cpuPercent '%'
    Row 'Animated page, window minimized' $ca.animationMinimized.cpuPercent $cb.animationMinimized.cpuPercent '%'
    ''
}

$ma = Load $A 'lowmem'; $mb = Load $B 'lowmem'
if ($ma -and $mb) {
    '### Low memory (Windows reports 92% in use; 8 tabs)'; ''
    $header
    Row 'Private memory before' $ma.before.privateMB $mb.before.privateMB ' MB'
    Row 'Private memory after the policy' $ma.after.privateMB $mb.after.privateMB ' MB'
    Row 'Freed' $ma.freedPrivateMB $mb.freedPrivateMB ' MB'
    Row 'Policy checks needed' $ma.policyChecks $mb.policyChecks
    "| Tabs afterwards | $($ma.lifecycles -join ',') | $($mb.lifecycles -join ',') | |"
    ''
}

$xa = Load $A 'churn'; $xb = Load $B 'churn'
if ($xa -and $xb) {
    '### Opening, loading and closing a tab 100 times'; ''
    "| Point | $A processes / private MB / Armchro.exe MB / handles / GDI / USER | $B processes / private MB / Armchro.exe MB / handles / GDI / USER |"; '|---|---|---|'
    for ($i = 0; $i -lt $xa.points.Count; $i++) {
        $p = $xa.points[$i]; $q = $xb.points[$i]
        $name = if ($p.iteration -gt $xa.iterations) { 'after 30 s rest' } else { "after $($p.iteration)" }
        "| $name | $($p.processes) / $($p.privateMB) / $($p.uiPrivateMB) / $($p.uiHandles) / $($p.uiGdi) / $($p.uiUser) | $($q.processes) / $($q.privateMB) / $($q.uiPrivateMB) / $($q.uiHandles) / $($q.uiGdi) / $($q.uiUser) |"
    }

    ''
    Row 'Open, load and close (median)' $xa.openLoadCloseMedianMs $xb.openLoadCloseMedianMs ' ms'
    ''
}

$ia = Load $A 'idle'; $ib = Load $B 'idle'
if ($ia -and $ib) {
    "### $($ia.minutes) minutes idle (5 tabs, window open)"; ''
    $header
    Row 'Average CPU, all processes' $ia.averageCpuPercent $ib.averageCpuPercent '%'
    Row 'Average CPU, Armchro.exe' $ia.averageUiCpuPercent $ib.averageUiCpuPercent '%'
    foreach ($minute in 1, 15, 30) {
        $p = $ia.samples | Where-Object minute -eq $minute; $q = $ib.samples | Where-Object minute -eq $minute
        Row "Private memory at minute $minute" $p.privateMB $q.privateMB ' MB'
        Row "Armchro.exe private memory at minute $minute" $p.uiPrivateMB $q.uiPrivateMB ' MB'
    }

    "| Tab states at the end | $(($ia.samples | Select-Object -Last 1).tabs) | $(($ib.samples | Select-Object -Last 1).tabs) | |"
    ''
}

$ba = Load $A 'browse'; $bb = Load $B 'browse'
if ($ba -and $bb) {
    "### $($ba.minutes)-minute browsing session (same seeded sequence)"; ''
    $header
    Row 'Actions' $ba.actions $bb.actions
    Row 'Page loads' $ba.navigations $bb.navigations
    Row 'Page load (median)' $ba.navigationMedianMs $bb.navigationMedianMs ' ms'
    Row 'Page load (95th percentile)' $ba.navigationP95Ms $bb.navigationP95Ms ' ms'
    Row 'Tab switch until drawn (median)' $ba.tabSwitchMedianMs $bb.tabSwitchMedianMs ' ms'
    Row 'Tab switch until drawn (95th percentile)' $ba.tabSwitchP95Ms $bb.tabSwitchP95Ms ' ms'
    Row 'Average CPU, all processes' ([math]::Round(($ba.samples | Measure-Object cpuPercent -Average).Average, 2)) ([math]::Round(($bb.samples | Measure-Object cpuPercent -Average).Average, 2)) '%'
    Row 'Average CPU, Armchro.exe' ([math]::Round(($ba.samples | Measure-Object uiCpuPercent -Average).Average, 2)) ([math]::Round(($bb.samples | Measure-Object uiCpuPercent -Average).Average, 2)) '%'
    Row 'Private memory, average of samples' ([math]::Round(($ba.samples | Measure-Object privateMB -Average).Average)) ([math]::Round(($bb.samples | Measure-Object privateMB -Average).Average)) ' MB'
    Row 'Private memory, highest sample' ([math]::Round(($ba.samples | Measure-Object privateMB -Maximum).Maximum)) ([math]::Round(($bb.samples | Measure-Object privateMB -Maximum).Maximum)) ' MB'
    Row 'Armchro.exe private memory, first sample' ($ba.samples | Select-Object -First 1).uiPrivateMB ($bb.samples | Select-Object -First 1).uiPrivateMB ' MB'
    Row 'Armchro.exe private memory, last sample' ($ba.samples | Select-Object -Last 1).uiPrivateMB ($bb.samples | Select-Object -Last 1).uiPrivateMB ' MB'
    ''
}
