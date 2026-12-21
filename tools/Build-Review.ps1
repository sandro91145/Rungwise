<#
.SYNOPSIS
    Builds the pushed main to try out: the zip and the .mcpb, in C:\TIA-MCP-builds. With -Version: the files of a
    release, as GitHub's build makes them for a tag.

.DESCRIPTION
    GitHub tests every push but keeps files only for release tags, so the test VM makes the builds of main. The build runs in a fresh
    clone of the commit on origin/main: nothing uncommitted gets in, and this repository's dist, which a running bridge may
    use, stays as it is. Nothing is installed, published or tagged.

    Before the files are put in place the script checks them: the .mcpb's manifest against the official MCPB schema, and
    TiaMcpBridge.exe --check from the unpacked zip. If one fails, no file is written.

    Without -Version the test suites do not run here: run both before the push. The newest builds stay (-Keep); of the older
    ones, only files with this script's own names are deleted.

.PARAMETER Version
    For the release files when GitHub cannot build: the tag without its v, e.g. 1.0.0. Runs the
    .NET 8 tests too and writes TiaMcpBridge-win-x64.zip and TiaMcpBridge.mcpb to <Out>\v<Version>.
.PARAMETER Commit
    What to build; it must be on origin/main. Default: origin/main itself. For a release: the tag's commit.
#>
param(
    [string]$Out = 'C:\TIA-MCP-builds',
    [int]$Keep = 5,
    [string]$Version,
    [string]$Commit = 'origin/main'
)
$ErrorActionPreference = 'Stop'
if ($Version -and $Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "'$Version' is not a version like 1.2.3" }
$repo = Split-Path $PSScriptRoot
git -C $repo fetch -q origin main
if ($LASTEXITCODE -ne 0) { throw 'git fetch failed' }
$sha = git -C $repo rev-parse --verify "$Commit^{commit}"
if ($LASTEXITCODE -ne 0) { throw "There is no commit '$Commit'" }
git -C $repo merge-base --is-ancestor $sha origin/main
if ($LASTEXITCODE -ne 0) { throw "$Commit is not on origin/main" }

# Runs a program of the build and gives its output; stderr stays out of it (Windows PowerShell makes errors of it).
function Invoke-Built([string]$Exe, [string]$Arguments) {
    # through the guard, as every program that may use Openness (the owner, 2026-12-21); --check and --build-mcpb never attach
    $process = & (Join-Path $PSScriptRoot 'Start-Openness.ps1') -Exe $Exe -Arguments $Arguments -Redirect | Where-Object { $_ -is [Diagnostics.Process] } | Select-Object -Last 1
    if (-not $process) { throw "Start-Openness.ps1 started nothing." }
    $process.StandardInput.Close()
    $errors = $process.StandardError.ReadToEndAsync()
    $text = $process.StandardOutput.ReadToEnd()
    $null = $errors.Result
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw "$(Split-Path $Exe -Leaf) $Arguments failed (exit code $($process.ExitCode)): $text" }
    $text
}

$clone = Join-Path ([IO.Path]::GetTempPath()) ('tiamcp-review-' + [guid]::NewGuid().ToString('N'))
try {
    git clone -q --no-checkout $repo $clone
    if ($LASTEXITCODE -ne 0) { throw 'git clone failed' }
    git -C $clone -c advice.detachedHead=false checkout -q --detach $sha
    if ($LASTEXITCODE -ne 0) { throw "git checkout of $sha failed" }
    Set-Location $clone

    if ($Version) {
        # the steps of .github/workflows/build.yml for a tag
        dotnet test tests/TiaMcpBridge.Tests | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
        dotnet publish src/TiaMcpBridge -c Release -f net48 -o dist/TiaMcpBridge "-p:Version=$Version" | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
        Copy-Item README.md dist/TiaMcpBridge/
        Compress-Archive -Path dist/TiaMcpBridge -DestinationPath dist/TiaMcpBridge.zip
    }
    else { & (Join-Path $clone 'build.ps1') -SkipTests | Out-Host }
    $zip = Join-Path $clone 'dist\TiaMcpBridge.zip'
    $mcpb = Join-Path $clone 'dist\TiaMcpBridge.mcpb'
    Invoke-Built (Join-Path $clone 'dist\TiaMcpBridge\TiaMcpBridge.exe') "--build-mcpb `"$mcpb`"" | Out-Host

    # the manifest in the .mcpb against the official schema (a test that reads the file named here)
    $env:TIAMCP_CHECK_MCPB = $mcpb
    try { $tested = dotnet test tests/TiaMcpBridge.Tests --filter 'FullyQualifiedName~ManifestSchemaTests' | Out-String }
    finally { $code = $LASTEXITCODE; $env:TIAMCP_CHECK_MCPB = $null }
    if ($code -ne 0 -or $tested -notmatch 'Passed!\s.*Passed:\s+[1-9]') { throw "The manifest check failed:`n$tested" }

    # the program as someone unpacks it
    $unpacked = Join-Path $clone 'unpacked'
    Expand-Archive $zip $unpacked
    $report = Invoke-Built (Join-Path $unpacked 'TiaMcpBridge\TiaMcpBridge.exe') '--check' | ConvertFrom-Json
    if (@($report.problems).Count -gt 0) { throw "--check found problems: $($report.problems | ConvertTo-Json -Compress)" }
    $expected = if ($Version) { $Version } else { $report.bridge_version }
    if (-not $report.bridge_version -or $report.bridge_version -ne $expected) { throw "--check says version '$($report.bridge_version)' instead of '$expected'" }
    Write-Host "Checked: the manifest follows the schema; --check is clean (version $($report.bridge_version))"

    if ($Version) { $Out = Join-Path $Out "v$Version"; $zipName = 'TiaMcpBridge-win-x64.zip'; $mcpbName = 'TiaMcpBridge.mcpb' }
    else {
        $name = 'TiaMcpBridge-' + (Get-Date -Format 'yyyy-MM-dd') + '-' + (git -C $repo rev-parse --short=7 $sha)
        $zipName = "$name.zip"; $mcpbName = "$name.mcpb"
    }
    New-Item -ItemType Directory -Force $Out | Out-Null
    Copy-Item $zip (Join-Path $Out $zipName) -Force
    Copy-Item $mcpb (Join-Path $Out $mcpbName) -Force
}
finally {
    Set-Location $repo   # out of the clone, which could not be deleted otherwise
    if (Test-Path $clone) { Remove-Item $clone -Recurse -Force -ErrorAction SilentlyContinue }
}

if (-not $Version) {
    $builds = @(Get-ChildItem $Out -File | Where-Object { $_.Name -match '^TiaMcpBridge-\d{4}-\d\d-\d\d-[0-9a-f]{7,}\.(zip|mcpb)$' } | Group-Object BaseName |
                Sort-Object { ($_.Group | Measure-Object LastWriteTime -Maximum).Maximum } -Descending)
    $builds | Select-Object -Skip $Keep | ForEach-Object { $_.Group | Remove-Item -Force; Write-Host "Deleted the older build $($_.Name)" }
}
Write-Host "Done: $(Join-Path $Out $zipName) and $mcpbName"
