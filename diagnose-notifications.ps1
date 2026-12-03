$out = Join-Path $PSScriptRoot 'out'
$app = Join-Path $PSScriptRoot 'AgrMes.exe'
$log = Join-Path $out 'notifications-diagnostic.jsonl'
if (-not (Test-Path -LiteralPath $app -PathType Leaf)) { throw 'AgrMes.exe is missing. Build the application first.' }
New-Item -ItemType Directory -Path $out -Force | Out-Null
$process = Start-Process -FilePath $app -ArgumentList @('--notification-log', ('"' + $log + '"')) -PassThru
if ($process.WaitForExit(800)) {
    if ($process.ExitCode -eq 2) { throw 'Close the running AgrMes instance before starting diagnostics.' }
    if ($process.ExitCode -ne 0) { throw "AgrMes diagnostics exited with code $($process.ExitCode)." }
}
$log
