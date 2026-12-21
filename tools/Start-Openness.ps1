<#
.SYNOPSIS
    The only way the session starts a bridge build, a probe or any other program that may use Openness (the owner,
    2026-12-21): it starts the program only when TIA Portal will not open its "Openness access" window for it.

.DESCRIPTION
    On 2026-12-21 at 05:30 a test build that was not on TIA Portal's allowed list was started without the announcement the
    rules ask for, and an "Openness access" window opened unannounced. This script makes that impossible to forget:

    1. It computes the exe's SHA-256 and reads TIA Portal's allowed lists, read only:
           V20 and older:  HKLM\SOFTWARE\Siemens\Automation\Openness\<version>\Whitelist\<exe name>\Entry...
           V21:            HKLM\SOFTWARE\Siemens\Automation\Openness\AllowList\<exe name>\Entry...
       An entry whose Path is this exe and whose FileHash is this file's hash: allowed, the program starts.
    2. Otherwise it starts the program only if the pushed backlog (origin/main:docs/BACKLOG.md, so the owner can see it)
       holds, under "## Needs the owner", an announcement whose time window covers now and lasts at most an hour:
           - **Do not answer an Openness prompt on the VM, 2026-12-21 09:30 to 09:45 UTC** (...)
       The times are UTC (the reviewer reads them so; Lisbon is an hour ahead from the end of March); the same form without
       ' UTC' is still read, as UTC.
       Then it writes a line under "Openness allow-list log" in docs/BACKLOG.md, and starts it.
    3. Otherwise it refuses, and nothing starts.

    One exception, because these never attach to TIA Portal (only an attach makes TIA Portal ask; TiaSession is the only
    code that calls Attach): TiaMcpBridge.exe with --check or --build-mcpb <file>, which Build-Review.ps1 runs on the
    review build in its temp folder. Nothing else is exempt.

    It never writes to the registry: tools\Allow-Openness.ps1 stays the only way to add an entry, and logs each one.

.PARAMETER Exe
    The program to start.
.PARAMETER Arguments
    Its command line arguments, as one string.
.PARAMETER Redirect
    Start it with stdin, stdout and stderr redirected (an MCP client such as Call-Bridge.ps1) and return the Process.
    Without it the program starts in the normal way and the Process is returned too.
.PARAMETER Check
    Only decide: return nothing when it may start, throw when not. Starts nothing.
.EXAMPLE
    .\tools\Start-Openness.ps1 dist\TiaMcpBridge\TiaMcpBridge.exe -Check
.EXAMPLE
    $p = .\tools\Start-Openness.ps1 dist\TiaMcpBridge\TiaMcpBridge.exe -Arguments '--tia-version V20' -Redirect
#>
param(
    [Parameter(Mandatory = $true, Position = 0)][string]$Exe,
    [string]$Arguments = '',
    [switch]$Redirect,
    [switch]$Check
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$dot = [char]0x00B7   # this file stays ASCII: Windows PowerShell reads a script without BOM as ANSI
$lists = 'HKLM:\SOFTWARE\Siemens\Automation\Openness'

if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) { throw "Refused: $Exe is not a file." }
$file = Get-Item -LiteralPath (Resolve-Path -LiteralPath $Exe).ProviderPath
$path = $file.FullName

function Get-FileHashBase64([string]$p) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($p)
    try { [Convert]::ToBase64String($sha.ComputeHash($stream)) } finally { $stream.Dispose() }
}

# 1. on TIA Portal's lists with this file's hash (read only)
function Test-OnTheList([string]$p, [string]$hash) {
    $keys = @("$lists\AllowList\$(Split-Path $p -Leaf)")
    $keys += @(Get-ChildItem $lists -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match '^\d+\.\d+$' } |
               ForEach-Object { "$lists\$($_.PSChildName)\Whitelist\$(Split-Path $p -Leaf)" })
    foreach ($key in $keys) {
        foreach ($entry in @(Get-ChildItem $key -ErrorAction SilentlyContinue)) {
            $props = Get-ItemProperty $entry.PSPath
            if ([string]::Equals($props.Path, $p, 'OrdinalIgnoreCase') -and $props.FileHash -ceq $hash) { return $key }
        }
    }
    $null
}

# 2. an announcement under "Needs the owner" in the pushed backlog, covering now, at most an hour long
function Get-PushedBacklog {
    $ErrorActionPreference = 'Continue'
    $text = (& git -C $repo show origin/main:docs/BACKLOG.md 2>$null) -join "`n"
    if ($LASTEXITCODE -ne 0) { return '' }
    $text
}
function Get-Announcement([string]$text, [datetime]$now) {
    $start = $text.IndexOf("`n## Needs the owner")
    if ($start -lt 0) { return $null }
    $end = $text.IndexOf("`n## ", $start + 5)
    $section = if ($end -lt 0) { $text.Substring($start) } else { $text.Substring($start, $end - $start) }
    foreach ($m in [regex]::Matches($section, '(?m)^- \*\*Do not answer an Openness prompt on the VM, (\d{4}-\d{2}-\d{2}) (\d{2}:\d{2}) to (\d{2}:\d{2})(?: UTC)?\*\*')) {
        $culture = [Globalization.CultureInfo]::InvariantCulture
        $from = [datetime]::ParseExact("$($m.Groups[1].Value) $($m.Groups[2].Value)", 'yyyy-MM-dd HH:mm', $culture)
        $to = [datetime]::ParseExact("$($m.Groups[1].Value) $($m.Groups[3].Value)", 'yyyy-MM-dd HH:mm', $culture)
        if ($to -le $from -or ($to - $from).TotalMinutes -gt 60) { continue }
        if ($now -ge $from -and $now -le $to) { return "$($m.Groups[1].Value) $($m.Groups[2].Value) to $($m.Groups[3].Value) UTC" }
    }
    $null
}

# one line under "Openness allow-list log" in docs/BACKLOG.md
function Write-LogLine([string]$line) {
    $backlog = Join-Path $repo 'docs\BACKLOG.md'
    $text = [IO.File]::ReadAllText($backlog)
    $nl = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
    $heading = "## Openness allow-list log"
    $start = $text.IndexOf($heading)
    $end = if ($start -ge 0) { $text.IndexOf("$nl## ", $start + $heading.Length) } else { -1 }
    if ($end -lt 0) { throw "Refused: no '$heading' section in docs\BACKLOG.md to log the start in." }
    $section = $text.Substring($start, $end - $start).TrimEnd() + $nl + $line + $nl
    [IO.File]::WriteAllText($backlog, $text.Substring(0, $start) + $section + $text.Substring($end), (New-Object Text.UTF8Encoding $false))
    Write-Host "Logged in docs\BACKLOG.md: $line"
}

$hash = Get-FileHashBase64 $path
$neverAttaches = $file.Name -ieq 'TiaMcpBridge.exe' -and ($Arguments.Trim() -ceq '--check' -or $Arguments.Trim() -cmatch '^--build-mcpb "[^"]+"$')
$listed = Test-OnTheList $path $hash
if ($neverAttaches) { $why = "it never attaches ($($Arguments.Trim().Split(' ')[0]))" }
elseif ($listed) { $why = "on TIA Portal's list with this file's hash" }
else {
    $window = Get-Announcement (Get-PushedBacklog) ((Get-Date).ToUniversalTime())
    if (-not $window) {
        throw ("Refused, nothing started: $path is not on TIA Portal's allowed list with this file's hash ($($hash.Substring(0, 8))...), " +
               "so TIA Portal would open its 'Openness access' window, and no announcement under 'Needs the owner' in the pushed backlog " +
               "covers now. Allow a build of a pushed commit with tools\Allow-Openness.ps1, or announce a window of at most an hour " +
               "('- **Do not answer an Openness prompt on the VM, yyyy-MM-dd HH:mm to HH:mm UTC** ...'), push it, and start it inside it.")
    }
    $why = "announced: $window"
    if (-not $Check) {
        Write-LogLine ("- $((Get-Date).ToUniversalTime().ToString('yyyy-MM-dd HH:mm')) UTC $dot started **not on the list**, under the announcement $window $dot " +
                       "``$path`` $dot hash $($hash.Substring(0, 8))...")
    }
}
if ($Check) { Write-Verbose "May start: $path ($why)"; return }

Write-Host "Starting $path ($why)"
$start = New-Object Diagnostics.ProcessStartInfo $path, $Arguments
if ($Redirect) {
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true; $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8; $start.StandardErrorEncoding = [Text.Encoding]::UTF8
}
[Diagnostics.Process]::Start($start)
