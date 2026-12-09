# Buduje samodzielną aplikację PcTray i instalator MusicSync-Server-Setup.exe.
#
# Wymagania:
#   - .NET SDK 10 (global.json w repozytorium),
#   - Inno Setup 6 (ISCC.exe w PATH albo w typowym katalogu instalacji).
#
# Przykłady:
#   .\installer\build-installer.ps1
#   .\installer\build-installer.ps1 -Version 1.4.0
#
# Wynik: installer\dist\MusicSync-Server-Setup.exe

[CmdletBinding()]
param(
    [string]$Version = '',

    [ValidateSet('win-x64')]
    [string]$Runtime = 'win-x64',

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$scriptDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
$repositoryRoot = Split-Path -Parent $scriptDirectory
$projectPath = Join-Path $repositoryRoot 'src\MusicSync.PcTray\MusicSync.PcTray.csproj'
$buildDirectory = Join-Path $scriptDirectory 'build'
$publishDirectory = Join-Path $buildDirectory 'app'
$distDirectory = Join-Path $scriptDirectory 'dist'
$scriptPath = Join-Path $scriptDirectory 'MusicSyncServer.iss'
$setupPath = Join-Path $distDirectory 'MusicSync-Server-Setup.exe'

if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = $env:MUSICSYNC_VERSION
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    try {
        $tag = & git -C $repositoryRoot describe --tags --abbrev=0 2>$null
        if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($tag)) {
            $Version = $tag.Trim().TrimStart('v')
        }
    }
    catch {
        $Version = ''
    }
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = '0.0.0'
}

if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+([-.+][0-9A-Za-z.-]+)?$') {
    throw "Wersja '$Version' nie ma postaci x.y.z (opcjonalnie z sufiksem), np. 1.4.0 lub 1.4.0-rc1."
}

Write-Host "MusicSync Server $Version ($Configuration, $Runtime)"

if (Test-Path -LiteralPath $buildDirectory) {
    Remove-Item -LiteralPath $buildDirectory -Recurse -Force
}

New-Item -ItemType Directory -Path $publishDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $distDirectory -Force | Out-Null

Write-Host 'Publikowanie samodzielnej aplikacji PcTray...'
& dotnet publish $projectPath `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    "-p:Version=$Version" `
    "-p:InformationalVersion=$Version" `
    -o $publishDirectory `
    -nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish zakończył się kodem $LASTEXITCODE."
}

$executable = Join-Path $publishDirectory 'MusicSyncServer.exe'
if (-not (Test-Path -LiteralPath $executable)) {
    throw "Brak pliku $executable po publikacji."
}

# Bezpiecznik: lokalne sekrety i pobrane narzędzia nie mogą wejść do instalatora.
$leaked = Get-ChildItem -LiteralPath $publishDirectory -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object {
        $_.Name -in @('appsettings.Local.json', 'secrets.json') -or
        $_.Extension -in @('.keystore', '.jks')
    }
if ($leaked) {
    throw "W publikacji są pliki, których nie wolno pakować: $($leaked.FullName -join ', ')"
}

$toolsDirectory = Join-Path $publishDirectory 'tools'
if (Test-Path -LiteralPath $toolsDirectory) {
    throw "W publikacji jest katalog tools - usuń go przed budowaniem instalatora."
}

$iscc = $null
$isccCommand = Get-Command ISCC.exe -ErrorAction SilentlyContinue
if ($isccCommand) {
    $iscc = $isccCommand.Source
}

if (-not $iscc) {
    $candidates = @(
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    $iscc = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}

if (-not $iscc) {
    throw 'Nie znaleziono Inno Setup 6 (ISCC.exe). Zainstaluj je z https://jrsoftware.org/isdl.php albo dodaj ISCC.exe do PATH.'
}

Write-Host "Kompilowanie instalatora: $iscc"
& $iscc "/DAppVersion=$Version" $scriptPath
if ($LASTEXITCODE -ne 0) {
    throw "ISCC zakończył się kodem $LASTEXITCODE."
}

if (-not (Test-Path -LiteralPath $setupPath)) {
    throw "Brak pliku instalatora: $setupPath"
}

$file = Get-Item -LiteralPath $setupPath
$hash = Get-FileHash -LiteralPath $setupPath -Algorithm SHA256
Write-Host "Instalator: $($file.FullName)"
Write-Host "Rozmiar:   $([math]::Round($file.Length / 1MB, 1)) MB"
Write-Host "SHA-256:   $($hash.Hash)"
