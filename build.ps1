param(
    [string]$WebViewSdk = '',
    [string]$Compiler = (Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
    [string]$TildarionFonts = ''
)

$ErrorActionPreference = 'Stop'
$sdkVersion = '1.0.4191.47'
$sdkHashes = [ordered]@{
    'Microsoft.Web.WebView2.Core.dll' = 'E6F54C8CE208E3797C427D01AD671B47CB25ABC85604753D6EC2546D0FFEF550'
    'Microsoft.Web.WebView2.WinForms.dll' = 'CC3D2937C350A4F5E20399855BCAB4FE695A395308FEB2ED67394FAA6A1AE849'
    'WebView2Loader.dll' = 'C66E4A92FDC7A216118E43B7A5024EA2200E8C43F9310BF20D96A0084F82C5BC'
}
if (-not (Test-Path -LiteralPath $Compiler -PathType Leaf)) { throw "Missing compiler: $Compiler" }
if (-not ('AgrMesBuild.NativeMethods' -as [type])) {
    Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;

namespace AgrMesBuild
{
    public static class NativeMethods
    {
        [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        public static extern bool MoveFileEx(string source, string destination, uint flags);
    }
}
'@
}

$app = Join-Path $PSScriptRoot 'AgrMes.exe'
$bundles = Join-Path $PSScriptRoot 'out\bundles'
New-Item -ItemType Directory -Force -Path $bundles | Out-Null
$bundleId = [guid]::NewGuid().ToString('N')
$stage = Join-Path $bundles ('.stage-' + $bundleId)
$stagedBundle = Join-Path $stage 'bundle'
$bundle = Join-Path $bundles $bundleId
$newApp = Join-Path $stage 'AgrMes.exe'
New-Item -ItemType Directory -Force -Path $stagedBundle | Out-Null
try {
    if (-not $WebViewSdk) {
        $cachedSdk = Join-Path $env:USERPROFILE ".nuget\packages\microsoft.web.webview2\$sdkVersion"
        $localSdk = 'E:\projects\uchet'
        $localCore = [IO.Path]::Combine($localSdk, 'lib\Microsoft.Web.WebView2.Core.dll')
        if (Test-Path -LiteralPath $cachedSdk -PathType Container) { $WebViewSdk = $cachedSdk }
        elseif ((Test-Path -LiteralPath $localCore -PathType Leaf) -and
            (Get-Item -LiteralPath $localCore).VersionInfo.FileVersion -eq $sdkVersion) {
            $WebViewSdk = $localSdk
        } else {
            $archive = Join-Path $stage 'webview2.zip'
            $WebViewSdk = Join-Path $stage 'sdk'
            Invoke-WebRequest -UseBasicParsing -TimeoutSec 60 -Uri "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$sdkVersion/microsoft.web.webview2.$sdkVersion.nupkg" -OutFile $archive
            Expand-Archive -LiteralPath $archive -DestinationPath $WebViewSdk
        }
    }

    $sdkFiles = foreach ($name in $sdkHashes.Keys) {
        if ($name -eq 'WebView2Loader.dll') {
            $candidates = @('runtimes\win-x64\native\WebView2Loader.dll')
        } else {
            $candidates = @("lib\net462\$name", "lib\net45\$name", "lib\$name")
        }
        $file = $candidates | ForEach-Object { Join-Path $WebViewSdk $_ } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if (-not $file) { throw "Missing WebView2 $sdkVersion component: $name in $WebViewSdk" }
        $stagedFile = Join-Path $stagedBundle $name
        Copy-Item -LiteralPath $file -Destination $stagedFile
        if ((Get-FileHash -LiteralPath $stagedFile -Algorithm SHA256).Hash -ne $sdkHashes[$name]) {
            throw "Unexpected WebView2 $sdkVersion component: $name in $WebViewSdk"
        }
        Unblock-File -LiteralPath $stagedFile
        $stagedFile
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ui') -Destination $stagedBundle -Recurse
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'maintenance\Remove-AgrMes.cmd'),
        (Join-Path $PSScriptRoot 'maintenance\remove-agrmes.ps1') -Destination $stagedBundle

    $fonts = Join-Path $stagedBundle 'ui\shell\fonts'
    New-Item -ItemType Directory -Force -Path $fonts | Out-Null
    $fontAssets = Join-Path $PSScriptRoot 'prototypes\client-directory\assets'
    foreach ($name in @('Oswald-SemiBold.woff2', 'PTSerif-Regular.woff2', 'OSWALD-OFL.txt', 'PT-SERIF-OFL.txt')) {
        $source = Join-Path $fontAssets $name
        if ($TildarionFonts) {
            $override = if ($name.EndsWith('.txt')) {
                Join-Path $TildarionFonts "..\..\docs\design\licenses\$name"
            } else { Join-Path $TildarionFonts $name }
            if (Test-Path -LiteralPath $override -PathType Leaf) { $source = $override }
        }
        Copy-Item -LiteralPath $source -Destination $fonts
    }

    $bundleResource = Join-Path $stage 'bundle-id.txt'
    [IO.File]::WriteAllText($bundleResource, $bundleId, [Text.Encoding]::ASCII)
    $icon = Join-Path $PSScriptRoot 'src\AgrMes.ico'
    $sources = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' -File |
        Sort-Object Name | Select-Object -ExpandProperty FullName
    & $Compiler /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ `
        /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.Security.dll `
        /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll `
        "/reference:$($sdkFiles[0])" "/reference:$($sdkFiles[1])" "/win32icon:$icon" `
        "/resource:$bundleResource,AgrMes.BundleId" "/out:$newApp" @sources
    if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }

    [IO.Directory]::Move($stagedBundle, $bundle)
    $replaceExisting = 0x1
    $writeThrough = 0x8
    if (-not [AgrMesBuild.NativeMethods]::MoveFileEx($newApp, $app, ($replaceExisting -bor $writeThrough))) {
        throw [ComponentModel.Win32Exception]::new([Runtime.InteropServices.Marshal]::GetLastWin32Error())
    }
} finally {
    $resolvedStage = (Resolve-Path -LiteralPath $stage).ProviderPath
    $resolvedBundles = (Resolve-Path -LiteralPath $bundles).ProviderPath
    if ([IO.Path]::GetDirectoryName($resolvedStage) -eq $resolvedBundles -and
        [IO.Path]::GetFileName($resolvedStage) -eq ('.stage-' + $bundleId)) {
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    }
}
Get-Item -LiteralPath $app | Select-Object -ExpandProperty FullName
