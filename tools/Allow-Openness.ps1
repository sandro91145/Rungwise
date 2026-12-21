<#
.SYNOPSIS
    Adds or refreshes TIA Portal's Openness allow-list entry for one exe built from this repository, so TIA Portal lets it
    attach without the "Openness access" window. For the test VM (docs/DEVELOPMENT.md, "Openness allow-list").

.DESCRIPTION
    TIA Portal keeps the programs it allowed in the registry, one key per exe name, one "Entry", "Entry (1)", ... per file:
        V20 and older:  HKLM\SOFTWARE\Siemens\Automation\Openness\<version>\Whitelist\<exe name>\Entry
        V21:            HKLM\SOFTWARE\Siemens\Automation\Openness\AllowList\<exe name>\Entry
    with the string values Path (full path), DateModified (the file's UTC write time, yyyy/MM/dd HH:mm:ss.fff) and FileHash
    (SHA-256 of the file, Base64). These are the formats TIA Portal V20 and V21 wrote themselves after "Yes to all".
    An entry with the same Path is refreshed in place; otherwise a new one is added.

    Only exes built from code committed to this repository: the exe's product version must carry the commit it was built
    from (0.14.2+<sha>, which the .NET SDK writes), and that commit must be on origin/main. An exe inside the repository
    (dist, bin, a probe under tools\) is refused while its sources have uncommitted changes. Every entry written gets a line
    under "Openness allow-list log" in docs/BACKLOG.md, for the reviewer.

.PARAMETER Exe
    The exe to allow.
.PARAMETER Version
    TIA Portal versions (20.0, 21.0); default: every version that has a key under Openness.
.PARAMETER RegistryRoot
    For trying the script out (e.g. HKCU:\Software\AllowOpennessTest): write there instead, and log nothing.
.PARAMETER Remove
    Remove instead: every entry whose Path is this exe (also one TIA Portal wrote itself, and also when the file is gone),
    in each version's list; each removal is logged.
.PARAMETER Stale
    With -Remove: only the entries for this path whose FileHash is not the hash of the file there now (all of them when
    the file is gone). They allow nothing any more; the current entry stays.
.PARAMETER Hash
    With -Remove: only the entries for this path with one of these FileHash values (Base64, as in the registry).
.EXAMPLE
    .\tools\Allow-Openness.ps1 dist\TiaMcpBridge\TiaMcpBridge.exe
.EXAMPLE
    .\tools\Allow-Openness.ps1 tools\XrefProbe\bin\Release\net48\XrefProbe.exe -Remove
.EXAMPLE
    .\tools\Allow-Openness.ps1 dist\TiaMcpBridge\TiaMcpBridge.exe -Remove -Stale -WhatIf
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true, Position = 0)][string]$Exe,
    [string[]]$Version,
    [string]$RegistryRoot,
    [switch]$Remove,
    [switch]$Stale,
    [string[]]$Hash
)
if (($Stale -or $Hash) -and -not $Remove) { throw "-Stale and -Hash go with -Remove." }
function Get-FileHashBase64([string]$p) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($p)
    try { [Convert]::ToBase64String($sha.ComputeHash($stream)) } finally { $stream.Dispose() }
}
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$realRoot = 'HKLM:\SOFTWARE\Siemens\Automation\Openness'
$testing = [bool]$RegistryRoot
if (-not $testing) { $RegistryRoot = $realRoot }

# the lists TIA Portal reads, per version: "<key>" = "V20 Whitelist"
function Get-Lists {
    $versions = $Version
    if (-not $versions) {
        $versions = @(Get-ChildItem $RegistryRoot -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match '^\d+\.\d+$' } |
                      ForEach-Object { $_.PSChildName })
        if (-not $versions) { throw "No TIA Portal version under $RegistryRoot; give -Version." }
    }
    $result = [ordered]@{}
    foreach ($v in $versions) {
        if ($v -notmatch '^(\d+)\.\d+$') { throw "Version '$v': write it like 20.0." }
        if ([int]$Matches[1] -ge 21) { $result["$RegistryRoot\AllowList"] = "V$($Matches[1]) AllowList" }
        else { $result["$RegistryRoot\$v\Whitelist"] = "V$($Matches[1]) Whitelist" }
    }
    $result
}

# one line under "Openness allow-list log" in docs/BACKLOG.md
function Write-LogLine([string]$line) {
    $backlog = Join-Path $repo 'docs\BACKLOG.md'
    $text = [IO.File]::ReadAllText($backlog)
    $nl = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
    $heading = "## Openness allow-list log"
    $start = $text.IndexOf($heading)
    $end = if ($start -ge 0) { $text.IndexOf("$nl## ", $start + $heading.Length) } else { -1 }
    if ($end -lt 0) { throw "No '$heading' section in docs\BACKLOG.md; the registry was changed but not logged: log it by hand." }
    $section = $text.Substring($start, $end - $start)
    $section = if ($section.Contains("(none yet)")) { $section.Replace("(none yet)", $line) }
               else { $section.TrimEnd() + $nl + $line + $nl }
    if (-not $section.EndsWith($nl)) { $section += $nl }
    [IO.File]::WriteAllText($backlog, $text.Substring(0, $start) + $section + $text.Substring($end), (New-Object Text.UTF8Encoding $false))
    Write-Host "Logged in docs\BACKLOG.md: $line"
}
$dot = [char]0x00B7   # this file stays ASCII: Windows PowerShell reads a script without BOM as ANSI

# ------------------------------------------------------------------ remove
if ($Remove) {
    $path = [IO.Path]::GetFullPath($Exe)   # the file may be gone already
    $current = if ($Stale -and (Test-Path -LiteralPath $path)) { Get-FileHashBase64 $path } else { $null }
    $lists = Get-Lists
    $removed = @()
    foreach ($list in $lists.Keys) {
        $exeKey = Join-Path $list (Split-Path $path -Leaf)
        foreach ($entry in @(Get-ChildItem $exeKey -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match '^Entry( \(\d+\))?$' })) {
            $props = Get-ItemProperty $entry.PSPath
            if (-not [string]::Equals($props.Path, $path, 'OrdinalIgnoreCase')) { continue }
            if ($Stale -and $current -and $props.FileHash -eq $current) { continue }   # the file there now: still allowed
            if ($Hash -and $Hash -notcontains $props.FileHash) { continue }
            $short = if ($props.FileHash) { ' (hash ' + $props.FileHash.Substring(0, [Math]::Min(8, $props.FileHash.Length)) + '...)' } else { '' }
            if (-not $PSCmdlet.ShouldProcess("$($entry.PSPath)", "remove allow-list entry for $path$short")) { continue }
            Remove-Item $entry.PSPath -Recurse
            Write-Host "$($lists[$list]): removed $($entry.PSChildName)$short"
            $removed += "$($lists[$list]) **removed** $($entry.PSChildName)$short"
        }
        # the exe's key goes too when nothing is left in it
        if ((Test-Path $exeKey) -and -not (Get-ChildItem $exeKey) -and -not (Get-ItemProperty $exeKey).PSObject.Properties.Name.Where({ $_ -notlike 'PS*' })) {
            Remove-Item $exeKey
        }
    }
    if ($removed.Count -eq 0) { Write-Host $(if ($Stale -or $Hash) { "No entry for $path matches." } else { "No entry for $path." }); return }
    if (-not $testing) { Write-LogLine "- $((Get-Date).ToUniversalTime().ToString('yyyy-MM-dd HH:mm')) UTC $dot $($removed -join ', ') $dot ``$path``" }
    return
}

# git's own error text would stop the script (stderr of a native program is an error record under 'Stop' in Windows
# PowerShell): run it with 'Continue' and answer with our own message
function Invoke-Git {
    $ErrorActionPreference = 'Continue'
    $out = & git -C $repo @args 2>$null
    $script:gitOk = $LASTEXITCODE -eq 0
    if ($script:gitOk) { $out }
}

# ------------------------------------------------------------------ is it ours?
$file = Get-Item -LiteralPath (Resolve-Path -LiteralPath $Exe).ProviderPath
if ($file.Extension -ne '.exe') { throw "$($file.FullName) is not an .exe." }
$product = $file.VersionInfo.ProductVersion
if ($product -notmatch '\+([0-9a-f]{40})$') {
    throw "$($file.Name) carries no commit in its product version ('$product'): not built from this repository, refused."
}
$commit = $Matches[1]
Invoke-Git cat-file -e "$commit^{commit}" | Out-Null
if (-not $gitOk) { throw "Commit $commit of $($file.Name) is not in this repository: refused." }
Invoke-Git merge-base --is-ancestor $commit origin/main | Out-Null
if (-not $gitOk) { throw "Commit $commit of $($file.Name) is not on origin/main: commit and push first, then rebuild." }

$repoFull = (Get-Item -LiteralPath $repo).FullName.TrimEnd('\') + '\'
if ($file.FullName.StartsWith($repoFull, [StringComparison]::OrdinalIgnoreCase)) {
    $relative = $file.FullName.Substring($repoFull.Length)
    $sources = if ($relative -like 'tools\*') { 'tools' } else { 'src' }
    $dirty = Invoke-Git status --porcelain -- $sources
    if ($dirty) { throw "Uncommitted changes under $sources\ ($(@($dirty).Count) files): this build may contain them. Commit, push, rebuild." }
}
$described = Invoke-Git describe --tags --always $commit

# ------------------------------------------------------------------ where TIA Portal looks
$lists = Get-Lists

$hash = Get-FileHashBase64 $file.FullName
$modified = $file.LastWriteTimeUtc.ToString('yyyy/MM/dd HH:mm:ss.fff', [Globalization.CultureInfo]::InvariantCulture)

# ------------------------------------------------------------------ add or refresh
$done = @()
foreach ($list in $lists.Keys) {
    $exeKey = Join-Path $list $file.Name
    $existing = @(Get-ChildItem $exeKey -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match '^Entry( \((\d+)\))?$' })
    $same = $existing | Where-Object { [string]::Equals((Get-ItemProperty $_.PSPath).Path, $file.FullName, 'OrdinalIgnoreCase') } |
            Select-Object -First 1
    if ($same) {
        $p = Get-ItemProperty $same.PSPath
        if ($p.FileHash -eq $hash -and $p.DateModified -eq $modified) { Write-Host "$($lists[$list]): already allowed ($($same.PSChildName))"; continue }
        $key = $same.PSPath; $action = 'refreshed'
    } else {
        $numbers = @($existing | ForEach-Object { if ($_.PSChildName -match '\((\d+)\)$') { [int]$Matches[1] } else { 0 } })
        $name = if ($existing.Count -eq 0) { 'Entry' } else { 'Entry (' + (($numbers | Measure-Object -Maximum).Maximum + 1) + ')' }
        $key = Join-Path $exeKey $name; $action = 'added'
    }
    if (-not $PSCmdlet.ShouldProcess("$key", "$action allow-list entry for $($file.FullName)")) { continue }
    New-Item -Path $key -Force | Out-Null
    Set-ItemProperty -Path $key -Name Path -Value $file.FullName -Type String
    Set-ItemProperty -Path $key -Name DateModified -Value $modified -Type String
    Set-ItemProperty -Path $key -Name FileHash -Value $hash -Type String
    Write-Host "$($lists[$list]): $action $(Split-Path $key -Leaf)"
    $done += "$($lists[$list]) $action"
}

# ------------------------------------------------------------------ log for the reviewer
if ($done.Count -gt 0 -and -not $testing) {
    Write-LogLine ("- $((Get-Date).ToUniversalTime().ToString('yyyy-MM-dd HH:mm')) UTC $dot $($done -join ', ') $dot ``$($file.FullName)`` $dot " +
                   "commit $($commit.Substring(0, 7)) ($described)")
}
