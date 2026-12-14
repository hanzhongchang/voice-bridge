# Registers Voice Bridge in the current user's Startup folder so it runs at logon.

$root = Split-Path -Parent $PSScriptRoot
$startup = [Environment]::GetFolderPath('Startup')
$shortcutPath = Join-Path $startup 'Voice Bridge.lnk'
$vbs = Join-Path $root 'VoiceBridge.vbs'

$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = Join-Path $env:WINDIR 'System32\wscript.exe'
$shortcut.Arguments = '"' + $vbs + '"'
$shortcut.WorkingDirectory = $root
$shortcut.WindowStyle = 7
$shortcut.Description = 'Voice Bridge global dictation (hold Right Alt)'
$shortcut.Save()

Write-Output "Startup shortcut created: $shortcutPath"
