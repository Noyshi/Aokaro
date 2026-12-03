# Copyright (c) 2026 Noyshi

param(
    [Parameter(Mandatory)][string]$Installer,
    [switch]$RequireCleanMachine
)

$ErrorActionPreference = 'Stop'
$setup = (Resolve-Path -LiteralPath $Installer).Path
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this check without elevation.'
}
if ($RequireCleanMachine) {
    if ((Test-Path 'D:\') -or (Test-Path 'E:\') -or (Get-Command dotnet.exe -ErrorAction SilentlyContinue) -or
        (Get-AppxPackage -Name 'Microsoft.WindowsAppRuntime.*')) {
        throw 'Use a clean Windows VM without D:, E:, dotnet on PATH, or a registered Windows App Runtime.'
    }
}

$appKey = 'HKCU:\Software\Aokaro'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Aokaro.Desktop'
$target = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\Aokaro'
$previousUninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\GalaSave.Desktop'
if ((Test-Path $target) -or (Test-Path $appKey) -or (Test-Path $uninstallKey) -or (Test-Path $previousUninstallKey) -or
    [Environment]::GetEnvironmentVariable('AOKARO_DATA','User') -or
    [Environment]::GetEnvironmentVariable('AOKARO_HOME','User')) {
    throw 'Use a fresh test user so this check cannot touch another Aokaro installation.'
}

$workspace = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$logs = Join-Path $workspace ('dist\winui\release-check\' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $logs | Out-Null
$installed = $false
$app = $null
try {
    $install = Start-Process -FilePath $setup -PassThru -Wait -WindowStyle Hidden -ArgumentList @(
        '/quiet', '/desktop-shortcut', 'no', '/start-menu-shortcut', 'no', '/log', ('"' + (Join-Path $logs 'install.log') + '"'))
    if ($install.ExitCode -ne 0) { throw "Installer exited $($install.ExitCode). See $logs." }
    $installed = $true
    $state = Get-ItemProperty -LiteralPath $appKey
    if ($state.InstallDirectory -ine $target -or $state.DataDirectory -ine (Join-Path $target 'Data')) {
        throw "Unexpected release installation paths: $($state.InstallDirectory), $($state.DataDirectory)"
    }
    $runtime = Get-Content -LiteralPath (Join-Path $target 'Aokaro.runtimeconfig.json') -Raw | ConvertFrom-Json
    if (!$runtime.runtimeOptions.includedFrameworks -or $runtime.runtimeOptions.framework) {
        throw 'The installed .NET runtime configuration is not self-contained.'
    }
    foreach ($file in @('Aokaro.pri','App.xbf','Microsoft.UI.Xaml.dll','Microsoft.WindowsAppRuntime.dll','coreclr.dll')) {
        if (!(Test-Path -LiteralPath (Join-Path $target $file) -PathType Leaf)) { throw "Missing deployed file: $file" }
    }
    $app = Start-Process -FilePath (Join-Path $target 'Aokaro.exe') -PassThru -WorkingDirectory $target
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        $app.Refresh()
        if ($app.HasExited) { throw "Aokaro exited during startup: $($app.ExitCode)" }
        if ($app.MainWindowTitle -eq 'Aokaro') { break }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($app.MainWindowTitle -ne 'Aokaro') { throw 'Aokaro did not display its window.' }
    Write-Output "Install and native window startup passed as a standard user. Logs: $logs"
} finally {
    if ($app -and !$app.HasExited) {
        Stop-Process -Id $app.Id
        $app.WaitForExit()
    }
    if ($installed) {
        $uninstaller = Join-Path $target 'uninstall.exe'
        if (!(Test-Path -LiteralPath $uninstaller -PathType Leaf)) { throw 'No uninstaller was deployed.' }
        $uninstall = Start-Process -FilePath $uninstaller -PassThru -Wait -WindowStyle Hidden -ArgumentList @(
            '/uninstall', '/quiet', '/log', ('"' + (Join-Path $logs 'uninstall.log') + '"'))
        if ($uninstall.ExitCode -ne 0 -or (Test-Path $uninstallKey) -or (Test-Path (Join-Path $target 'Aokaro.exe')) -or
            [Environment]::GetEnvironmentVariable('AOKARO_HOME','User') -or [Environment]::GetEnvironmentVariable('AOKARO_DATA','User')) {
            throw "Per-user uninstall did not finish cleanly. See $logs."
        }
        Write-Output 'Uninstall passed.'
    }
}
