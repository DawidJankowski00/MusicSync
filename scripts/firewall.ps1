<#
.SYNOPSIS
Dodaje (lub usuwa) regułę Windows Firewall dla portu API serwera MusicSync na PC.

.DESCRIPTION
Reguła dotyczy wyłącznie profilu Prywatnego (domowa sieć), protokołu TCP i ruchu
przychodzącego. Dzięki temu telefon w LAN może połączyć się z serwerem, a komputer
w sieci publicznej (kawiarnia, lotnisko) pozostaje zamknięty. W tailnecie reguła
zadziała, gdy adapter Tailscale jest w profilu Prywatnym (szczegóły w docs/TESTING_DEVICE.md).

Port musi być taki sam jak Server:Port w src/MusicSync.PcServer/appsettings.Local.json
(przykład w README serwera: 5222). Skrypt jest idempotentny: przed dodaniem usuwa
istniejącą regułę o tej samej nazwie.

Uruchom w PowerShell jako administrator. Podgląd bez zmiany systemu: dodaj -WhatIf.

.PARAMETER Port
Port API serwera PC (1-65535). Domyślnie 5222.

.PARAMETER RuleName
Nazwa reguły w Windows Firewall. Domyślnie "MusicSync PC API (TCP)".

.PARAMETER Remove
Usuwa regułę zamiast ją dodawać.

.EXAMPLE
powershell -ExecutionPolicy Bypass -File scripts/firewall.ps1 -Port 5222

.EXAMPLE
powershell -ExecutionPolicy Bypass -File scripts/firewall.ps1 -Port 5222 -WhatIf

.EXAMPLE
powershell -ExecutionPolicy Bypass -File scripts/firewall.ps1 -Remove
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [ValidateRange(1, 65535)]
    [int]$Port = 5222,

    [ValidateNotNullOrEmpty()]
    [string]$RuleName = 'MusicSync PC API (TCP)',

    [switch]$Remove
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Spójne polskie znaki w konsoli (Windows Terminal czyta UTF-8).
try { [Console]::OutputEncoding = New-Object Text.UTF8Encoding($false) } catch { }

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# -WhatIf nie zmienia systemu, więc pozwalamy go uruchomić bez podniesienia uprawnień.
if (-not $WhatIfPreference -and -not (Test-IsAdministrator)) {
    throw 'Skrypt zmienia reguły Windows Firewall i wymaga uprawnień administratora. Otwórz PowerShell jako administrator (Win+X -> Terminal (Administrator)) i uruchom ponownie. Podgląd bez zmian: dodaj -WhatIf.'
}

$existing = @(Get-NetFirewallRule -DisplayName $RuleName -ErrorAction SilentlyContinue)

if ($Remove) {
    if ($existing.Count -eq 0) {
        Write-Host "Reguła '$RuleName' nie istnieje — nie ma czego usuwać."
        return
    }

    if ($WhatIfPreference) {
        Write-Host "Podgląd: usunięcie reguły '$RuleName'."
    }

    Remove-NetFirewallRule -DisplayName $RuleName
    if (-not $WhatIfPreference) {
        Write-Host "Usunięto regułę '$RuleName'."
    }

    return
}

if ($existing.Count -gt 0) {
    Write-Verbose "Usuwam istniejącą regułę '$RuleName' przed dodaniem nowej."
    Remove-NetFirewallRule -DisplayName $RuleName
}

if ($WhatIfPreference) {
    Write-Host "Podgląd: reguła '$RuleName' — TCP $Port, profil Private, ruch przychodzący, akcja Allow."
}

New-NetFirewallRule `
    -DisplayName $RuleName `
    -Description "MusicSync: API serwera PC na porcie TCP $Port; tylko sieć prywatna (LAN/Tailscale)." `
    -Direction Inbound `
    -Action Allow `
    -Protocol TCP `
    -LocalPort $Port `
    -Profile Private `
    -Enabled True | Out-Null

if (-not $WhatIfPreference) {
    $rule = Get-NetFirewallRule -DisplayName $RuleName
    $portFilter = $rule | Get-NetFirewallPortFilter
    $state = if ($rule.Enabled -eq 'True') { 'włączona' } else { 'wyłączona' }
    Write-Host "Dodano regułę '$RuleName': TCP $($portFilter.LocalPort), profil $($rule.Profile), $state."
}

# Także w podglądzie (-WhatIf): reguła działa tylko w sieciach z profilem Prywatnym, a Windows
# często oznacza domowe Wi-Fi jako Publiczne - wtedy telefon się nie połączy mimo reguły.
$profiles = @(Get-NetConnectionProfile -ErrorAction SilentlyContinue)
foreach ($networkProfile in $profiles) {
    Write-Host "Sieć '$($networkProfile.InterfaceAlias)': profil $($networkProfile.NetworkCategory)."
}

$publicProfiles = @($profiles | Where-Object { $_.NetworkCategory -eq 'Public' })
if ($publicProfiles.Count -gt 0 -or $profiles.Count -eq 0) {
    $alias = if ($publicProfiles.Count -gt 0) { $publicProfiles[0].InterfaceAlias } else { '<nazwa>' }
    Write-Warning "Reguła działa tylko w profilu Prywatnym; sieć z profilem Publicznym nie przepuści telefonu. Jeśli to Twoja domowa sieć, ustaw ją jako prywatną (jako administrator): Set-NetConnectionProfile -InterfaceAlias `"$alias`" -NetworkCategory Private"
}
