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

$log = Join-Path $root 'logs\dictate.log'
if (Test-Path $log) {
    Write-Output '--- recent log ---'
    Get-Content $log -Tail 6
}
