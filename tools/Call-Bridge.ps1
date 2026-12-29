# A developer tool, not shipped: drives a TiaMcpBridge.exe over stdin/stdout like an MCP client, for the test runs in the
# VM (docs/EVERYTHING-RUN.md). Starts the exe, attaches to a TIA Portal process (unless -NoConnect), then makes the given
# tool calls in order and prints each answer with its time. A call that moves to the background is followed with
# tia_status wait_seconds=50 until it is done. With -ApplyStaged a change that review mode staged is applied right after its
# call (on a _Test copy only), so a round can write without switching Review first off. The bridge's own log (stderr) goes to -StderrLog.
#
# {"pause":20} between two calls waits that many seconds, as a person would.
#
#   tools\Call-Bridge.ps1 -Exe dist\TiaMcpBridge\TiaMcpBridge.exe -ProcessId 1768 `
#       -Calls '[{"tool":"tia_list_plcs","args":{}},{"tool":"tia_list_blocks","args":{"name_contains":"ZZ_"}}]'
param([Parameter(Mandatory = $true)][string]$Exe, [int]$ProcessId = 0, [Parameter(Mandatory = $true)][string]$Calls,
      [string]$Arguments = "--tia-version V20", [int]$MaxChars = 1500, [switch]$NoConnect, [switch]$ApplyStaged,
      [string]$StderrLog = (Join-Path $env:TEMP "call-bridge-stderr.log"))
if (-not $NoConnect -and $ProcessId -le 0) { throw "Give -ProcessId (the TIA Portal to attach to) or -NoConnect." }
# started only through the guard: on TIA Portal's list with this file's hash, or inside an announced window (the owner, 2026-12-21)
$p = & (Join-Path $PSScriptRoot 'Start-Openness.ps1') -Exe $Exe -Arguments $Arguments -Redirect | Where-Object { $_ -is [Diagnostics.Process] } | Select-Object -Last 1
if (-not $p) { throw "Start-Openness.ps1 started nothing." }
$errTask = $p.StandardError.ReadToEndAsync()
$script:id = 0
function Invoke-Tool($name, $arguments) {
    $script:id++
    $msg = @{ jsonrpc = '2.0'; id = $script:id; method = 'tools/call'; params = @{ name = $name; arguments = $arguments } }
    # as \uXXXX: Windows PowerShell writes to a program in the console's code page, and "Behaelter" arrived as another name (2026-12-29)
    $json = [regex]::Replace(($msg | ConvertTo-Json -Depth 10 -Compress), '[^\x00-\x7F]', { param($m) '\u{0:x4}' -f [int][char]$m.Value })
    $p.StandardInput.WriteLine($json); $p.StandardInput.Flush()
    while ($true) {
        $line = $p.StandardOutput.ReadLine(); if ($null -eq $line) { return $null }
        $r = $line | ConvertFrom-Json
        if ($r.id -eq $script:id) { return ($r.result.content | ForEach-Object { $_.text }) -join "`n" }
    }
}
$init = @{ jsonrpc = '2.0'; id = 0; method = 'initialize'; params = @{ protocolVersion = '2025-06-18'; capabilities = @{}; clientInfo = @{ name = 'call-bridge'; version = '1' } } }
$p.StandardInput.WriteLine(($init | ConvertTo-Json -Depth 10 -Compress)); $p.StandardInput.Flush(); $null = $p.StandardOutput.ReadLine()
$p.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}'); $p.StandardInput.Flush()
function Show($text) { if ($null -eq $text) { "(no answer)" } elseif ($text.Length -gt $MaxChars) { $text.Substring(0, $MaxChars) + " ...[" + $text.Length + " chars]" } else { $text } }
try {
    if (-not $NoConnect) { "== tia_connect"; Show (Invoke-Tool 'tia_connect' @{ mode = 'attach'; process_id = $ProcessId }) }
    foreach ($c in ($Calls | ConvertFrom-Json)) {
        if ($c.pause) { Start-Sleep -Seconds $c.pause; "== paused $($c.pause) s"; continue }
        $callArgs = @{}; if ($c.args) { $c.args.PSObject.Properties | ForEach-Object { $callArgs[$_.Name] = $_.Value } }
        $w = [Diagnostics.Stopwatch]::StartNew()
        $text = Invoke-Tool $c.tool $callArgs
        while ($text -match 'continues in the background|"busy":\s*true') { "   (meanwhile) " + (Show $text); if ($text -match 'waiting for the user to log on') { throw "This project needs a person to log on: stopped. An unattended run cannot do it." }; $text = Invoke-Tool 'tia_status' @{ wait_seconds = 50 } }
        "== {0} {1} ({2:n1} s)" -f $c.tool, ($callArgs | ConvertTo-Json -Compress -Depth 10), $w.Elapsed.TotalSeconds
        Show $text
        if ($ApplyStaged -and $text -match '"staged":\s*true' -and $text -match '"pending_change":\s*\{"id":\s*"([^"]+)"') {
            $change = $Matches[1]; $text = Invoke-Tool 'tia_apply_pending_change' @{ id = $change }
            while ($text -match 'continues in the background|"busy":\s*true') { $text = Invoke-Tool 'tia_status' @{ wait_seconds = 50 } }
            "   (applied $change) " + (Show $text)
        }
    }
    $p.Refresh(); "== bridge memory: working set {0:n0} MB, private {1:n0} MB" -f ($p.WorkingSet64/1MB), ($p.PrivateMemorySize64/1MB)
} finally { try { $p.StandardInput.Close(); if (-not $p.WaitForExit(5000)) { $p.Kill() }; Set-Content $StderrLog $errTask.Result -Encoding UTF8 } catch { } }
