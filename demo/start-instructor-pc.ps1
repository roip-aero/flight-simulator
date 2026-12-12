# Starts PC A, the instructor PC: firewall, the Docker stack (host + SITL), then the instructor app.
# The GCS PC's address is asked for once and kept in .env as QGC_IP, which compose.yaml reads.
#   demo\start-instructor-pc.ps1 [-GcsPcIp 192.168.1.20] [-SkipFirewall] [-NoBrowser]
param(
    [string]$GcsPcIp,
    [switch]$SkipFirewall,
    [switch]$NoBrowser
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\common.ps1"

$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

# docker writes progress and errors to stderr, which 'Stop' would turn into a terminating error.
function Test-Docker {
    $ErrorActionPreference = 'SilentlyContinue'
    & docker @args 2>&1 | Out-Null
    $LASTEXITCODE -eq 0
}

# 1. The GCS PC's address
$envFile = Join-Path $root '.env'
$envLines = @(if (Test-Path $envFile) { Get-Content $envFile })
if (-not $GcsPcIp) {
    $saved = $envLines | Where-Object { $_ -match '^QGC_IP=' } | Select-Object -Last 1
    if ($saved) { $GcsPcIp = $saved.Substring('QGC_IP='.Length).Trim() }
}
if (-not $GcsPcIp) { $GcsPcIp = Read-Host "GCS PC's IP address" }
$GcsPcIp = Assert-IPv4 $GcsPcIp
@($envLines | Where-Object { $_ -notmatch '^QGC_IP=' }) + "QGC_IP=$GcsPcIp" | Set-Content $envFile -Encoding ascii
$env:QGC_IP = $GcsPcIp # a variable already in this shell would otherwise override .env
Write-Host "GCS PC: $GcsPcIp"

# 2. Docker
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { throw 'Docker Desktop is not installed.' }
if (-not (Test-Docker info)) {
    $desktop = "$env:ProgramFiles\Docker\Docker\Docker Desktop.exe"
    if (-not (Test-Path $desktop)) { throw 'Docker is not running. Start it and run this again.' }
    Write-Host 'Starting Docker Desktop...'
    Start-Process $desktop
    $deadline = (Get-Date).AddMinutes(3)
    while (-not (Test-Docker info)) {
        if ((Get-Date) -gt $deadline) { throw 'Docker Desktop did not start within 3 minutes.' }
        Start-Sleep -Seconds 3
    }
}
if (-not (Test-Docker image inspect uavtrainer-host)) {
    $tar = Join-Path $root 'uavtrainer.tar'
    if (-not (Test-Path $tar)) {
        throw "No uavtrainer-host image. Run 'docker compose build' (needs internet) or copy uavtrainer.tar to $root."
    }
    Write-Host 'Loading the image from uavtrainer.tar...'
    docker load -i $tar
    if ($LASTEXITCODE -ne 0) { throw 'docker load failed.' }
}

if (-not (Test-Path (Join-Path $root 'terrain\out\terrain\layer.json'))) {
    Write-Warning 'No tiles in terrain\out: the map will have no local terrain.'
}

# 3. Firewall: the GCS PC's IG reads tiles from port 5080. MAVLink goes out from here, so needs no rule.
if (-not $SkipFirewall) { Set-InboundRule 'UAV Trainer - host (TCP 5080)' TCP 5080 $GcsPcIp }

# 4. The stack. Compose recreates the container when the address changed.
docker compose up -d --no-build
if ($LASTEXITCODE -ne 0) { throw 'docker compose up failed (see above).' }

$port = (docker compose port host 5080) -replace '^.*:'
$app = "http://localhost:$port"
if (-not (Wait-Url "$app/api/health" 90)) { throw "The host did not answer at $app. See 'docker compose logs host'." }
Write-Host "Ready: $app" -ForegroundColor Green
if (-not $NoBrowser) { Start-Process $app }
