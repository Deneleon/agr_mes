param([switch]$DataOnly, [int]$WaitProcessId)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms

function Confirm-PlainDirectory([string]$Path) {
    for ($dir = [IO.DirectoryInfo]::new($Path); $null -ne $dir; $dir = $dir.Parent) {
        if ($dir.Exists -and ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Папка проходит через ссылку Windows: $($dir.FullName)"
        }
    }
}

function Remove-OwnedTree([string]$Path, [string]$Boundary) {
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    if (!$item) { return }
    $full = [IO.Path]::GetFullPath($item.FullName)
    if (!$full.StartsWith($Boundary.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "Путь находится вне каталога AgrMes: $full"
    }
    if ($item.PSIsContainer) {
        if (!($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            foreach ($child in (Get-ChildItem -LiteralPath $full -Force)) { Remove-OwnedTree $child.FullName $Boundary }
        }
        [IO.Directory]::Delete($full, $false)
    } else {
        Remove-Item -LiteralPath $full -Force
    }
}

function Remove-Profile([string]$Data) {
    Confirm-PlainDirectory $Data
    if (![IO.Directory]::Exists($Data)) { return }
    $lockPath = Join-Path $Data '.agrmes-instance.lock'
    if ((Test-Path -LiteralPath $lockPath) -and
        ((Get-Item -LiteralPath $lockPath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Файл блокировки AgrMes является ссылкой Windows.'
    }
    try { $lock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'Delete') }
    catch [IO.IOException] { throw 'Закройте все окна AgrMes и повторите удаление.' }
    try {
        foreach ($child in (Get-ChildItem -LiteralPath $Data -Force)) {
            if ($child.FullName -ne $lockPath) { Remove-OwnedTree $child.FullName $Data }
        }
        [IO.File]::Delete($lockPath)
    } finally { $lock.Dispose() }
    [IO.Directory]::Delete($Data, $false)
}

function Remove-Installation([string]$Root) {
    Confirm-PlainDirectory $Root
    $exe = Join-Path $Root 'AgrMes.exe'
    $bundles = Join-Path $Root 'out\bundles'
    Confirm-PlainDirectory $bundles
    $updates = @(Get-ChildItem -LiteralPath $Root -Directory -Force | Where-Object Name -Match '^\.agrmes-(update|setup)-[a-f0-9]{32}$')
    if (Test-Path -LiteralPath $bundles -PathType Container) {
        foreach ($bundle in (Get-ChildItem -LiteralPath $bundles -Directory -Force)) {
            if ($bundle.Name -match '^[a-f0-9]{32}$' -and
                (Test-Path -LiteralPath (Join-Path $bundle.FullName 'WebView2Loader.dll') -PathType Leaf)) {
                Remove-OwnedTree $bundle.FullName $Root
            }
        }
    }
    foreach ($update in $updates) { Remove-OwnedTree $update.FullName $Root }
    $shell = New-Object -ComObject WScript.Shell
    foreach ($special in @('DesktopDirectory', 'Programs')) {
        $folder = [Environment]::GetFolderPath($special)
        if (!$folder -or !(Test-Path -LiteralPath $folder -PathType Container)) { continue }
        foreach ($link in (Get-ChildItem -LiteralPath $folder -Filter 'AgrMes*.lnk' -File)) {
            if ($shell.CreateShortcut($link.FullName).TargetPath -eq $exe) {
                Remove-Item -LiteralPath $link.FullName -Force
            }
        }
    }
    foreach ($name in @('AgrMes.exe.config', 'out\startup-error.log', 'out\notifications-diagnostic.jsonl',
            'AgrMes.exe', 'Remove-AgrMes.cmd', 'remove-agrmes.ps1')) {
        $file = Join-Path $Root $name
        if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-OwnedTree $file $Root }
    }
    foreach ($dir in @($bundles, (Join-Path $Root 'out'), $Root)) {
        if ([IO.Directory]::Exists($dir) -and ![IO.Directory]::EnumerateFileSystemEntries($dir).GetEnumerator().MoveNext()) {
            [IO.Directory]::Delete($dir, $false)
        }
    }
}

if ($MyInvocation.InvocationName -eq '.') { return }

try {
    $data = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'AGR MES\Probe'
    if ($DataOnly) {
        if ($WaitProcessId -le 0) { throw 'Команду удаления данных нужно запустить из AgrMes.' }
        $app = Get-Process -Id $WaitProcessId -ErrorAction SilentlyContinue
        if ($app -and !$app.WaitForExit(30000)) { throw 'Закройте AgrMes и повторите удаление.' }
        Remove-Profile $data
        $message = 'Личные данные AgrMes удалены. При следующем запуске можно заново добавить аккаунты.'
    } else {
        $root = [IO.Path]::GetFullPath($PSScriptRoot)
        Confirm-PlainDirectory $root
        $exe = Join-Path $root 'AgrMes.exe'
        if (![IO.File]::Exists($exe) -or [Reflection.AssemblyName]::GetAssemblyName($exe).Name -ne 'AgrMes') {
            throw 'Положите файл удаления рядом с AgrMes.exe и запустите снова.'
        }
        $running = Get-Process -Name AgrMes -ErrorAction SilentlyContinue
        if ($running) { throw 'Закройте все окна AgrMes и повторите удаление.' }
        $prompt = "Удалить AgrMes из этой папки и все его локальные данные текущего пользователя?`n`nПрограмма: $root`nЛичные данные: $data`n`nКлиентская база, аккаунты и сеансы входа будут удалены без возможности восстановления."
        if ([Windows.Forms.MessageBox]::Show($prompt, 'Полное удаление AgrMes', 'YesNo', 'Warning', 'Button2') -ne 'Yes') { exit 0 }
        Set-Location -LiteralPath ([IO.Path]::GetTempPath())
        [Environment]::CurrentDirectory = (Get-Location).ProviderPath
        Remove-Profile $data
        Remove-Installation $root
        $message = 'AgrMes и его локальные данные удалены.'
    }
    [void][Windows.Forms.MessageBox]::Show($message, 'AgrMes', 'OK', 'Information')
} catch {
    [void][Windows.Forms.MessageBox]::Show("Удаление не завершилось.`n`n$($_.Exception.Message)", 'AgrMes', 'OK', 'Error')
    exit 1
}
