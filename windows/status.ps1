# Prints the Voice Bridge runtime status.

$root = Split-Path -Parent $PSScriptRoot
$port = 17391
try {
    $cfg = Get-Content (Join-Path $root 'config.json') -Raw | ConvertFrom-Json
    if ($cfg.server.port) { $port = [int]$cfg.server.port }
} catch { }

Write-Output "root: $root"
try {
    $health = Invoke-RestMethod "http://127.0.0.1:$port/health" -TimeoutSec 2
    Write-Output "service: OK (ready=$($health.ready), model=$($health.model), load=$($health.loadMs)ms)"
} catch {
    Write-Output 'service: NOT RUNNING'
}

$app = Get-Process -Name DictateApp -ErrorAction SilentlyContinue
if ($app) { Write-Output "hotkey host: running (pid $($app.Id))" } else { Write-Output 'hotkey host: NOT RUNNING' }

$records = Join-Path $root 'logs\transcripts.jsonl'
if (Test-Path $records) {
    $lines = @(Get-Content $records -ErrorAction SilentlyContinue)
    Write-Output "records: $($lines.Count) total (logs\transcripts.jsonl)"
    if ($lines.Count -gt 0) {
        $last = $null
        try { $last = $lines[-1] | ConvertFrom-Json } catch { }
        if ($last) {
            if ($last.error) { Write-Output "last: error - $($last.error)" }
            elseif ($last.text) { Write-Output ('last: ' + $last.text) }
        }
    }
} else {
    Write-Output 'records: none yet'
}

$log = Join-Path $root 'logs\dictate.log'
if (Test-Path $log) {
    Write-Output '--- recent dictation log ---'
    Get-Content $log -Tail 6
}
