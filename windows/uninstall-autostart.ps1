# Removes the Voice Bridge logon entry (the app itself is not deleted).

$startup = [Environment]::GetFolderPath('Startup')
$shortcutPath = Join-Path $startup 'Voice Bridge.lnk'
if (Test-Path $shortcutPath) {
    Remove-Item $shortcutPath -Force
    Write-Output "Removed: $shortcutPath"
} else {
    Write-Output 'No Startup shortcut found.'
}
