$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$output = Join-Path $PSScriptRoot 'out'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$exe = Join-Path $output 'AgrMesSetup.exe'
$icon = Join-Path $PSScriptRoot 'src\AgrMes.ico'
& $compiler /nologo /target:winexe /platform:anycpu /codepage:65001 /optimize+ `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll `
    /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:Microsoft.CSharp.dll `
    "/win32icon:$icon" "/out:$exe" (Join-Path $PSScriptRoot 'setup\SetupWindow.cs') (Join-Path $PSScriptRoot 'src\AppUpdate.cs')
if ($LASTEXITCODE -ne 0) { throw "Setup build failed with exit code $LASTEXITCODE" }
Get-Item -LiteralPath $exe | Select-Object -ExpandProperty FullName
