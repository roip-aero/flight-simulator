# Shared by start-instructor-pc.ps1 and start-gcs-pc.ps1. Windows PowerShell 5.1.

# The address as typed if it is a dotted IPv4 address, else an error. The host ignores host names.
function Assert-IPv4([string]$Address) {
    $parsed = $null
    if ($Address -notmatch '^\d{1,3}(\.\d{1,3}){3}$' -or -not [ipaddress]::TryParse($Address, [ref]$parsed)) {
        throw "'$Address' is not an IPv4 address such as 192.168.1.20 (run ipconfig on the other PC)."
    }
    $parsed.ToString()
}

# Allows one inbound port from the other PC. Asks for administrator rights only when the rule has to change.
function Set-InboundRule([string]$Name, [string]$Protocol, [string]$Ports, [string]$RemoteAddress) {
    $rule = Get-NetFirewallRule -DisplayName $Name -ErrorAction SilentlyContinue
    if ($rule) {
        $from = ($rule | Get-NetFirewallAddressFilter).RemoteAddress
        if (@($from) -contains $RemoteAddress) { return }
    }

    Write-Host "Firewall: allowing $Protocol $Ports from $RemoteAddress (Windows asks for administrator rights)."
    $command = @"
`$ErrorActionPreference = 'Stop'
Remove-NetFirewallRule -DisplayName '$Name' -ErrorAction SilentlyContinue
New-NetFirewallRule -DisplayName '$Name' -Direction Inbound -Action Allow -Protocol $Protocol -LocalPort $Ports -RemoteAddress $RemoteAddress -Profile Any | Out-Null
"@
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    try {
        $p = Start-Process powershell -Verb RunAs -Wait -PassThru -WindowStyle Hidden `
            -ArgumentList '-NoProfile', '-EncodedCommand', $encoded
        if ($p.ExitCode -ne 0) { throw "exit code $($p.ExitCode)" }
    }
    catch {
        Write-Warning "Firewall rule '$Name' was not added ($($_.Exception.Message)). The other PC may be blocked."
    }
}

# True once the URL answers, false if it has not within the timeout.
function Wait-Url([string]$Url, [int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    do {
        try {
            Invoke-WebRequest $Url -UseBasicParsing -TimeoutSec 3 | Out-Null
            return $true
        }
        catch { Start-Sleep -Seconds 1 }
    } while ((Get-Date) -lt $deadline)
    $false
}
