<#
.SYNOPSIS
  Starts the VM's Claude Code loop again when it ended, with an off switch (off by default).

    .\tools\Rungwise-Loop.ps1 -Do install      the owner, once: a check every 15 minutes, and two shortcuts on the desktop
    .\tools\Rungwise-Loop.ps1 -Do uninstall    takes both away (the log stays)
    .\tools\Rungwise-Loop.ps1 -Do on | off     what the shortcuts do
    .\tools\Rungwise-Loop.ps1 -Do check -DryRun    only says what a check would do now, and why; changes nothing

  A check starts Claude Code only when all of these hold: the switch is ON; no Claude Code session is open for the checkout;
  the last start was over an hour ago; a usage limit has reset; when the loop stopped by itself, docs/BACKLOG.md has a newer
  commit on origin/main; the checkout is on 'main'. What it cannot find out counts as "do not start". Three starts in a row
  that end within 5 minutes switch it OFF. It never ends a session.

  The session it starts has the permission mode the owner uses on this VM (--dangerously-skip-permissions: nothing is asked)
  and Remote Control. Install copies this file to the state folder, so the version the owner read is the one that runs; after
  a change here, read it and install again.

  Files, all in %LOCALAPPDATA%\RungwiseLoop: switch.json (no file, or one that cannot be read, is OFF), starts.json, log.txt.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('check', 'on', 'off', 'install', 'uninstall', 'run')][string]$Do,
    [switch]$DryRun,
    [string]$Repo = 'C:\dev\Rungwise',
    # for trying the check on made-up files
    [string]$State = (Join-Path $env:LOCALAPPDATA 'RungwiseLoop'),
    [string]$ClaudeHome = (Join-Path $env:USERPROFILE '.claude'),
    [string]$BacklogChanged,                       # instead of asking git: when docs/BACKLOG.md last changed on origin/main
    [datetime]$Now = (Get-Date)
)
$ErrorActionPreference = 'Stop'
$TaskName = 'Rungwise loop'
$LoopLine = '/loop Work through docs/BACKLOG.md following the rules in docs/DEVELOPMENT.md'
$SwitchFile = Join-Path $State 'switch.json'
$StartsFile = Join-Path $State 'starts.json'
$LogFile = Join-Path $State 'log.txt'

function Write-Json($path, $value) {
    if (-not (Test-Path $State)) { New-Item -ItemType Directory $State | Out-Null }
    $temp = "$path.new"
    [IO.File]::WriteAllText($temp, (ConvertTo-Json -InputObject $value -Depth 5))
    Move-Item $temp $path -Force
}

function Get-Switch {
    try { $s = Get-Content $SwitchFile -Raw -ErrorAction Stop | ConvertFrom-Json } catch { return $null }
    if ($s -and $s.switch -is [string]) { return $s }
    return $null
}

function Set-Switch([string]$to, [string]$why) { Write-Json $SwitchFile ([ordered]@{ switch = $to; since = $Now.ToString('s'); why = $why }) }

function Get-Starts {
    if (-not (Test-Path $StartsFile)) { return @() }
    # written by this script only; one that cannot be read must not look like "never started"
    try { $parsed = Get-Content $StartsFile -Raw | ConvertFrom-Json } catch { throw "the list of earlier starts ($StartsFile) cannot be read; delete it to go on" }
    return @($parsed | ForEach-Object { $_ })
}

function Write-Log([string]$line) {
    if (-not (Test-Path $State)) { New-Item -ItemType Directory $State | Out-Null }
    if ((Test-Path $LogFile) -and (Get-Item $LogFile).Length -gt 1MB) { Move-Item $LogFile "$LogFile.old" -Force }
    [IO.File]::AppendAllText($LogFile, $Now.ToString('yyyy-MM-dd HH:mm') + '  ' + $line + "`r`n")
}

# Claude Code sessions open for the checkout. A Claude Code that is not in Claude's own list counts too: its folder is not known.
function Get-OpenSessions {
    $root = $Repo.TrimEnd('\')
    $listed = @{}
    $found = @()
    foreach ($file in Get-ChildItem (Join-Path $ClaudeHome 'sessions') -Filter *.json -ErrorAction SilentlyContinue) {
        try { $s = Get-Content $file.FullName -Raw | ConvertFrom-Json } catch { $found += [pscustomobject]@{ Id = $file.BaseName; Status = 'unknown'; Since = $null }; continue }
        $process = Get-Process -Id $s.pid -ErrorAction SilentlyContinue
        if (-not $process -or $process.ProcessName -notin 'claude', 'node') { continue }                        # left over from an ended session
        $listed[[int]$s.pid] = $true
        $cwd = "$($s.cwd)".Replace('/', '\').TrimEnd('\')
        if ($cwd -ne $root -and -not $cwd.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { continue }
        $since = if ($s.statusUpdatedAt) { [DateTimeOffset]::FromUnixTimeMilliseconds([long]$s.statusUpdatedAt).LocalDateTime } else { $null }
        $found += [pscustomobject]@{ Id = $s.pid; Status = "$($s.status)"; Since = $since }
    }
    foreach ($p in Get-Process claude -ErrorAction SilentlyContinue) {
        if ($listed[$p.Id]) { continue }
        $path = try { $p.Path } catch { $null }
        if ($path -like '*\WindowsApps\*' -or $path -like '*\AnthropicClaude\*') { continue }                     # Claude Desktop
        $found += [pscustomobject]@{ Id = $p.Id; Status = 'not in the list of sessions'; Since = $null }
    }
    return $found
}

# How the last session ended, from the end of its transcript: at a usage limit, stopped by itself, or neither.
function Get-LastEnd {
    $folder = Join-Path (Join-Path $ClaudeHome 'projects') ($Repo.TrimEnd('\') -replace '[^A-Za-z0-9]', '-')
    $last = Get-ChildItem $folder -Filter *.jsonl -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
    $end = [pscustomobject]@{ Written = $null; LimitAt = $null; LimitText = $null; StoppedAt = $null }
    if (-not $last) { return $end }
    $end.Written = $last.LastWriteTime
    $stream = [IO.File]::Open($last.FullName, 'Open', 'Read', 'ReadWrite, Delete')
    try {
        $take = [Math]::Min($stream.Length, 4MB)
        $null = $stream.Seek(-$take, 'End')
        $text = (New-Object IO.StreamReader($stream, [Text.Encoding]::UTF8)).ReadToEnd()
    } finally { $stream.Dispose() }
    foreach ($line in $text.Split("`n")) {
        if ($line -notlike '*"type":"assistant"*') { continue }
        try { $entry = $line | ConvertFrom-Json } catch { continue }                                              # the first line is cut
        if ($entry.type -ne 'assistant') { continue }
        $at = ([datetime]$entry.timestamp).ToLocalTime()
        if ($entry.isApiErrorMessage) {
            if ($entry.error -eq 'rate_limit') { $end.LimitAt = $at; $end.LimitText = "$(@($entry.message.content)[0].text)" }
            continue
        }
        $end.LimitAt = $null                                                                                       # it went on after the limit
        foreach ($part in @($entry.message.content)) {
            if ($part.type -eq 'tool_use' -and $part.name -eq 'ScheduleWakeup') { $end.StoppedAt = if ($part.input.stop) { $at } else { $null } }
        }
    }
    return $end
}

# "... resets 1pm (Europe/Lisbon)", "... resets 3:30pm", "... resets Dec 25, 1pm": the first such time after the limit was hit.
# The time is read as this PC's. A text it cannot read: 5 hours after the limit.
function Get-LimitReset([datetime]$hit, [string]$text) {
    $m = [regex]::Match($text, 'resets\s+(?:at\s+)?(?:(?<month>[A-Z][a-z]{2})[a-z]*\s+(?<day>\d{1,2}),?\s+(?:at\s+)?)?(?<hour>\d{1,2})(?::(?<minute>\d{2}))?\s*(?<half>am|pm)', 'IgnoreCase')
    if (-not $m.Success) { return $hit.AddHours(5) }
    $hour = [int]$m.Groups['hour'].Value % 12
    if ($m.Groups['half'].Value -eq 'pm') { $hour += 12 }
    $minute = if ($m.Groups['minute'].Success) { [int]$m.Groups['minute'].Value } else { 0 }
    if ($m.Groups['month'].Success) {
        $month = [array]::IndexOf(@('jan', 'feb', 'mar', 'apr', 'may', 'jun', 'jul', 'aug', 'sep', 'oct', 'nov', 'dec'), $m.Groups['month'].Value.ToLowerInvariant()) + 1
        if ($month -eq 0) { return $hit.AddHours(5) }
        $reset = Get-Date -Year $hit.Year -Month $month -Day ([int]$m.Groups['day'].Value) -Hour $hour -Minute $minute -Second 0
        if ($reset -lt $hit.AddDays(-1)) { $reset = $reset.AddYears(1) }
        return $reset
    }
    $reset = $hit.Date.AddHours($hour).AddMinutes($minute)
    if ($reset -le $hit) { $reset = $reset.AddDays(1) }
    return $reset
}

function Get-BacklogChange {
    if ($BacklogChanged) { return [datetime]$BacklogChanged }
    git -C $Repo fetch --quiet origin main | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'git could not fetch origin/main (no network?), so it is not known whether the backlog changed' }
    $when = git -C $Repo log -1 --format=%cI origin/main -- docs/BACKLOG.md
    if ($LASTEXITCODE -ne 0 -or -not $when) { throw 'git does not say when docs/BACKLOG.md last changed' }
    return ([DateTimeOffset]::Parse($when, [Globalization.CultureInfo]::InvariantCulture)).LocalDateTime
}

# The decision, and why. Nothing is started or written here.
function Get-Decision {
    function No([string]$why, [switch]$Off) { [pscustomobject]@{ Start = $false; SwitchOff = [bool]$Off; Why = $why } }
    $switch = Get-Switch
    if (-not $switch) { return No "the switch is OFF (no switch file, or it cannot be read)" }
    if ($switch.switch -ne 'on') { return No ("the switch is OFF" + $(if ($switch.why) { " ($($switch.why))" })) }

    $open = @(Get-OpenSessions)
    $end = Get-LastEnd
    if ($open.Count -gt 0) {
        $s = $open[0]
        if ($s.Status -eq 'busy' -or -not $s.Since) { return No "a Claude Code session is open (process $($s.Id), $($s.Status))" }
        $why = if ($end.LimitAt) { ", after a usage limit" } elseif ($end.StoppedAt) { ", its loop stopped" } else { "" }
        return No "a Claude Code session is open (process $($s.Id), $($s.Status) since $($s.Since.ToString('yyyy-MM-dd HH:mm'))$why): close its window if the loop should start again"
    }

    $starts = @(Get-Starts)
    if ($starts.Count -gt 0) {
        $since = $Now - [datetime]$starts[-1].started
        if ($since.TotalMinutes -lt 60) { return No "the last start was $([int]$since.TotalMinutes) minutes ago (at least 60 between two)" }
        # only those since the switch was last set to ON
        $recent = @($starts | Where-Object { [datetime]$_.started -ge [datetime]$switch.since } | Select-Object -Last 3)
        $short = @($recent | Where-Object { $_.ended -and ([datetime]$_.ended - [datetime]$_.started).TotalMinutes -lt 5 })
        if ($recent.Count -eq 3 -and $short.Count -eq 3) { return No "the last 3 starts each ended within 5 minutes: something is wrong, so the switch goes OFF" -Off }
    }

    if ($end.LimitAt) {
        $reset = Get-LimitReset $end.LimitAt $end.LimitText
        if ($Now -lt $reset.AddMinutes(2)) { return No "usage limit reached at $($end.LimitAt.ToString('yyyy-MM-dd HH:mm')); it resets at $($reset.ToString('yyyy-MM-dd HH:mm'))" }
    }

    $branch = git -C $Repo branch --show-current
    if ($LASTEXITCODE -ne 0 -or $branch -ne 'main') { return No "the checkout is not on 'main' (it is on '$branch')" }

    if ($end.StoppedAt -and -not $end.LimitAt) {
        $changed = Get-BacklogChange
        if ($changed -le $end.StoppedAt) { return No "the loop stopped at $($end.StoppedAt.ToString('yyyy-MM-dd HH:mm')) and docs/BACKLOG.md has no newer commit on origin/main" }
        return [pscustomobject]@{ Start = $true; SwitchOff = $false; Why = "the loop had stopped, and docs/BACKLOG.md changed since ($($changed.ToString('yyyy-MM-dd HH:mm')))" }
    }
    $why = if ($end.LimitAt) { 'the usage limit has reset' } else { 'no session is open' }
    return [pscustomobject]@{ Start = $true; SwitchOff = $false; Why = $why }
}

function Wait-ForReader { if ([Environment]::UserInteractive -and -not $DryRun) { Write-Host ''; Write-Host 'This window closes in 20 seconds.'; Start-Sleep 20 } }

switch ($Do) {
    'check' {
        try { $decision = Get-Decision } catch { $decision = [pscustomobject]@{ Start = $false; SwitchOff = $false; Why = $_.Exception.Message } }
        $line = $(if ($decision.Start) { 'START: ' } else { 'no start: ' }) + $decision.Why
        if ($DryRun) { "$line"; return }
        Write-Log $line
        if ($decision.SwitchOff) { Set-Switch 'off' 'switched itself off: 3 starts in a row ended within 5 minutes' }
        if (-not $decision.Start) { return }
        # noted before it starts: a start that fails counts too
        $starts = @(Get-Starts) + [pscustomobject]@{ started = $Now.ToString('s'); ended = $null }
        Write-Json $StartsFile @($starts | Select-Object -Last 20)
        try { Start-Process powershell.exe -WorkingDirectory $Repo -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Do run -Repo `"$Repo`" -State `"$State`"" }
        catch { Write-Log "the window could not be opened: $($_.Exception.Message)" }
    }
    'run' {       # in the window the check opens
        if ($DryRun) { "claude --dangerously-skip-permissions --remote-control `"Rungwise loop`" `"$LoopLine`""; return }
        try {
            Set-Location $Repo
            & claude --dangerously-skip-permissions --remote-control 'Rungwise loop' $LoopLine
        } finally {
            $starts = @(Get-Starts)
            if ($starts.Count -gt 0) { $starts[-1].ended = (Get-Date).ToString('s'); Write-Json $StartsFile $starts }
        }
    }
    'on' {
        Set-Switch 'on' ''
        Write-Log 'switched ON'
        Write-Host 'Rungwise loop: ON. A check every 15 minutes starts Claude Code when no session is open and there is work.'
        if (-not (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue)) { Write-Host 'But the check is not installed: run  tools\Rungwise-Loop.ps1 -Do install' }
        Write-Host "What it did and why: $LogFile"
        Wait-ForReader
    }
    'off' {
        Set-Switch 'off' 'switched off by hand'
        Write-Log 'switched OFF'
        Write-Host 'Rungwise loop: OFF. No new session will be started.'
        $open = @(Get-OpenSessions)
        if ($open.Count -eq 0) { Write-Host 'No Claude Code session is open for Rungwise.' }
        else {
            Write-Host "A Claude Code session is still open (process $($open[0].Id), $($open[0].Status)); this did not end it."
            Write-Host 'To stop it: go to its window, press Esc, then type  stop  and Enter; or close the window.'
        }
        Wait-ForReader
    }
    'install' {
        $copy = Join-Path $State 'Rungwise-Loop.ps1'
        $call = "-NoProfile -ExecutionPolicy Bypass -File `"$copy`" -Repo `"$Repo`" -Do"
        if ($DryRun) { "Would copy this script to $copy, register the task '$TaskName' (every 15 minutes: powershell.exe -WindowStyle Hidden $call check), and put two shortcuts on the desktop."; return }
        if (-not (Get-Switch)) { Set-Switch 'off' 'off until you switch it on' }
        Copy-Item $PSCommandPath $copy -Force
        $action = New-ScheduledTaskAction -Execute powershell.exe -Argument "-WindowStyle Hidden $call check"
        $trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 15)
        $user = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
        $settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 5) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
        Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $user -Settings $settings -Force `
            -Description 'Starts the Rungwise Claude Code loop again when it ended. Off switch: the shortcut "Rungwise loop OFF".' | Out-Null
        $shell = New-Object -ComObject WScript.Shell
        foreach ($to in 'on', 'off') {
            $link = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) "Rungwise loop $($to.ToUpper()).lnk"))
            $link.TargetPath = 'powershell.exe'; $link.Arguments = "$call $to"; $link.Save()
        }
        Write-Host "Installed. The switch is $((Get-Switch).switch.ToUpper()). Two shortcuts are on the desktop: Rungwise loop ON and Rungwise loop OFF."
        Write-Host 'While it is ON, Claude Code starts by itself in this checkout and works without asking (--dangerously-skip-permissions).'
    }
    'uninstall' {
        if ($DryRun) { "Would remove the task '$TaskName', both shortcuts and the copy of the script, and set the switch to OFF."; return }
        Set-Switch 'off' 'uninstalled'
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
        foreach ($to in 'ON', 'OFF') { Remove-Item (Join-Path ([Environment]::GetFolderPath('Desktop')) "Rungwise loop $to.lnk") -ErrorAction SilentlyContinue }
        Remove-Item (Join-Path $State 'Rungwise-Loop.ps1') -ErrorAction SilentlyContinue
        Write-Host "Uninstalled. An open Claude Code session goes on. The log stays: $LogFile"
    }
}
