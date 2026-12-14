' Voice Bridge launcher: starts the local service and the global hotkey host
' without showing a console window. Double-click this file to start dictation.
Option Explicit
Dim fso, shell, root, exe, command
Set fso = CreateObject("Scripting.FileSystemObject")
Set shell = CreateObject("WScript.Shell")
root = fso.GetParentFolderName(WScript.ScriptFullName)

exe = "C:\Program Files\PowerShell\7\pwsh.exe"
If Not fso.FileExists(exe) Then exe = "powershell.exe"

command = """" & exe & """ -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File """ & root & "\windows\start.ps1"""
shell.Run command, 0, False
