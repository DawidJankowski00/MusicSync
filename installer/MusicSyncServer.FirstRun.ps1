# Pierwsze uruchomienie MusicSync Server po instalacji.
#
# Ten skrypt jest uruchamiany przez instalator jako użytkownik, który rozpoczął instalację (nie jako
# administrator z okna UAC). Dzięki temu klucz API trafia do właściwego %APPDATA%, a wpis autostartu
# do właściwego HKCU. Instalator wywołuje go z parametrami:
#
#   -ExecutablePath "<katalog instalacji>\MusicSyncServer.exe"
#   -Autostart 1|0 -RunValueName MusicSyncServer -AutostartArgument --autostart
#   -Launch 1|0
#
# Skrypt nie nadpisuje istniejącego klucza API. Dokłada tylko brakujące ustawienia (Tools:ToolsDirectory),
# więc aktualizacja instalatora zachowuje konfigurację użytkownika.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ExecutablePath,

    [ValidateSet('0', '1')]
    [string]$Autostart = '1',

    [string]$RunValueName = 'MusicSyncServer',

    [string]$AutostartArgument = '--autostart',

    [ValidateSet('0', '1')]
    [string]$Launch = '1',

    # Nazwa mutexu jednej kopii programu (SingleInstanceGuard.DefaultName w MusicSync.PcTray).
    [string]$SingleInstanceName = 'Local\MusicSync.PcTray',

    [ValidateRange(1, 300)]
    [int]$LaunchTimeoutSeconds = 30,

    # Tylko sygnał dla działającego programu (bez konfiguracji, autostartu i uruchamiania) - używane w testach.
    [switch]$SignalOnly,

    # Nadpisanie ścieżki ustawień używane tylko w testach (żeby nie dotykać profilu właściciela).
    [string]$SettingsPath = '',

    # Język komunikatów z instalatora Inno Setup (ActiveLanguage: english lub polish).
    [string]$Language = 'english',

    [switch]$SkipAutostart,

    [switch]$SkipLaunch
)

$ErrorActionPreference = 'Stop'

$script:UsePolishMessages = $Language -match '^(?i)(pl|polish)$'

function Get-FirstRunMessage {
    param(
        [Parameter(Mandatory = $true)]
        [string]$English,
        [Parameter(Mandatory = $true)]
        [string]$Polish
    )

    if ($script:UsePolishMessages) {
        return $Polish
    }

    return $English
}

function Send-MusicSyncActivate {
    # Czeka, aż działający program utworzy zdarzenie aktywacji, i ustawia je. Zwraca $false po czasie.
    param([string]$Name, [int]$TimeoutSeconds)

    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $handle = $null
    while (-not [System.Threading.EventWaitHandle]::TryOpenExisting($Name, [ref]$handle)) {
        if ([DateTime]::UtcNow -ge $deadline) {
            return $false
        }

        Start-Sleep -Milliseconds 200
    }

    try {
        return $handle.Set()
    }
    finally {
        $handle.Dispose()
    }
}

if ($SignalOnly) {
    if (Send-MusicSyncActivate -Name ($SingleInstanceName + '.Activate') -TimeoutSeconds $LaunchTimeoutSeconds) {
        exit 0
    }

    exit 2
}

function New-MusicSyncApiKey {
    # 24 znaki z alfabetu bez mylących 0/O i 1/I/l, w grupach po 4 znaki (np. ABCD-EFGH-...).
    # Długość alfabetu (32) dzieli 256, więc modulo na losowym bajcie nie wprowadza stronniczości.
    $alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789'
    $bytes = New-Object byte[] 24
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $rng.GetBytes($bytes)
    }
    finally {
        $rng.Dispose()
    }

    $builder = New-Object System.Text.StringBuilder
    for ($i = 0; $i -lt $bytes.Length; $i++) {
        if ($i -gt 0 -and ($i % 4) -eq 0) {
            [void]$builder.Append('-')
        }

        [void]$builder.Append($alphabet[$bytes[$i] % $alphabet.Length])
    }

    return $builder.ToString()
}

function Get-PropertyIgnoreCase {
    param($Object, [string]$Name)

    return $Object.PSObject.Properties |
        Where-Object { $_.Name -ieq $Name } |
        Select-Object -First 1
}

function Get-OrCreateChildObject {
    param($Parent, [string]$Name)

    $property = Get-PropertyIgnoreCase -Object $Parent -Name $Name
    if ($null -eq $property) {
        $child = [pscustomobject]@{}
        $Parent | Add-Member -MemberType NoteProperty -Name $Name -Value $child
        return $child
    }

    if ($property.Value -isnot [System.Management.Automation.PSCustomObject]) {
        $child = [pscustomobject]@{}
        $Parent.($property.Name) = $child
        return $child
    }

    return $property.Value
}

function Set-PropertyIgnoreCase {
    param($Parent, [string]$Name, $Value)

    $property = Get-PropertyIgnoreCase -Object $Parent -Name $Name
    if ($null -eq $property) {
        $Parent | Add-Member -MemberType NoteProperty -Name $Name -Value $Value
    }
    else {
        $Parent.($property.Name) = $Value
    }
}

function Read-SettingsObject {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return [pscustomobject]@{}
    }

    $raw = Get-Content -LiteralPath $Path -Raw -Encoding UTF8
    if ([string]::IsNullOrWhiteSpace($raw)) {
        return [pscustomobject]@{}
    }

    try {
        $parsed = $raw | ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        # Nie niszczymy ręcznie edytowanego pliku, którego nie umiemy scalić. Serwer pokaże błąd,
        # a użytkownik może poprawić plik; instalator nadal kończy się poprawnie.
        $msg = (Get-FirstRunMessage `
            -English "Could not merge existing settings file '{0}': {1}" `
            -Polish "Nie można scalić istniejącego pliku ustawień '{0}': {1}") -f $Path, $_.Exception.Message
        Write-Warning $msg
        return $null
    }

    if ($parsed -isnot [System.Management.Automation.PSCustomObject]) {
        $msg = (Get-FirstRunMessage `
            -English "Settings file '{0}' does not contain a JSON object. Leaving it unchanged." `
            -Polish "Plik ustawień '{0}' nie zawiera obiektu JSON. Zostawiam go bez zmian.") -f $Path
        Write-Warning $msg
        return $null
    }

    return $parsed
}

function Write-SettingsObject {
    param($Settings, [string]$Path)

    $directory = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($directory)) {
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
    }

    $json = $Settings | ConvertTo-Json -Depth 16
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    $tempPath = "$Path.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [System.IO.File]::WriteAllText($tempPath, $json + [Environment]::NewLine, $utf8NoBom)
        Move-Item -LiteralPath $tempPath -Destination $Path -Force
    }
    finally {
        if (Test-Path -LiteralPath $tempPath) {
            Remove-Item -LiteralPath $tempPath -Force -ErrorAction SilentlyContinue
        }
    }
}

if ([string]::IsNullOrWhiteSpace($SettingsPath)) {
    if ([string]::IsNullOrWhiteSpace($env:APPDATA)) {
        throw (Get-FirstRunMessage `
            -English 'Missing APPDATA environment variable - cannot save MusicSync configuration.' `
            -Polish 'Brak zmiennej środowiskowej APPDATA - nie można zapisać konfiguracji MusicSync.')
    }

    $SettingsPath = Join-Path (Join-Path $env:APPDATA 'MusicSync') 'appsettings.Local.json'
}

if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
    throw (Get-FirstRunMessage `
        -English 'Missing LOCALAPPDATA environment variable - cannot determine MusicSync tools directory.' `
        -Polish 'Brak zmiennej środowiskowej LOCALAPPDATA - nie można wskazać katalogu narzędzi MusicSync.')
}

$settings = Read-SettingsObject -Path $SettingsPath
if ($null -ne $settings) {
    $changed = $false
    $server = Get-OrCreateChildObject -Parent $settings -Name 'Server'
    $tools = Get-OrCreateChildObject -Parent $settings -Name 'Tools'

    $apiKeyProperty = Get-PropertyIgnoreCase -Object $server -Name 'ApiKey'
    if ($null -eq $apiKeyProperty -or [string]::IsNullOrWhiteSpace([string]$apiKeyProperty.Value)) {
        Set-PropertyIgnoreCase -Parent $server -Name 'ApiKey' -Value (New-MusicSyncApiKey)
        $changed = $true
    }

    $portProperty = Get-PropertyIgnoreCase -Object $server -Name 'Port'
    if ($null -eq $portProperty) {
        Set-PropertyIgnoreCase -Parent $server -Name 'Port' -Value 5222
        $changed = $true
    }

    $toolsDirectoryProperty = Get-PropertyIgnoreCase -Object $tools -Name 'ToolsDirectory'
    if ($null -eq $toolsDirectoryProperty -or [string]::IsNullOrWhiteSpace([string]$toolsDirectoryProperty.Value)) {
        # Program jest w Program Files i nie może tam pobierać narzędzi; trzymamy je w profilu użytkownika.
        $toolsDirectory = Join-Path (Join-Path $env:LOCALAPPDATA 'MusicSync') 'tools'
        Set-PropertyIgnoreCase -Parent $tools -Name 'ToolsDirectory' -Value $toolsDirectory
        $changed = $true
    }

    if ($changed -or -not (Test-Path -LiteralPath $SettingsPath)) {
        Write-SettingsObject -Settings $settings -Path $SettingsPath
    }
}

if (-not $SkipAutostart) {
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if ($Autostart -eq '1') {
        $command = '"{0}" {1}' -f $ExecutablePath, $AutostartArgument
        if (-not (Test-Path -LiteralPath $runKey)) {
            New-Item -Path $runKey -Force | Out-Null
        }

        New-ItemProperty -Path $runKey -Name $RunValueName -Value $command -PropertyType String -Force | Out-Null
    }
    else {
        Remove-ItemProperty -Path $runKey -Name $RunValueName -ErrorAction SilentlyContinue
    }
}

if (-not $SkipLaunch -and $Launch -eq '1') {
    $workingDirectory = Split-Path -Parent $ExecutablePath
    Start-Process -FilePath $ExecutablePath -WorkingDirectory $workingDirectory | Out-Null

    # Program w zasobniku nasłuchuje na zdarzeniu "<nazwa mutexu>.Activate" (SingleInstanceGuard) i po
    # sygnale pokazuje okno konfiguracji. Czekamy, aż program je utworzy (zamiast stałej pauzy), i dajemy
    # sygnał. Tak instalator pokazuje konfigurację z wygenerowanym kluczem.
    if (-not (Send-MusicSyncActivate -Name ($SingleInstanceName + '.Activate') -TimeoutSeconds $LaunchTimeoutSeconds)) {
        $msg = (Get-FirstRunMessage `
            -English "MusicSync Server did not report ready within {0} s; open Configuration from the tray icon menu." `
            -Polish "Program nie zgłosił gotowości w ciągu {0} s; okno konfiguracji otworzysz z menu ikony.") -f $LaunchTimeoutSeconds
        Write-Warning $msg
    }
}
