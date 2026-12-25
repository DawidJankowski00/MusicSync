# First-run setup for MusicSync Server after installation.
#
# Launched by the installer as the user who initiated Setup (rather than the elevated UAC token)
# so the API key is written to the user's %APPDATA% and autostart to the user's HKCU.
# Arguments passed by Setup:
#
#   -ExecutablePath "<install dir>\MusicSyncServer.exe"
#   -Autostart 1|0 -RunValueName MusicSyncServer -AutostartArgument --autostart
#   -Launch 1|0 -Language english|polish
#
# Never overwrites an existing API key; only fills missing defaults (such as Tools:ToolsDirectory)
# so installer upgrades preserve user configuration.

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

    # Single-instance mutex name (SingleInstanceGuard.DefaultName in MusicSync.PcTray).
    [string]$SingleInstanceName = 'Local\MusicSync.PcTray',

    [ValidateRange(1, 300)]
    [int]$LaunchTimeoutSeconds = 30,

    # Signal an already-running tray instance only (used by tests without modifying settings or autostart).
    [switch]$SignalOnly,

    # Settings file path override for tests (never touches the owner's real profile).
    [string]$SettingsPath = '',

    # Installer UI language (ActiveLanguage: english or polish).
    [string]$Language = 'english',

    # Only reads the server port from the settings: the exit code is 100000 + port, or 0 when none is set
    # (an error of PowerShell itself gives 1, which must not look like a port). Setup uses it for the firewall rule.
    [switch]$GetPort,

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
    # Waits until the running tray app creates its activation event and signals it; returns $false on timeout.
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
    # 24 characters from an unambiguous alphabet (no 0/O or 1/I/l), formatted in 4-character groups.
    # Alphabet length (32) divides 256 evenly so modulo indexing introduces no bias.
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
        # Preserve manually edited settings that fail to parse so Setup completes cleanly.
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

if ($GetPort) {
    $port = 0
    $settings = Read-SettingsObject -Path $SettingsPath
    if ($null -ne $settings) {
        $serverProperty = Get-PropertyIgnoreCase -Object $settings -Name 'Server'
        if ($null -ne $serverProperty -and $null -ne $serverProperty.Value) {
            $portProperty = Get-PropertyIgnoreCase -Object $serverProperty.Value -Name 'Port'
            if ($null -ne $portProperty) {
                [void][int]::TryParse([string]$portProperty.Value, [ref]$port)
            }
        }
    }

    if ($port -lt 1 -or $port -gt 65535) {
        exit 0
    }

    exit (100000 + $port)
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
        # Program Files is read-only for standard users; store downloaded tools under %LOCALAPPDATA%.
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

    # The tray app registers "<mutex name>.Activate" (SingleInstanceGuard) and opens Configuration
    # when signaled so the user immediately sees the generated API key after install.
    if (-not (Send-MusicSyncActivate -Name ($SingleInstanceName + '.Activate') -TimeoutSeconds $LaunchTimeoutSeconds)) {
        $msg = (Get-FirstRunMessage `
            -English "MusicSync Server did not report ready within {0} s; open Configuration from the tray icon menu." `
            -Polish "Program nie zgłosił gotowości w ciągu {0} s; okno konfiguracji otworzysz z menu ikony.") -f $LaunchTimeoutSeconds
        Write-Warning $msg
    }
}
