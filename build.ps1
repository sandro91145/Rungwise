# Builds, tests and packages TiaMcpBridge.
# Output: dist\TiaMcpBridge\TiaMcpBridge.exe and dist\TiaMcpBridge.zip
#
# Works while the bridge runs (Claude Code's MCP server, the app): it publishes into a staging folder and swaps the files
# into dist\TiaMcpBridge. A file that is in use is renamed to <name>.old-<time> first (Windows allows renaming a running
# .exe) and deleted by a later build once nothing holds it. The running bridges keep the old build until they restart:
# reconnect the server with /mcp and start the app again. The new .exe makes TIA Portal ask for Openness access again
# (see docs/DEVELOPMENT.md).
param(
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not $SkipTests) {
    dotnet test tests/TiaMcpBridge.Tests
    if ($LASTEXITCODE -ne 0) { throw "Tests failed" }
}

$out = Join-Path $PSScriptRoot 'dist\TiaMcpBridge'
$stage = Join-Path $PSScriptRoot 'dist\TiaMcpBridge.staging'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
dotnet publish src/TiaMcpBridge -c Release -f net48 -o $stage
if ($LASTEXITCODE -ne 0) { throw "Publish failed" }

New-Item -ItemType Directory -Force $out | Out-Null
$stamp = Get-Date -Format 'yyyyMMddHHmmss'
$inUse = @()
$kept = @()
foreach ($file in Get-ChildItem $stage -File -Recurse) {
    $relative = $file.FullName.Substring($stage.Length + 1)
    $target = Join-Path $out $relative
    New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
    if ((Test-Path $target) -and (Get-FileHash $target).Hash -eq (Get-FileHash $file.FullName).Hash) { continue }
    try { Copy-Item $file.FullName $target -Force -ErrorAction Stop }
    catch {
        # in use by a running bridge: move it aside (Windows allows that for a running .exe), then copy the new one in
        try { Rename-Item $target "$(Split-Path $target -Leaf).old-$stamp" -ErrorAction Stop }
        catch {
            # the running bridge holds its .pdb so that it cannot even be renamed; it only serves stack traces
            if ($relative -like '*.pdb') { $kept += $relative; continue }
            throw "$relative is in use and cannot be replaced: $($PSItem.Exception.Message)"
        }
        Copy-Item $file.FullName $target -ErrorAction Stop
        $inUse += $relative
    }
}

# files of an earlier build that this one no longer has, and old files nothing holds any more
$published = @(Get-ChildItem $stage -File -Recurse | ForEach-Object { $_.FullName.Substring($stage.Length + 1) })
foreach ($file in Get-ChildItem $out -File -Recurse) {
    $relative = $file.FullName.Substring($out.Length + 1)
    if ($published -contains $relative) { continue }
    try { Remove-Item $file.FullName -Force -ErrorAction Stop } catch { }
}
$left = @(Get-ChildItem $out -File -Recurse -Filter '*.old-*')

$mismatch = @($published | Where-Object { $kept -notcontains $_ } | Where-Object { (Get-FileHash (Join-Path $out $_)).Hash -ne (Get-FileHash (Join-Path $stage $_)).Hash })
if ($mismatch.Count -gt 0) { throw "dist\TiaMcpBridge differs from the build: $($mismatch -join ', ')" }

$zip = Join-Path $PSScriptRoot 'dist\TiaMcpBridge.zip'
if (Test-Path $zip) { Remove-Item $zip -Force }
# the zip holds a folder named TiaMcpBridge with the build only (no .old-* files)
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("tiamcp-zip-" + $stamp)
New-Item -ItemType Directory -Force $tmp | Out-Null
Copy-Item $stage (Join-Path $tmp 'TiaMcpBridge') -Recurse
Compress-Archive -Path (Join-Path $tmp 'TiaMcpBridge') -DestinationPath $zip
Remove-Item $tmp -Recurse -Force
Remove-Item $stage -Recurse -Force

Write-Host ""
Write-Host "Done: $out\TiaMcpBridge.exe"
if ($inUse.Count -gt 0) {
    Write-Host "Replaced while in use: $($inUse -join ', '). Running bridges keep the old build until they restart:"
    Write-Host "reconnect the MCP server (/mcp in Claude Code) and start the app again."
}
Write-Host "A new build makes TIA Portal ask for Openness access again."
if ($kept.Count -gt 0) { Write-Host "Kept the old $($kept -join ', ') (held by a running bridge; only used for stack traces)." }
if ($left.Count -gt 0) { Write-Host "$($left.Count) old file(s) are still held by a running bridge; the next build deletes them." }
Write-Host "Check your setup with:  `"$out\TiaMcpBridge.exe`" --check"
