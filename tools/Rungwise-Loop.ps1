<#
.SYNOPSIS
  Starts the VM's Claude Code loop again when it ended, with an off switch (off by default).

    .\tools\Rungwise-Loop.ps1 -Do install      the owner, once: a check every 5 minutes,  and two shortcuts on the desktop
    .\tools\Rungwise-Loop.ps1 -Do uninstall    takes both away (the log stays)
    .\tools\Rungwise-Loop.ps1 -Do on | off     what the shortcuts do; ON also checks at once and says what came of it
    .\tools\Rungwise-Loop.ps1 -Do check -DryRun    only says what a check would do now, and why; changes nothing

  A check starts Claude Code only when all of these hold: the switch is ON; no Claude Code session is open for the checkout;
  the last start was over an hour ago; a usage limit has reset; when the loop stopped by itself, docs/BACKLOG.md has a newer
  commit on origin/main; the checkout is on 'main'. What it cannot find out counts as "do not start". Three starts in a row
  that end within 5 minutes switch it OFF.

  After a usage limit the window stays open, so a check may close one session and start a new one (the owner's decision,
  2026-12-22), only when all of these hold: this script opened that session itself (it runs in the window noted in starts.json,
  both told by process id and start time); Claude Code lists it as idle, for at least 10 minutes; its transcript ends at a usage
  limit whose reset time could be read and has passed; it is the only session open for the checkout. It looks again right before
  closing. A session the owner started is never closed, nor any other program. OFF closes nothing.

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
    [string]$ClaudeExe = 'claude',
    [string]$StartedAt,                            # run: which entry of starts.json it is
    [string]$BacklogChanged,                       # instead of asking git: when docs/BACKLOG.md last changed on origin/main
    [datetime]$Now = (Get-Date)
)
$ErrorActionPreference = 'Stop'
$TaskName = 'Rungwise loop'
$CheckMinutes = 5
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
        $began = try { "$($process.StartTime.ToFileTimeUtc())" } catch { $null }
        $cwd = "$($s.cwd)".Replace('/', '\').TrimEnd('\')
        if ($cwd -ne $root -and -not $cwd.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { continue }
        $since = if ($s.statusUpdatedAt) { [DateTimeOffset]::FromUnixTimeMilliseconds([long]$s.statusUpdatedAt).LocalDateTime } else { $null }
        $found += [pscustomobject]@{ Id = [int]$s.pid; Status = "$($s.status)"; Since = $since; Began = $began; Same = ($began -and $began -eq "$($s.procStart)"); Session = "$($s.sessionId)" }
    }
    foreach ($p in Get-Process claude -ErrorAction SilentlyContinue) {
        if ($listed[$p.Id]) { continue }
        $path = try { $p.Path } catch { $null }
        if ($path -like '*\WindowsApps\*' -or $path -like '*\AnthropicClaude\*') { continue }                     # Claude Desktop
        $found += [pscustomobject]@{ Id = $p.Id; Status = 'not in the list of sessions'; Since = $null }
    }
    return $found
}

# How a session ended, from the end of its transcript: at a usage limit, stopped by itself, or neither. Without an id, the last one.
function Get-LastEnd([string]$session) {
    $folder = Join-Path (Join-Path $ClaudeHome 'projects') ($Repo.TrimEnd('\') -replace '[^A-Za-z0-9]', '-')
    $last = Get-ChildItem $folder -Filter $(if ($session) { "$session.jsonl" } else { '*.jsonl' }) -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
    $end = [pscustomobject]@{ Written = $null; LimitAt = $null; LimitText = $null; StoppedAt = $null; AtLimit = $false }
    if (-not $last) { return $end }
    $end.Written = $last.LastWriteTime
    $stream = [IO.File]::Open($last.FullName, 'Open', 'Read', 'ReadWrite, Delete')
    try {
        $take = [Math]::Min($stream.Length, 4MB)
        $null = $stream.Seek(-$take, 'End')
        $text = (New-Object IO.StreamReader($stream, [Text.Encoding]::UTF8)).ReadToEnd()
    } finally { $stream.Dispose() }
    foreach ($line in $text.Split("`n")) {
        if ($line -like '*"type":"user"*') { $end.AtLimit = $false }                                            # someone went on after the limit
        if ($line -notlike '*"type":"assistant"*') { continue }
        try { $entry = $line | ConvertFrom-Json } catch { continue }                                              # the first line is cut
        if ($entry.type -ne 'assistant') { continue }
        $at = ([datetime]$entry.timestamp).ToLocalTime()
        $end.AtLimit = [bool]($entry.isApiErrorMessage -and $entry.error -eq 'rate_limit')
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
# The time is read as this PC's. A text it cannot read: 5 hours after the limit, or nothing with -Known.
function Get-LimitReset([datetime]$hit, [string]$text, [switch]$Known) {
    $m = [regex]::Match($text, 'resets\s+(?:at\s+)?(?:(?<month>[A-Z][a-z]{2})[a-z]*\s+(?<day>\d{1,2}),?\s+(?:at\s+)?)?(?<hour>\d{1,2})(?::(?<minute>\d{2}))?\s*(?<half>am|pm)', 'IgnoreCase')
    if (-not $m.Success) { if ($Known) { return $null }; return $hit.AddHours(5) }
    $hour = [int]$m.Groups['hour'].Value % 12
    if ($m.Groups['half'].Value -eq 'pm') { $hour += 12 }
    $minute = if ($m.Groups['minute'].Success) { [int]$m.Groups['minute'].Value } else { 0 }
    if ($m.Groups['month'].Success) {
        $month = [array]::IndexOf(@('jan', 'feb', 'mar', 'apr', 'may', 'jun', 'jul', 'aug', 'sep', 'oct', 'nov', 'dec'), $m.Groups['month'].Value.ToLowerInvariant()) + 1
        if ($month -eq 0) { if ($Known) { return $null }; return $hit.AddHours(5) }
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

# Does this session run in a window that this script opened and noted? The window is told by its process id and start time; the
# session by its parent, which must have started before it.
function Test-OwnSession($session) {
    if (-not $session.Same) { return $false }                                                                     # another program has that id now
    $mine = @(Get-Starts | Where-Object { $_.window -and $_.windowBegan })
    $id = $session.Id
    foreach ($step in 1..3) {
        $process = Get-CimInstance Win32_Process -Filter "ProcessId=$id" -ErrorAction SilentlyContinue
        $parent = if ($process) { Get-Process -Id $process.ParentProcessId -ErrorAction SilentlyContinue } else { $null }
        if (-not $parent) { return $false }
        if (-not $parent.StartTime) { return $false }                                                             # Windows does not say when it started: not a window of ours
        $began = "$($parent.StartTime.ToFileTimeUtc())"
        if ([long]$began -gt [long]$session.Began) { return $false }                                              # the parent ended, its id was used again
        $entry = $mine | Where-Object { [int]$_.window -eq $parent.Id -and "$($_.windowBegan)" -eq $began } | Select-Object -Last 1
        if ($entry) { return $entry }
        $id = $parent.Id
    }
    return $false
}

# May this check close the open session? Why not, or $null and the session with how it ended.
function Get-Closable($open) {
    function Not([string]$why) { [pscustomobject]@{ Session = $null; End = $null; Entry = $null; Why = $why } }
    if ($open.Count -ne 1) { return Not "$($open.Count) sessions are open" }
    $s = $open[0]
    if ($s.Status -ne 'idle' -or -not $s.Since) { return Not 'it is not idle' }
    if (($Now - $s.Since).TotalMinutes -lt 10) { return Not "idle for only $([int]($Now - $s.Since).TotalMinutes) minutes (at least 10)" }
    $entry = Test-OwnSession $s
    if (-not $entry) { return Not 'not opened by this script, so it is never closed' }
    if (-not $s.Session) { return Not 'its transcript is not known' }
    $end = Get-LastEnd $s.Session
    if (-not $end.LimitAt -or -not $end.AtLimit) { return Not 'its transcript does not end at a usage limit' }
    $reset = Get-LimitReset $end.LimitAt $end.LimitText -Known
    if (-not $reset) { return Not 'when the usage limit resets cannot be read' }
    if ($Now -lt $reset.AddMinutes(2)) { return Not "the usage limit resets at $($reset.ToString('yyyy-MM-dd HH:mm'))" }
    if ($end.LimitAt -le [datetime]$entry.started) { return Not 'the usage limit is older than the session' }
    return [pscustomobject]@{ Session = $s; End = $end; Entry = $entry; Why = $null }
}

# Ends that one session. Its window closes by itself then: nothing else runs in it.
function Close-Session($closable) {
    $s = $closable.Session
    $process = Get-Process -Id $s.Id
    if ("$($process.StartTime.ToFileTimeUtc())" -ne $s.Began) { throw "process $($s.Id) is another program now; nothing was closed" }
    Stop-Process -InputObject $process -Force
    $window = Get-Process -Id $closable.Entry.window -ErrorAction SilentlyContinue
    if ($window -and "$($window.StartTime.ToFileTimeUtc())" -eq "$($closable.Entry.windowBegan)" -and -not $window.WaitForExit(20000)) { Stop-Process -InputObject $window -Force }
}

# The decision, and why. Nothing is started or written here.
function Get-Decision {
    function No([string]$why, [switch]$Off) { [pscustomobject]@{ Start = $false; SwitchOff = [bool]$Off; Close = $null; Why = $why } }
    $switch = Get-Switch
    if (-not $switch) { return No "the switch is OFF (no switch file, or it cannot be read)" }
    if ($switch.switch -ne 'on') { return No ("the switch is OFF" + $(if ($switch.why) { " ($($switch.why))" })) }

    $open = @(Get-OpenSessions)
    $end = Get-LastEnd
    $close = $null
    if ($open.Count -gt 0) {
        $close = Get-Closable $open
        if ($close.Session) { $end = $close.End }
    }
    if ($open.Count -gt 0 -and -not $close.Session) {
        $s = $open[0]
        if ($s.Status -eq 'busy' -or -not $s.Since) { return No "a Claude Code session is open (process $($s.Id), $($s.Status))" }
        $why = if ($end.LimitAt) { ", after a usage limit" } elseif ($end.StoppedAt) { ", its loop stopped" } else { "" }
        return No "a Claude Code session is open (process $($s.Id), $($s.Status) since $($s.Since.ToString('yyyy-MM-dd HH:mm'))$why): $($close.Why). Close its window if the loop should start again"
    }

    $starts = @(Get-Starts)
    if ($starts.Count -gt 0) {
        $since = $Now - [datetime]$starts[-1].started
        # a limit hit after that start explains why it is over so soon
        if ($since.TotalMinutes -lt 60 -and -not ($close -and $close.Session)) { return No "the last start was $([int]$since.TotalMinutes) minutes ago (at least 60 between two)" }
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
        return [pscustomobject]@{ Start = $true; SwitchOff = $false; Close = $null; Why = "the loop had stopped, and docs/BACKLOG.md changed since ($($changed.ToString('yyyy-MM-dd HH:mm')))" }
    }
    $why = if ($end.LimitAt) { 'the usage limit has reset' } else { 'no session is open' }
    if ($close -and $close.Session) { $why += ", and the session this script opened at $(([datetime]$close.Entry.started).ToString('yyyy-MM-dd HH:mm')) (process $($close.Session.Id)) is idle since $($close.Session.Since.ToString('HH:mm')): it is closed first" }
    return [pscustomobject]@{ Start = $true; SwitchOff = $false; Close = $(if ($close) { $close.Session }); Why = $why }
}

function Wait-ForReader { if ([Environment]::UserInteractive -and -not $DryRun) { Write-Host ''; Write-Host 'This window closes in 20 seconds.'; Start-Sleep 20 } }

switch ($Do) {
    'check' {
        try { $decision = Get-Decision } catch { $decision = [pscustomobject]@{ Start = $false; SwitchOff = $false; Close = $null; Why = "$($_.Exception.Message) (line $($_.InvocationInfo.ScriptLineNumber) of the script)" } }
        $line = $(if ($decision.Start) { 'START: ' } else { 'no start: ' }) + $decision.Why
        if ($DryRun) { "$line"; return }
        Write-Log $line
        if ($decision.SwitchOff) { Set-Switch 'off' 'switched itself off: 3 starts in a row ended within 5 minutes' }
        if (-not $decision.Start) { return }
        if ($decision.Close) {
            try {
                $again = Get-Closable @(Get-OpenSessions)                                                         # once more, right before
                if (-not $again.Session -or $again.Session.Id -ne $decision.Close.Id -or $again.Session.Began -ne $decision.Close.Began -or (Get-Switch).switch -ne 'on') { Write-Log "not closed after all: $($again.Why)"; return }
                Close-Session $again
                Write-Log "closed the session (process $($again.Session.Id)) and its window: idle since $($again.Session.Since.ToString('yyyy-MM-dd HH:mm')) at a usage limit that has reset"
                if (@(Get-OpenSessions).Count -gt 0) { Write-Log 'not started: a session is still open'; return }
            } catch { Write-Log "could not close the session: $($_.Exception.Message); nothing started"; return }
        }
        # noted before it starts: a start that fails counts too
        $starts = @(Get-Starts) + [pscustomobject]@{ started = $Now.ToString('s'); ended = $null; window = $null; windowBegan = $null }
        Write-Json $StartsFile @($starts | Select-Object -Last 20)
        try { Start-Process powershell.exe -WorkingDirectory $Repo -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Do run -Repo `"$Repo`" -State `"$State`" -ClaudeExe `"$ClaudeExe`" -StartedAt $($Now.ToString('s'))" }
        catch { Write-Log "the window could not be opened: $($_.Exception.Message)" }
    }
    'run' {       # in the window the check opens
        if ($DryRun) { "claude --dangerously-skip-permissions --remote-control `"Rungwise loop`" `"$LoopLine`""; return }
        # this window, so that a later check knows the session in it as its own
        function Set-Entry([scriptblock]$change) {
            $starts = @(Get-Starts)
            $entry = $starts | Where-Object { $_.started -eq $StartedAt } | Select-Object -Last 1
            if ($entry) { & $change $entry; Write-Json $StartsFile $starts }
        }
        Set-Entry { param($e) $e.window = $PID; $e.windowBegan = "$((Get-Process -Id $PID).StartTime.ToFileTimeUtc())" }
        try {
            Set-Location $Repo
            & $ClaudeExe --dangerously-skip-permissions --remote-control 'Rungwise loop' $LoopLine
        } finally {
            Set-Entry { param($e) $e.ended = (Get-Date).ToString('s') }
        }
    }
    'on' {
        Set-Switch 'on' ''
        Write-Log 'switched ON'
        Write-Host "Rungwise loop: ON. A check every $CheckMinutes minutes starts Claude Code when no session is open and there is work."
        if (-not (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue)) { Write-Host 'But the check is not installed: run  tools\Rungwise-Loop.ps1 -Do install' }
        else {
            # through the task, not from here: it is never elevated, even when this window is
            try {
                $before = @(Get-Content $LogFile).Count
                Start-ScheduledTask -TaskName $TaskName
                Write-Host 'Checking now ...'
                $new = $null
                foreach ($second in 1..30) {
                    Start-Sleep 1
                    $new = Get-Content $LogFile | Select-Object -Skip $before | Where-Object { $_ -match '  (no start|START): ' } | Select-Object -First 1
                    if ($new) { break }
                }
                if ($new) { Write-Host ($new -replace '^.{16}  ', '') } else { Write-Host 'No answer after 30 seconds; the next check comes by itself.' }
            } catch { Write-Host "It could not check at once ($($_.Exception.Message)); the next check comes by itself." }
        }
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
        if ($DryRun) { "Would copy this script to $copy, register the task '$TaskName' (every $CheckMinutes minutes: powershell.exe -WindowStyle Hidden $call check), and put two shortcuts on the desktop."; return }
        if (-not (Get-Switch)) { Set-Switch 'off' 'off until you switch it on' }
        Copy-Item $PSCommandPath $copy -Force
        $action = New-ScheduledTaskAction -Execute powershell.exe -Argument "-WindowStyle Hidden $call check"
        $trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes $CheckMinutes)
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
