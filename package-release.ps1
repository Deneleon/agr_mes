param([Parameter(Mandatory)][string]$Tag)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'build.ps1') | Out-Host
$exe = Join-Path $PSScriptRoot 'AgrMes.exe'
$version = [Reflection.AssemblyName]::GetAssemblyName($exe).Version
if ($Tag -cne ('v' + $version.ToString(3))) { throw "Tag $Tag does not match the application version $version." }

$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
$reader = [IO.StreamReader]::new($assembly.GetManifestResourceStream('AgrMes.BundleId'))
try { $bundleId = [guid]::ParseExact($reader.ReadToEnd(), 'N').ToString('N') }
finally { $reader.Dispose() }

$output = Join-Path $PSScriptRoot 'out'
$bundle = Join-Path $output "bundles\$bundleId"
$stage = Join-Path $output ('release-' + [guid]::NewGuid().ToString('N'))
$stageBundles = Join-Path $stage 'out\bundles'
New-Item -ItemType Directory -Path $stageBundles -Force | Out-Null
try {
    Copy-Item -LiteralPath $exe, (Join-Path $PSScriptRoot 'AgrMes.exe.config') -Destination $stage
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'maintenance\Remove-AgrMes.cmd'),
        (Join-Path $PSScriptRoot 'maintenance\remove-agrmes.ps1') -Destination $stage
    Copy-Item -LiteralPath $bundle -Destination $stageBundles -Recurse
    $archive = Join-Path $output 'AgrMes-win-x64.zip'
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $archive -Force
    @{
        tag = $Tag
        sha256 = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
        size = (Get-Item -LiteralPath $archive).Length
    } | ConvertTo-Json -Compress | Set-Content -LiteralPath (Join-Path $output 'latest.json') -Encoding ascii
    Get-Item -LiteralPath $archive | Select-Object -ExpandProperty FullName
} finally {
    $resolvedStage = (Resolve-Path -LiteralPath $stage).ProviderPath
    if ([IO.Path]::GetDirectoryName($resolvedStage) -eq (Resolve-Path -LiteralPath $output).ProviderPath -and
        [IO.Path]::GetFileName($resolvedStage) -match '^release-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    }
}
