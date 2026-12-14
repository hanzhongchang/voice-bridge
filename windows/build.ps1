# Rebuilds windows\DictateApp.exe from native\DictateApp.cs using the .NET Framework compiler.

$root = Split-Path -Parent $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "csc.exe not found: $csc" }

& $csc /nologo /target:winexe /platform:x64 /optimize+ `
    /out:"$root\windows\DictateApp.exe" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll `
    "$root\windows\native\DictateApp.cs"

if ($LASTEXITCODE -ne 0) { throw "build failed with exit code $LASTEXITCODE" }
Write-Output "Built: $root\windows\DictateApp.exe"
