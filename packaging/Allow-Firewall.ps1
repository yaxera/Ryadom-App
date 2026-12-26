# Adds Windows Firewall rules for Ryadom.exe on private and domain networks.
# The script asks for administrator rights (UAC) if they are not present yet.

$ErrorActionPreference = 'Stop'

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-IsAdministrator)) {
    Write-Host 'Requesting administrator rights to add firewall rules...'
    try {
        $scriptPath = '"' + $PSCommandPath + '"'
        Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList @(
            '-NoProfile',
            '-ExecutionPolicy', 'Bypass',
            '-File', $scriptPath
        ) | Out-Null
    }
    catch {
        Write-Host 'Administrator rights were not granted. Firewall rules were not changed.' -ForegroundColor Yellow
        Read-Host 'Press Enter to close'
        exit 1
    }
    exit 0
}

try {
    $exe = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'Ryadom.exe'
    if (-not (Test-Path -LiteralPath $exe)) {
        throw 'Ryadom.exe was not found next to this script. Extract the whole archive first.'
    }

    $prefix = 'Ryadom LAN'
    Get-NetFirewallRule -DisplayName "$prefix (*)" -ErrorAction SilentlyContinue |
        Remove-NetFirewallRule

    New-NetFirewallRule `
        -DisplayName "$prefix (TCP)" `
        -Description 'Ryadom: receive files over the local network (TCP).' `
        -Direction Inbound `
        -Action Allow `
        -Program $exe `
        -Protocol TCP `
        -Profile Private, Domain | Out-Null

    New-NetFirewallRule `
        -DisplayName "$prefix (UDP)" `
        -Description 'Ryadom: discover computers over the local network (UDP).' `
        -Direction Inbound `
        -Action Allow `
        -Program $exe `
        -Protocol UDP `
        -Profile Private, Domain | Out-Null

    Write-Host 'Done. Ryadom is now allowed on private and domain networks.' -ForegroundColor Green
    Write-Host 'No rules were added for public networks.' -ForegroundColor Green
}
catch {
    Write-Host ('Could not update firewall rules: ' + $_.Exception.Message) -ForegroundColor Red
    Read-Host 'Press Enter to close'
    exit 1
}

Read-Host 'Press Enter to close'
