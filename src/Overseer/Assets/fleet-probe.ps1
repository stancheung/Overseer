# fleet-probe.ps1 - one-shot system snapshot, JSON on stdout.
#
# Runs UNELEVATED on the target. Everything here is readable by a filtered
# token over SSH: the CIM classes below need no admin, and
# NtQuerySystemInformation is deliberately NOT used (it returns garbage
# unelevated - see the skill note).
#
# Emits exactly one JSON object, compact, no other output. Anything that
# writes to stdout breaks the collector's parse, so diagnostics go to stderr
# or are omitted.
#
# A counter that cannot be read is emitted as $null, never 0. A zero would be
# stored and rendered as a real reading - a box at "0% CPU, 0 B/s network"
# looks idle, not unmeasured.
#
# Libre Hardware Monitor's http://127.0.0.1:8085/data.json is preferred for
# every counter it actually has (commit, RAM, CPU, disk fullness, NIC rates)
# and for a short list of hardware temperatures (CPU package and hottest
# core, GPU core/hot spot/memory, drive temperature, named board probes). The
# CIM query for a replaced counter is skipped. Pool, pagefile,
# processes, handles, threads, queue, uptime and OS name are not in that tree
# and always come from CIM. A missing server or a missing sensor falls back to
# CIM; there is no CIM fallback for temperature, so a host without LHM simply
# reports none. Keep the sensor names and the NIC filter in lockstep with
# internal/app/lhm.go.

$ErrorActionPreference = 'SilentlyContinue'
# Progress records go to stderr as CLIXML and would corrupt a JSON parse.
$ProgressPreference = 'SilentlyContinue'

function Get-MB([double]$bytes) { [int64][math]::Round($bytes / 1MB) }

# Nullable sibling of Get-MB: a counter the provider did not return must be
# $null in the JSON, never a confident 0 MB (see the header note).
function Get-MBn($bytes) {
    if ($null -eq $bytes) { return $null }
    return Get-MB ([double]$bytes)
}

# Measure strings such as "25.7 GB", "8.5 %", "249.4 KB/s". $null on a miss,
# never a confident 0 from a unit we do not recognise.
function Convert-LHMNumber([string]$s) {
    if ($s -notmatch '^\s*([+-]?[0-9]+(?:[.,][0-9]+)?)\s*(.*)$') { return $null }
    $raw = $Matches[1]
    if ($raw.Contains(',') -and -not $raw.Contains('.')) { $raw = $raw.Replace(',', '.') }
    return [pscustomobject]@{ N = [double]$raw; Unit = ([string]$Matches[2]).Trim().ToUpperInvariant() }
}
function Convert-LHMToMB([string]$s) {
    $m = Convert-LHMNumber $s
    if (-not $m) { return $null }
    $u = $m.Unit -replace '/S$',''
    switch ($u) {
        'B'  { return [int64][math]::Round($m.N / 1MB) }
        'KB' { return [int64][math]::Round($m.N / 1KB) }
        'MB' { return [int64][math]::Round($m.N) }
        'GB' { return [int64][math]::Round($m.N * 1KB) }
        'TB' { return [int64][math]::Round($m.N * 1MB) }
        default { return $null }
    }
}
function Convert-LHMToBps([string]$s) {
    $m = Convert-LHMNumber $s
    if (-not $m) { return $null }
    $u = $m.Unit -replace '/S$',''
    switch ($u) {
        'B'  { return [int64][math]::Round($m.N) }
        'KB' { return [int64][math]::Round($m.N * 1KB) }
        'MB' { return [int64][math]::Round($m.N * 1MB) }
        'GB' { return [int64][math]::Round($m.N * 1GB) }
        default { return $null }
    }
}
function Convert-LHMPct([string]$s) {
    $m = Convert-LHMNumber $s
    if (-not $m) { return $null }
    if ($m.Unit -and $m.Unit -ne '%') { return $null }
    return [math]::Round($m.N, 2)
}
function Convert-LHMTempC([string]$s) {
    $m = Convert-LHMNumber $s
    if (-not $m) { return $null }
    if ($m.Unit -notmatch 'C$') { return $null }
    if ($m.N -lt -20 -or $m.N -gt 130) { return $null }
    return [math]::Round($m.N, 1)
}
function Test-LHMIOD([string]$n) {
    return ($n -like '*iod*' -and $n -notlike '*diode*')
}
function Get-CPUTempScore([string]$n) {
    if ($n -eq 'cpu package') { return 1 }
    if ($n -match 'tctl') { return 2 }
    # CCD/IOD dies are also named "... Tdie" but they are extra rows, not the package.
    if ($n -match 'tdie' -and $n -notmatch 'ccd' -and -not (Test-LHMIOD $n)) { return 2 }
    if ($n -eq 'core max') { return 3 }
    if ($n -eq 'cpu core') { return 4 }
    if ($n -eq 'core average') { return 5 }
    if ($n -like 'cpu core #*') { return 6 }
    return 0
}
function Test-LHMUnlabelledTemp([string]$n) {
    return ($n -like 'temperature #*') -or ($n -like 'temp #*') -or ($n -like 'tmpin*')
}
function Test-LHMCpuExtra([string]$n) {
    if ($n -like '*ccd*') { return $true }
    if (Test-LHMIOD $n) { return $true }
    if ($n -eq 'soc' -or $n -like 'soc *' -or $n -like '* soc*') { return $true }
    return $false
}
function Get-LHMGpuRole([string]$n) {
    if ((Get-GPUTempScore $n) -gt 0) { return 'core' }
    if ($n -match 'hot spot|hotspot') { return 'hot' }
    if ($n -match 'memory' -and $n -match 'gpu|junction') { return 'mem' }
    if ($n -match 'gpu' -and $n -match 'vr|vrm') { return 'vr' }
    return ''
}
function Format-LHMGpuName([string]$sensor, [string]$hw) {
    if (-not $hw -or $sensor -eq $hw) { return $sensor }
    return "$sensor ($hw)"
}
function Get-LHMBoardLabel([string]$n, [string]$orig) {
    switch ($n) {
        'cpu core' { return 'CPU Core' }
        'cpu' { return 'CPU' }
        'cputin' { return 'CPU' }
        'system' { return 'System' }
        'systin' { return 'System' }
        'motherboard' { return 'System' }
        'pch' { return 'PCH' }
        'pch core' { return 'PCH' }
        'chipset' { return 'PCH' }
        'cpu socket' { return 'CPU Socket' }
        'socket' { return 'CPU Socket' }
        'auxiliary' { return 'Aux' }
        'auxtin' { return 'Aux' }
        'dimm' { return 'DIMM' }
        'memory' { return 'Memory' }
    }
    if ($n -match 'vrm|mosfet' -or $n -eq 'mos') { return $orig }
    if ($n -match 'chipset|pch|dimm') { return $orig }
    return $null
}
function Get-GPUTempScore([string]$n) {
    switch ($n) {
        'gpu core' { return 1 }
        'gpu temperature' { return 2 }
        'gpu diode' { return 3 }
    }
    return 0
}
function Test-LHMRealNic([string]$name) {
    return $name -notmatch 'Npcap|QoS Packet|WFP |Filter Driver|LightWeight Filter|Lightweight Filter|Virtual Switch Extension|Kernel Debugger|isatap|Teredo|Loopback|Pseudo|Native WiFi Filter|Virtual WiFi Filter'
}
function Get-LHMTree {
    try {
        $req = [System.Net.HttpWebRequest]::Create('http://127.0.0.1:8085/data.json')
        $req.Timeout = 2000
        $req.ReadWriteTimeout = 2000
        $req.Proxy = New-Object System.Net.WebProxy
        $resp = $req.GetResponse()
        try {
            $sr = New-Object System.IO.StreamReader($resp.GetResponseStream())
            try { return ($sr.ReadToEnd() | ConvertFrom-Json) }
            finally { $sr.Close() }
        } finally { $resp.Close() }
    } catch { return $null }
}
function Import-LibreHardware($out, $from) {
    $tree = Get-LHMTree
    if (-not $tree) { return }
    # script: so the nested walk sees the list. A function-local list is not
    # visible to a nested function on Windows PowerShell 5.1.
    $script:lhmRows = New-Object System.Collections.Generic.List[object]
    function Walk($node, $parent, $grand) {
        if ($null -eq $node) { return }
        $self = [string]$node.Text
        # The tree is mostly NIC filter adapters and sensor groups the board
        # does not use. Skipping them is what keeps this cheaper than CIM.
        # Temperatures stays: pickLHMTemps below keeps only the critical ones.
        if ($self -match '^(Voltages|Clocks|Powers|Factors|Controls|Levels|Frequencies|Parameters)$') { return }
        if ($self -and -not (Test-LHMRealNic $self)) { return }
        $kids = @()
        if ($null -ne $node.Children) { $kids = @($node.Children) }
        if ($kids.Count -eq 0) {
            $val = [string]$node.Value
            if ($parent -and $grand -and $val) {
                $script:lhmRows.Add([pscustomobject]@{ hw = $grand; grp = $parent; name = [string]$node.Text; value = $val }) | Out-Null
            }
            return
        }
        foreach ($k in $kids) { Walk $k $self $parent }
    }
    Walk $tree '' ''
    $rows = $script:lhmRows

    $vm = @($rows | Where-Object { $_.hw -eq 'Virtual Memory' })
    $used = @($vm | Where-Object { $_.grp -eq 'Data' -and $_.name -eq 'Memory Used' } | Select-Object -First 1)
    $avail = @($vm | Where-Object { $_.grp -eq 'Data' -and $_.name -eq 'Memory Available' } | Select-Object -First 1)
    $load = @($vm | Where-Object { $_.grp -eq 'Load' -and $_.name -eq 'Memory' } | Select-Object -First 1)
    if ($used.Count -gt 0 -and $avail.Count -gt 0) {
        $u = Convert-LHMToMB $used[0].value
        $a = Convert-LHMToMB $avail[0].value
        if ($null -ne $u -and $null -ne $a) {
            $out.commit_mb = $u
            $out.limit_mb = $u + $a
            if ($load.Count -gt 0) {
                $p = Convert-LHMPct $load[0].value
                if ($null -ne $p) { $out.commit_pct = $p }
            } elseif ($out.limit_mb -gt 0) {
                $out.commit_pct = [math]::Round(100.0 * $u / $out.limit_mb, 2)
            }
            $from.commit = $true
        }
    }

    $tm = @($rows | Where-Object { $_.hw -eq 'Total Memory' })
    $ru = @($tm | Where-Object { $_.grp -eq 'Data' -and $_.name -eq 'Memory Used' } | Select-Object -First 1)
    $ra = @($tm | Where-Object { $_.grp -eq 'Data' -and $_.name -eq 'Memory Available' } | Select-Object -First 1)
    if ($ru.Count -gt 0 -and $ra.Count -gt 0) {
        $u = Convert-LHMToMB $ru[0].value
        $a = Convert-LHMToMB $ra[0].value
        if ($null -ne $u -and $null -ne $a) {
            $out.ram_mb = $u + $a
            $out.mem_avail_mb = $a
            $from.ram = $true
        }
    }

    $cpu = @($rows | Where-Object { $_.grp -eq 'Load' -and $_.name -eq 'CPU Total' } | Select-Object -First 1)
    if ($cpu.Count -gt 0) {
        $p = Convert-LHMPct $cpu[0].value
        if ($null -ne $p) {
            $out.cpu_pct = $p
            $out.cpu_name = ([string]$cpu[0].hw).Trim()
            $from.cpu = $true
            $from.cpu_name = $true
        }
    }

    $diskHw = @($rows | Where-Object { ($_.grp -eq 'Load' -and $_.name -eq 'Used Space') -or ($_.grp -eq 'Data' -and $_.name -eq 'Free Space') } | Select-Object -ExpandProperty hw -Unique)
    $disks = @()
    foreach ($hw in $diskHw) {
        $us = @($rows | Where-Object { $_.hw -eq $hw -and $_.grp -eq 'Load' -and $_.name -eq 'Used Space' } | Select-Object -First 1)
        $fr = @($rows | Where-Object { $_.hw -eq $hw -and $_.grp -eq 'Data' -and $_.name -eq 'Free Space' } | Select-Object -First 1)
        if ($us.Count -eq 0 -or $fr.Count -eq 0) { continue }
        $pct = Convert-LHMPct $us[0].value
        $free = Convert-LHMToMB $fr[0].value
        if ($null -eq $pct -or $null -eq $free) { continue }
        $total = $free
        if ($pct -lt 99.95) { $total = [int64][math]::Round($free / (1.0 - ($pct / 100.0))) }
        $disks += [ordered]@{ name = [string]$hw; total_mb = $total; free_mb = $free; used_pct = $pct }
    }
    if ($disks.Count -gt 0) {
        $out.disks = @($disks | Sort-Object { $_.name })
        $from.disks = $true
    }

    $nicHw = @($rows | Where-Object { $_.grp -eq 'Throughput' -and ($_.name -eq 'Upload Speed' -or $_.name -eq 'Download Speed') -and (Test-LHMRealNic $_.hw) } | Select-Object -ExpandProperty hw -Unique)
    $nets = @()
    foreach ($hw in $nicHw) {
        $up = @($rows | Where-Object { $_.hw -eq $hw -and $_.name -eq 'Upload Speed' } | Select-Object -First 1)
        $dn = @($rows | Where-Object { $_.hw -eq $hw -and $_.name -eq 'Download Speed' } | Select-Object -First 1)
        if ($up.Count -eq 0 -or $dn.Count -eq 0) { continue }
        $tx = Convert-LHMToBps $up[0].value
        $rx = Convert-LHMToBps $dn[0].value
        if ($null -eq $tx -or $null -eq $rx) { continue }
        $nets += [ordered]@{ name = [string]$hw; rx_bps = $rx; tx_bps = $tx }
    }
    if ($nets.Count -gt 0) {
        $out.nets = @($nets | Sort-Object { -($_.rx_bps + $_.tx_bps) }, { $_.name } | Select-Object -First 4)
        $from.nets = $true
    }

    # Short list, same rules as pickLHMTemps in lhm.go: CPU package plus Core
    # Max (and each CCD/IOD), GPU core plus hot spot, memory and VR, hottest
    # reading per drive, and named board probes. Thresholds, Distance to TjMax,
    # individual cores and unlabelled Temperature #N channels are not readings.
    $diskSet = @{}
    foreach ($h in $diskHw) { $diskSet[[string]$h] = $true }
    $cpuHw = ''
    if ($cpu.Count -gt 0) { $cpuHw = ([string]$cpu[0].hw).Trim() }
    $cpuPick = $null; $cpuSc = 99; $coreMax = $null; $cpuFallback = $null; $fbSc = 99
    $cpuExtra = New-Object System.Collections.Generic.List[object]
    $gpus = @{}
    $boards = New-Object System.Collections.Generic.List[object]
    $diskPick = @{}
    foreach ($r in $rows) {
        if ($r.grp -ne 'Temperatures') { continue }
        $nm = ([string]$r.name).Trim()
        $ln = $nm.ToLowerInvariant()
        if ($ln -match 'tjmax|warning|critical') { continue }
        if (Test-LHMUnlabelledTemp $ln) { continue }
        $c = Convert-LHMTempC ([string]$r.value)
        if ($null -eq $c) { continue }
        $hw = ([string]$r.hw).Trim()
        if ($diskSet.ContainsKey($hw) -or $ln.StartsWith('composite temperature')) {
            if (-not $diskPick.ContainsKey($hw) -or $c -gt [double]$diskPick[$hw]) { $diskPick[$hw] = $c }
            continue
        }
        $onCPU = [bool]($cpuHw -and $hw -eq $cpuHw)
        # CCD/IOD are dies even when this tree had no CPU Total to name the
        # hardware. SoC is only taken from the CPU node: "VR SoC" is a GPU rail.
        if ((Test-LHMCpuExtra $ln) -and ($onCPU -or $ln -like '*ccd*' -or (Test-LHMIOD $ln))) {
            $cpuExtra.Add([pscustomobject]@{ name = $nm; c = $c }) | Out-Null
            continue
        }
        if ($onCPU) {
            $sc = Get-CPUTempScore $ln
            if ($sc -ge 1 -and $sc -le 2) {
                if ($null -eq $cpuPick -or $sc -lt $cpuSc -or ($sc -eq $cpuSc -and $c -gt [double]$cpuPick.c)) {
                    $cpuPick = [pscustomobject]@{ name = $nm; c = $c }
                    $cpuSc = $sc
                }
                continue
            }
            if ($ln -eq 'core max') {
                if ($null -eq $coreMax -or $c -gt [double]$coreMax.c) {
                    $coreMax = [pscustomobject]@{ name = $nm; c = $c }
                }
                continue
            }
            if ($sc -gt 2) {
                if ($null -eq $cpuFallback -or $sc -lt $fbSc -or ($sc -eq $fbSc -and $c -gt [double]$cpuFallback.c)) {
                    $cpuFallback = [pscustomobject]@{ name = $nm; c = $c }
                    $fbSc = $sc
                }
                continue
            }
        } else {
            $sc = Get-CPUTempScore $ln
            if ($sc -ge 1 -and $sc -le 2) {
                if ($null -eq $cpuPick -or $sc -lt $cpuSc -or ($sc -eq $cpuSc -and $c -gt [double]$cpuPick.c)) {
                    $cpuPick = [pscustomobject]@{ name = $nm; c = $c }
                    $cpuSc = $sc
                }
                continue
            }
        }
        $role = Get-LHMGpuRole $ln
        if ($role) {
            if (-not $gpus.ContainsKey($hw)) {
                $gpus[$hw] = @{
                    hasCore = $false; coreName = ''; coreC = 0.0; coreSc = 99
                    hasHot = $false; hotName = ''; hotC = 0.0
                    hasMem = $false; memName = ''; memC = 0.0; memJ = $false
                    vrs = (New-Object System.Collections.Generic.List[object])
                }
            }
            $g = $gpus[$hw]
            switch ($role) {
                'core' {
                    $gsc = Get-GPUTempScore $ln
                    if (-not $g.hasCore -or $gsc -lt [int]$g.coreSc -or ($gsc -eq [int]$g.coreSc -and $c -gt [double]$g.coreC)) {
                        $g.coreName = Format-LHMGpuName $nm $hw
                        $g.coreC = $c
                        $g.coreSc = $gsc
                        $g.hasCore = $true
                    }
                }
                'hot' {
                    if (-not $g.hasHot -or $c -gt [double]$g.hotC) {
                        $g.hotName = Format-LHMGpuName $nm $hw
                        $g.hotC = $c
                        $g.hasHot = $true
                    }
                }
                'mem' {
                    $isJ = $ln -match 'junction'
                    if (-not $g.hasMem -or ($isJ -and -not $g.memJ) -or (($isJ -eq [bool]$g.memJ) -and $c -gt [double]$g.memC)) {
                        $g.memName = Format-LHMGpuName $nm $hw
                        $g.memC = $c
                        $g.memJ = [bool]$isJ
                        $g.hasMem = $true
                    }
                }
                'vr' {
                    $g.vrs.Add([pscustomobject]@{ name = (Format-LHMGpuName $nm $hw); c = $c }) | Out-Null
                }
            }
            continue
        }
        $label = Get-LHMBoardLabel $ln $nm
        if ($null -ne $label -and $label -ne '') {
            $boards.Add([pscustomobject]@{ label = [string]$label; hw = $hw; c = $c }) | Out-Null
        }
    }
    $temps = New-Object System.Collections.Generic.List[object]
    if ($null -ne $cpuPick) {
        $temps.Add([ordered]@{ kind = 'cpu'; name = [string]$cpuPick.name; temp_c = [double]$cpuPick.c }) | Out-Null
    }
    if ($null -ne $coreMax -and ($null -eq $cpuPick -or [string]$coreMax.name -ne [string]$cpuPick.name)) {
        $temps.Add([ordered]@{ kind = 'cpu'; name = [string]$coreMax.name; temp_c = [double]$coreMax.c }) | Out-Null
    }
    if ($null -eq $cpuPick -and $null -eq $coreMax -and $null -ne $cpuFallback) {
        $temps.Add([ordered]@{ kind = 'cpu'; name = [string]$cpuFallback.name; temp_c = [double]$cpuFallback.c }) | Out-Null
    }
    # A generic List cannot be wrapped with @() on Windows PowerShell 5.1
    # (Argument types do not match), so copy to a normal array before sorting.
    $extraArr = @()
    for ($i = 0; $i -lt $cpuExtra.Count; $i++) { $extraArr += $cpuExtra[$i] }
    foreach ($ex in @($extraArr | Sort-Object { $_.name })) {
        if ($null -eq $ex) { continue }
        $temps.Add([ordered]@{ kind = 'cpu'; name = [string]$ex.name; temp_c = [double]$ex.c }) | Out-Null
    }
    if ($temps.Count -eq 0 -and $boards.Count -gt 0) {
        $bestI = -1
        for ($i = 0; $i -lt $boards.Count; $i++) {
            if ($boards[$i].label -ne 'CPU Core') { continue }
            if ($bestI -lt 0 -or $boards[$i].c -gt $boards[$bestI].c) { $bestI = $i }
        }
        if ($bestI -ge 0) {
            $temps.Add([ordered]@{ kind = 'cpu'; name = 'CPU Core'; temp_c = [double]$boards[$bestI].c }) | Out-Null
            $boards.RemoveAt($bestI)
        }
    }
    foreach ($hw in @($gpus.Keys | Sort-Object)) {
        $g = $gpus[$hw]
        if ($g.hasCore) { $temps.Add([ordered]@{ kind = 'gpu'; name = [string]$g.coreName; temp_c = [double]$g.coreC }) | Out-Null }
        if ($g.hasHot) { $temps.Add([ordered]@{ kind = 'gpu'; name = [string]$g.hotName; temp_c = [double]$g.hotC }) | Out-Null }
        if ($g.hasMem) { $temps.Add([ordered]@{ kind = 'gpu'; name = [string]$g.memName; temp_c = [double]$g.memC }) | Out-Null }
        $vrItems = @()
        for ($i = 0; $i -lt $g.vrs.Count; $i++) { $vrItems += $g.vrs[$i] }
        if ($vrItems.Count -gt 4) {
            $vrItems = @($vrItems | Sort-Object { -$_.c }, { $_.name } | Select-Object -First 4)
        }
        foreach ($vr in @($vrItems | Sort-Object { $_.name })) {
            if ($null -eq $vr) { continue }
            $temps.Add([ordered]@{ kind = 'gpu'; name = [string]$vr.name; temp_c = [double]$vr.c }) | Out-Null
        }
    }
    $boardCounts = @{}
    foreach ($b in $boards) { $boardCounts[$b.label] = 1 + [int]$boardCounts[$b.label] }
    $boardRows = @()
    foreach ($b in $boards) {
        $bname = [string]$b.label
        if ([int]$boardCounts[$bname] -gt 1 -and $b.hw) { $bname = "$bname ($($b.hw))" }
        $boardRows += [pscustomobject]@{ name = $bname; c = $b.c }
    }
    foreach ($b in @($boardRows | Sort-Object { $_.name }, { -$_.c })) {
        if ($null -eq $b) { continue }
        $temps.Add([ordered]@{ kind = 'board'; name = [string]$b.name; temp_c = [double]$b.c }) | Out-Null
    }
    foreach ($hw in @($diskPick.Keys | Sort-Object)) {
        $temps.Add([ordered]@{ kind = 'disk'; name = [string]$hw; temp_c = [double]$diskPick[$hw] }) | Out-Null
    }
    if ($temps.Count -gt 0) {
        $tempArr = @()
        for ($i = 0; $i -lt $temps.Count; $i++) { $tempArr += $temps[$i] }
        $out.temps = @($tempArr)
        $from.temps = $true
    }

    # Probe flags are disks/nets/temps; the collector's tag says disk/net/temp.
    $tag = @()
    if ($from.commit) { $tag += 'commit' }
    if ($from.ram) { $tag += 'ram' }
    if ($from.cpu) { $tag += 'cpu' }
    if ($from.disks) { $tag += 'disk' }
    if ($from.nets) { $tag += 'net' }
    if ($from.temps) { $tag += 'temp' }
    $out.lhm = ($tag -join ',')
}

$out = [ordered]@{
    ok        = $false
    host      = $env:COMPUTERNAME
    error     = $null
    ts        = (Get-Date).ToUniversalTime().ToString('o')
    commit_mb = 0
    limit_mb  = 0
    commit_pct = 0.0
    pool_paged_mb = 0
    pool_nonpaged_mb = 0
    ram_mb    = 0
    mem_avail_mb = 0
    pagefile_mb = 0
    pagefile_auto = $null
    proc_count = 0
    uptime_h  = 0.0
    cpu_pct   = $null
    cpu_queue = $null
    cpu_cores = 0
    cpu_name  = ''
    handles   = 0
    threads   = 0
    os_name   = ''
    lhm       = ''
    disks     = @()
    nets      = @()
    temps     = @()
    top       = @()
}

$fromLHM = @{ commit = $false; ram = $false; cpu = $false; cpu_name = $false; disks = $false; nets = $false; temps = $false }
try { Import-LibreHardware $out $fromLHM } catch {
    $fromLHM = @{ commit = $false; ram = $false; cpu = $false; cpu_name = $false; disks = $false; nets = $false; temps = $false }
    $out.lhm = ''
    $out.temps = @()
}

try {
    $os  = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
    $mem = Get-CimInstance Win32_PerfRawData_PerfOS_Memory -ErrorAction Stop

    # RAM and commit come from data.json when LHM has them. The Memory
    # query still runs: paged pool is not in that tree.
    if (-not $fromLHM.ram) {
        $out.ram_mb = Get-MB ([double]$os.TotalVisibleMemorySize * 1KB)
        # Available (free + standby cache), not FreePhysicalMemory: total minus
        # available is the "in use" figure Task Manager shows, while total minus
        # free would count the standby list as used and overstate pressure.
        $out.mem_avail_mb = Get-MB ([double]$mem.AvailableBytes)
    }
    $out.os_name = ([string]$os.Caption).Trim()

    # Commit limit and charge come from the same counter set, so they are
    # consistent with Task Manager / Get-Counter '\Memory\Commit Limit'.
    if (-not $fromLHM.commit) {
        $limitB  = [double]$mem.CommitLimit
        $commitB = [double]$mem.CommittedBytes
        $out.limit_mb  = Get-MB $limitB
        $out.commit_mb = Get-MB $commitB
        if ($limitB -gt 0) { $out.commit_pct = [math]::Round(100.0 * $commitB / $limitB, 2) }
    }

    $out.pool_paged_mb    = Get-MB ([double]$mem.PoolPagedBytes)
    $out.pool_nonpaged_mb = Get-MB ([double]$mem.PoolNonpagedBytes)

    $out.uptime_h = [math]::Round(((Get-Date) - $os.LastBootUpTime).TotalHours, 2)

    # Pagefile: the thing that silently halved this fleet's headroom once.
    $pfTotal = 0
    foreach ($pf in @(Get-CimInstance Win32_PageFileUsage)) { $pfTotal += [int]$pf.AllocatedBaseSize }
    $out.pagefile_mb = $pfTotal
    $out.pagefile_auto = [bool](Get-CimInstance Win32_ComputerSystem).AutomaticManagedPagefile

    # ---- CPU -------------------------------------------------------------
    # The *FormattedData* classes are pre-computed by the perf provider, so a
    # single query returns a rate. The RawData classes need two samples and a
    # timer, which a one-shot probe does not have.
    if (-not $fromLHM.cpu_name) {
        $cpuInfo = @(Get-CimInstance Win32_Processor | Select-Object -First 1)
        if ($cpuInfo.Count -gt 0) { $out.cpu_name = ([string]$cpuInfo[0].Name).Trim() }
    }
    $out.cpu_cores = [int](Get-CimInstance Win32_ComputerSystem).NumberOfLogicalProcessors

    if (-not $fromLHM.cpu) {
        $cpu = @(Get-CimInstance Win32_PerfFormattedData_PerfOS_Processor -Filter "Name='_Total'")
        if ($cpu.Count -gt 0 -and $null -ne $cpu[0].PercentProcessorTime) {
            $out.cpu_pct = [double]$cpu[0].PercentProcessorTime
        }
    }

    $sys = @(Get-CimInstance Win32_PerfFormattedData_PerfOS_System | Select-Object -First 1)
    if ($sys.Count -gt 0) {
        if ($null -ne $sys[0].ProcessorQueueLength) { $out.cpu_queue = [double]$sys[0].ProcessorQueueLength }
    }

    # Handles and threads live on the process counter set, not the system one:
    # Win32_PerfFormattedData_PerfOS_System has no HandleCount at all, so asking
    # it returned a silent 0 and the board showed an idle-looking box.
    $pt = @(Get-CimInstance Win32_PerfFormattedData_PerfProc_Process -Filter "Name='_Total'" |
        Select-Object -First 1)
    if ($pt.Count -gt 0) {
        $out.handles = [int64]$pt[0].HandleCount
        $out.threads = [int64]$pt[0].ThreadCount
    }

    # ---- Disk ------------------------------------------------------------
    # DriveType=3 is a local fixed disk. Removable and network volumes are
    # excluded: a USB stick at 99% is not the fleet's problem.
    if (-not $fromLHM.disks) {
    $out.disks = @(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' |
        Where-Object { $_.Size -gt 0 } |
        Sort-Object DeviceID |
        ForEach-Object {
            $tot  = [double]$_.Size
            $free = [double]$_.FreeSpace
            $used = 0.0
            if ($tot -gt 0) { $used = [math]::Round(100.0 * (1.0 - ($free / $tot)), 1) }
            [ordered]@{
                name     = [string]$_.DeviceID
                total_mb = Get-MB $tot
                free_mb  = Get-MB $free
                used_pct = $used
            }
        })
    }

    # ---- Network ---------------------------------------------------------
    # BytesReceivedPersec / BytesSentPersec are already per-second rates. The
    # loopback and tunnel pseudo-interfaces are dropped: they carry no real
    # traffic and would show a busy adapter on an idle host.
    if (-not $fromLHM.nets) {
    $out.nets = @(Get-CimInstance Win32_PerfFormattedData_Tcpip_NetworkInterface |
        Where-Object { $_.Name -notmatch 'Loopback|isatap|Teredo|Pseudo' } |
        Sort-Object { [double]$_.BytesTotalPersec } -Descending |
        Select-Object -First 4 |
        ForEach-Object {
            [ordered]@{
                name   = [string]$_.Name
                rx_bps = [int64][double]$_.BytesReceivedPersec
                tx_bps = [int64][double]$_.BytesSentPersec
            }
        })
    }

    # Process resource use, for the expanded view's sortable table. CPU and
    # I/O are RATES, and the formatted per-process counters
    # (Win32_PerfFormattedData_PerfProc_Process) read 0 on a one-shot probe:
    # PercentProcessorTime is an integer percent over a provider window the
    # probe does not wait out, so every process ties at 0 and the CPU/IO
    # sorts are meaningless. Instead take two Win32_Process snapshots 1s
    # apart and delta the cumulative counters it already exposes -
    # kernel+user time (100ns units) for CPU, read+write+other transfer
    # counts for I/O - against the measured elapsed time. RAM (working set)
    # and commit (PageFileUsage, private bytes) are instantaneous readings
    # from the second snapshot. The extra second is per-host, and polls run
    # in parallel batches, so it does not serialise onto the fleet.
    $procProps = 'ProcessId', 'Name', 'KernelModeTime', 'UserModeTime', 'ReadTransferCount', 'WriteTransferCount', 'OtherTransferCount', 'WorkingSetSize', 'PageFileUsage'
    $snap1 = @{}
    foreach ($wp in @(Get-CimInstance Win32_Process -Property $procProps)) { $snap1[[int]$wp.ProcessId] = $wp }
    $tBefore = Get-Date
    Start-Sleep -Milliseconds 1000
    $snap2 = @(Get-CimInstance Win32_Process -Property $procProps)
    $elapsedTicks = [math]::Max(1, ((Get-Date) - $tBefore).Ticks)
    $elapsedSec = $elapsedTicks / 10000000.0
    $cores = [math]::Max(1, $out.cpu_cores)
    $out.proc_count = $snap2.Count

    $all = @()
    foreach ($wp in $snap2) {
        $pidInt = [int]$wp.ProcessId
        # PID 0 is the Idle pseudo-process: its "CPU time" is all the time
        # nothing ran, so it would head every CPU sort while meaning nothing.
        if ($pidInt -eq 0) { continue }
        $cpuPct = $null
        $ioBps = $null
        $prev = $snap1[$pidInt]
        if ($prev) {
            $cpuTicks = ([int64]$wp.KernelModeTime + [int64]$wp.UserModeTime) - ([int64]$prev.KernelModeTime + [int64]$prev.UserModeTime)
            if ($cpuTicks -lt 0) { $cpuTicks = 0 }
            # Share of ALL processor time in the window (Task Manager's
            # convention): a process saturating one core of 12 reads ~8%.
            $cpuPct = [math]::Round(100.0 * $cpuTicks / ($elapsedTicks * $cores), 2)
            $ioBytes = ([int64]$wp.ReadTransferCount + [int64]$wp.WriteTransferCount + [int64]$wp.OtherTransferCount) - ([int64]$prev.ReadTransferCount + [int64]$prev.WriteTransferCount + [int64]$prev.OtherTransferCount)
            if ($ioBytes -lt 0) { $ioBytes = 0 }
            $ioBps = [int64]($ioBytes / $elapsedSec)
        }
        $all += [ordered]@{
            name      = [string]$wp.Name
            pid       = $pidInt
            cpu_pct   = $cpuPct
            ram_mb    = Get-MBn $wp.WorkingSetSize
            commit_mb = Get-MBn ([double]$wp.PageFileUsage * 1KB)
            io_bps    = $ioBps
        }
    }

    # The table re-ranks client-side by whichever category is clicked, so the
    # probe cannot ship only the commit top 10 - a CPU hog with small commit
    # would be missing before the sort ever ran. Ship the union of the top 10
    # by each category (deduplicated by PID, at most 40 rows); the UI shows
    # the top 10 of the active column. Wire order is commit-descending, which
    # is also the no-JS fallback order.
    # NB the sort key must be a scriptblock: the rows are hashtables, and
    # `Sort-Object $cat` on those ignores the named property entirely (it
    # sorts by the dictionary's default ordering), which silently made every
    # category return the same top 10.
    $seen = @{}
    $top = @()
    foreach ($cat in 'cpu_pct', 'ram_mb', 'commit_mb', 'io_bps') {
        foreach ($p in @($all | Sort-Object -Property { $_[$cat] } -Descending | Select-Object -First 10)) {
            if ($p -and -not $seen.ContainsKey($p.pid)) {
                $seen[$p.pid] = $true
                $top += $p
            }
        }
    }
    $out.top = @($top | Sort-Object -Property { $_['commit_mb'] } -Descending)
    $out.ok = $true
}
catch {
    $out.error = $_.Exception.Message
}

# ConvertTo-Json -Compress: one line, no BOM, no trailing newline noise.
# Depth 5 covers the disks[]/nets[]/top[] arrays of objects.
$out | ConvertTo-Json -Compress -Depth 5
