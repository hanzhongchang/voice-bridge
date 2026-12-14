# Downloads the SenseVoice model bundle published as release assets of this repository.
# The models are ~231 MB, so they are distributed as a GitHub release instead of git objects.
#
#   pwsh -File windows\fetch-models.ps1
#   pwsh -File windows\fetch-models.ps1 -Token <github-token>    # private repository
#
# Existing files are skipped, so the script is safe to re-run.

param(
    [string]$Token = $env:GITHUB_TOKEN,
    [string]$Repo = 'hanzhongchang/voice-bridge',
    [string]$Tag = 'models-v1'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$models = Join-Path $root 'models'
New-Item -ItemType Directory -Force -Path (Join-Path $models 'sensevoice-onnx') | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $models 'silero') | Out-Null

$assets = @(
    @{ Name = 'model.int8.onnx'; Target = Join-Path $models 'sensevoice-onnx\model.int8.onnx' },
    @{ Name = 'tokens.txt'; Target = Join-Path $models 'sensevoice-onnx\tokens.txt' },
    @{ Name = 'silero_vad.onnx'; Target = Join-Path $models 'silero\silero_vad.onnx' }
)

$headers = @{ 'User-Agent' = 'voice-bridge-fetch-models'; Accept = 'application/vnd.github+json' }
if ($Token) { $headers['Authorization'] = "Bearer $Token" }

$release = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repo/releases/tags/$Tag" -Headers $headers

foreach ($asset in $assets) {
    $target = $asset.Target
    if ((Test-Path $target) -and ((Get-Item $target).Length -gt 0)) {
        Write-Output ('skip {0} (already present, {1:N1} MB)' -f $asset.Name, ((Get-Item $target).Length / 1MB))
        continue
    }
    $meta = $release.assets | Where-Object { $_.name -eq $asset.Name }
    if (-not $meta) { throw "Release $Tag has no asset named $($asset.Name)" }
    Write-Output ('downloading {0} ({1:N1} MB)' -f $asset.Name, ($meta.size / 1MB))
    $partial = $target + '.part'
    $downloadHeaders = @{ 'User-Agent' = $headers['User-Agent']; Accept = 'application/octet-stream' }
    if ($Token) { $downloadHeaders['Authorization'] = "Bearer $Token" }
    Invoke-WebRequest -Uri $meta.url -Headers $downloadHeaders -OutFile $partial -UseBasicParsing
    Move-Item $partial $target -Force
    Write-Output ('saved {0} ({1:N1} MB)' -f $target, ((Get-Item $target).Length / 1MB))
}

Write-Output 'models ready; start or restart the service with windows\start.ps1 / windows\restart-service.ps1'
