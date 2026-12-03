# Copyright (c) 2026 Noyshi

param(
    [string]$ToolchainRoot = $(if ($env:AOKARO_TOOLCHAIN_ROOT) { $env:AOKARO_TOOLCHAIN_ROOT } else { 'D:\Cres' }),
    [string]$PublishFolder = 'dist\winui\Aokaro\publish',
    [string]$InstallerFolder = 'dist\winui\installer',
    [ValidatePattern('^(?:[A-Za-z0-9-]+/[A-Za-z0-9_.-]+)?$')]
    [string]$UpdateGitHub = '',
    [string]$UpdateFeed = '',
    [string]$UpdateSigner = '',
    [switch]$SkipInstaller
)
$ErrorActionPreference = 'Stop'
$releaseFeed = 'https://noyshi.github.io/Aokaro/stable.json'
if (!$PSBoundParameters.ContainsKey('UpdateFeed') -and !$PSBoundParameters.ContainsKey('UpdateGitHub')) {
    $UpdateFeed = $releaseFeed
}
if ($UpdateGitHub -and $UpdateFeed) { throw 'Choose one update source.' }
if ($UpdateFeed) {
    $feedUri = $null
    if (![Uri]::TryCreate($UpdateFeed, [UriKind]::Absolute, [ref]$feedUri) -or
        $feedUri.Scheme -ne 'https' -or !$feedUri.Host -or $feedUri.UserInfo) {
        throw 'UpdateFeed must be an HTTPS URL without credentials.'
    }
}
$updatesEnabled = [bool]($UpdateGitHub -or $UpdateFeed)
if ($UpdateSigner -and !$updatesEnabled) { throw 'UpdateSigner requires an update source.' }
$ToolchainRoot = [IO.Path]::GetFullPath($ToolchainRoot)
$workspace = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
foreach ($relative in @($PublishFolder, $InstallerFolder)) {
    if ([IO.Path]::IsPathRooted($relative) -or ($relative -split '[\\/]') -contains '..') {
        throw 'PublishFolder and InstallerFolder must be relative to the Aokaro workspace.'
    }
}

$outputRoot = Join-Path $workspace 'dist\winui'
$intermediates = Join-Path $outputRoot 'build'
$publish = [IO.Path]::GetFullPath((Join-Path $workspace $PublishFolder))
$installerOutput = [IO.Path]::GetFullPath((Join-Path $workspace $InstallerFolder))
$env:AOKARO_BUILD_ROOT = $workspace
$env:DOTNET_ROOT = Join-Path $ToolchainRoot 'Tools\dotnet'
$env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
$env:DOTNET_CLI_HOME = Join-Path $ToolchainRoot 'Caches\Dotnet'
$env:NUGET_PACKAGES = Join-Path $ToolchainRoot 'Caches\NuGet'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $ToolchainRoot 'Caches\NuGetHttp'
$env:NUGET_PLUGINS_CACHE_PATH = Join-Path $ToolchainRoot 'Caches\NuGetPlugins'
$env:TEMP = Join-Path $outputRoot 'temp'
$env:TMP = $env:TEMP
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:MSBUILDDISABLENODEREUSE = '1'
$dotnet = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
$fsetup = Join-Path $ToolchainRoot 'Tools\FluentSetup\fsetup.exe'
$obfuscar = Join-Path $ToolchainRoot 'Tools\Obfuscar\2.2.50\obfuscar.console.exe'

$directories = @($env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES, $env:NUGET_HTTP_CACHE_PATH,
    $env:NUGET_PLUGINS_CACHE_PATH, $env:TEMP, $intermediates, $publish)
if (!$SkipInstaller) { $directories += $installerOutput }
foreach ($directory in $directories) {
    New-Item -ItemType Directory -Force $directory | Out-Null
}

function Invoke-Checked([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program exited with $LASTEXITCODE" }
}

function Protect-PublishedAssembly {
    $staging = Join-Path $outputRoot "obfuscation\$version-$([Guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Force $staging | Out-Null
    $assembly = Join-Path $publish 'Aokaro.dll'
    $protectedAssembly = Join-Path $staging 'Aokaro.dll'
    $config = [xml](Get-Content -LiteralPath 'obfuscar.xml' -Raw)
    $config.SelectSingleNode('/Obfuscator/Var[@name="InPath"]').SetAttribute('value', $publish)
    $config.SelectSingleNode('/Obfuscator/Var[@name="OutPath"]').SetAttribute('value', $staging)
    $config.Obfuscator.Module.SetAttribute('file', $assembly)
    $configPath = Join-Path $staging 'obfuscar.xml'
    $config.Save($configPath)
    Invoke-Checked $obfuscar @($configPath)

    $mapping = Join-Path $staging 'Mapping.txt'
    if (!(Test-Path -LiteralPath $protectedAssembly -PathType Leaf) -or
        !(Select-String -LiteralPath $mapping -Pattern '^\s*\[Aokaro\]Aokaro\.(?:Library|Steam)::.*->' -Quiet)) {
        throw 'Obfuscar did not produce a mapping for the selected Aokaro methods.'
    }
    Copy-Item -LiteralPath $protectedAssembly -Destination $assembly -Force
}

Push-Location $PSScriptRoot
try {
    $project = [xml](Get-Content -LiteralPath 'Aokaro.csproj' -Raw)
    $version = [string]$project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    $manifest = [xml](Get-Content -LiteralPath 'app.manifest' -Raw)
    $manifestVersion = $manifest.DocumentElement.assemblyIdentity.version
    $installer = Get-Content -LiteralPath 'installer/fluentsetup.json' -Raw | ConvertFrom-Json
    if ($manifestVersion -ne "$version.0" -or $installer.app.version -ne $version) {
        throw 'Aokaro.csproj, app.manifest and fluentsetup.json must use the same release version.'
    }
    $installerName = "Aokaro-$version-Setup.exe"
    if (!$SkipInstaller) {
        if (Test-Path -LiteralPath (Join-Path $installerOutput $installerName)) {
            throw 'Installer already exists. Increase the release version before packaging.'
        }
        if (!(Test-Path -LiteralPath $fsetup -PathType Leaf)) {
            throw "Missing FluentSetup CLI at $fsetup. See BUILDING.md."
        }
        if (!(Test-Path -LiteralPath $obfuscar -PathType Leaf)) {
            throw "Missing Obfuscar 2.2.50 at $obfuscar. See BUILDING.md."
        }
    }
    $updatesProperty = $updatesEnabled.ToString().ToLowerInvariant()
    Invoke-Checked $dotnet @('publish', 'Aokaro.csproj', '-c', 'Release', '--artifacts-path', $intermediates,
        "-p:AokaroUpdatesEnabled=$updatesProperty", '-o', $publish)
    foreach ($resource in 'Aokaro.pri', 'App.xbf', 'Aokaro.dll', 'Assets\Fonts\Saira-Regular.ttf') {
        if (!(Test-Path -LiteralPath (Join-Path $publish $resource) -PathType Leaf)) {
            throw "Unpackaged WinUI publish is missing $resource."
        }
    }
    $looseProviderAssets = Join-Path $publish 'Assets\Providers'
    if (Test-Path -LiteralPath (Join-Path $publish 'Assets\Discussion-QQ.jpg')) {
        throw 'The discussion QR image must be embedded in Aokaro.dll.'
    }
    if ((Test-Path -LiteralPath $looseProviderAssets) -and
        (Get-ChildItem -LiteralPath $looseProviderAssets -Recurse -File)) {
        throw 'Provider icons must be embedded in Aokaro.dll.'
    }
    if (!$SkipInstaller) {
        $defines = @('-D', "PublishDir=$publish")
        if ($UpdateGitHub) { $defines += @('-D', "UpdateGitHub=$UpdateGitHub") }
        if ($UpdateFeed) { $defines += @('-D', "UpdateFeed=$UpdateFeed") }
        if ($UpdateSigner) { $defines += @('-D', "UpdateSigner=$UpdateSigner") }
        Invoke-Checked $fsetup (@('validate', 'installer/fluentsetup.json') + $defines)
        Protect-PublishedAssembly
        $buildArguments = @('build', 'installer/fluentsetup.json', '--output', $installerOutput) + $defines
        if ($UpdateFeed -eq $releaseFeed) {
            $feedFile = Join-Path $installerOutput "Aokaro-$version-stable.json"
            $buildArguments += @('--feed', $feedFile, '--feed-url',
                'https://github.com/Noyshi/Aokaro/releases/download/v{Version}/{FileName}')
        }
        Invoke-Checked $fsetup $buildArguments
        Invoke-Checked $fsetup @('inspect', (Join-Path $installerOutput $installerName), '--verify')
    }
} finally {
    Pop-Location
}

