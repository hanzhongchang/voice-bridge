# Restarts ONLY the local transcription service; the hotkey host keeps running.
# Used by the tray "设置" window after changing port/threads/language/warm.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$logs = Join-Path $root 'logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null

$port = 17391
try {
    $cfg = Get-Content (Join-Path $root 'config.json') -Raw | ConvertFrom-Json
    if ($cfg.server.port) { $port = [int]$cfg.server.port }
} catch { }

# Stop the server recorded in server.pid, then any stray voice-bridge server.
$pidFile = Join-Path $root 'server.pid'
if (Test-Path $pidFile) {
    $serverPid = (Get-Content $pidFile -ErrorAction SilentlyContinue | Select-Object -First 1)
    if ($serverPid) {
        $process = Get-Process -Id ([int]$serverPid) -ErrorAction SilentlyContinue
        if ($process -and $process.ProcessName -eq 'node') { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    }
    Remove-Item $pidFile -Force -ErrorAction SilentlyContinue
}
Get-CimInstance Win32_Process -Filter "Name = 'node.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -like '*voice-bridge*server.cjs*' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 400

$node = (Get-Command node.exe -ErrorAction SilentlyContinue).Source
if (-not $node -and (Test-Path 'C:\Program Files\nodejs\node.exe')) { $node = 'C:\Program Files\nodejs\node.exe' }
if (-not $node) { throw 'Node.js was not found; install Node.js 20+ or fix PATH.' }

Start-Process -FilePath $node `
    -ArgumentList @((Join-Path $root 'server\server.cjs')) `
    -WorkingDirectory $root -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $logs 'server.out.log') `
    -RedirectStandardError (Join-Path $logs 'server.err.log') | Out-Null

for ($i = 0; $i -lt 80; $i++) {
    Start-Sleep -Milliseconds 250
    try {
        $null = Invoke-RestMethod "http://127.0.0.1:$port/health" -TimeoutSec 2
        Write-Output "voice-bridge service restarted on port $port"
        exit 0
    } catch { }
}
throw "Speech service did not become healthy; see $logs\server.err.log"
