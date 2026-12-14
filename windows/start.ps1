# Starts the Voice Bridge transcription service and the global hotkey host.
# Safe to run repeatedly: each part is skipped when already running.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$logs = Join-Path $root 'logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
Start-Transcript -Path (Join-Path $logs 'start.log') -Append -Force | Out-Null

$port = 17391
try {
    $cfg = Get-Content (Join-Path $root 'config.json') -Raw | ConvertFrom-Json
    if ($cfg.server.port) { $port = [int]$cfg.server.port }
} catch { }

function Test-Health {
    try {
        $null = Invoke-RestMethod "http://127.0.0.1:$port/health" -TimeoutSec 2
        return $true
    } catch {
        return $false
    }
}

try {
    if (-not (Test-Health)) {
        $node = (Get-Command node.exe -ErrorAction SilentlyContinue).Source
        if (-not $node -and (Test-Path 'C:\Program Files\nodejs\node.exe')) { $node = 'C:\Program Files\nodejs\node.exe' }
        if (-not $node) { throw 'Node.js was not found; install Node.js 20+ or fix PATH.' }
        Start-Process -FilePath $node `
            -ArgumentList @((Join-Path $root 'server\server.cjs')) `
            -WorkingDirectory $root -WindowStyle Hidden `
            -RedirectStandardOutput (Join-Path $logs 'server.out.log') `
            -RedirectStandardError (Join-Path $logs 'server.err.log') | Out-Null
        for ($i = 0; $i -lt 60; $i++) {
            Start-Sleep -Milliseconds 250
            if (Test-Health) { break }
        }
        if (-not (Test-Health)) { throw "Speech service did not start; see $logs\server.err.log" }
    }

    $app = Get-Process -Name DictateApp -ErrorAction SilentlyContinue
    if (-not $app) {
        Start-Process -FilePath (Join-Path $root 'windows\DictateApp.exe') `
            -WorkingDirectory $root -WindowStyle Hidden `
            -RedirectStandardOutput (Join-Path $logs 'app.out.log') `
            -RedirectStandardError (Join-Path $logs 'app.err.log') | Out-Null
        Start-Sleep -Milliseconds 800
    }

    Write-Output "Voice Bridge ready: http://127.0.0.1:$port  (hold Right Alt to dictate)"
} catch {
    Write-Output ('Voice Bridge start failed: ' + $_.Exception.Message)
} finally {
    Stop-Transcript | Out-Null
}
