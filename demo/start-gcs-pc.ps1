# Starts PC B, the GCS PC: firewall, then QGroundControl (and the IG, once there is one).
# The instructor PC's address and the program paths are kept in gcs-pc.config next to this script.
#   demo\start-gcs-pc.ps1 [-InstructorPcIp 192.168.1.10] [-QgcPath <exe>] [-IgPath <exe>] [-SkipFirewall]
param(
    [string]$InstructorPcIp,
    [string]$QgcPath,
    [string]$IgPath,
    [switch]$SkipFirewall
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\common.ps1"

# 1. Settings: a parameter wins, then the saved value
$configFile = Join-Path $PSScriptRoot 'gcs-pc.config'
if (Test-Path $configFile) {
    $saved = Get-Content $configFile -Raw | ConvertFrom-Json
    if (-not $InstructorPcIp) { $InstructorPcIp = $saved.InstructorPcIp }
    if (-not $QgcPath) { $QgcPath = $saved.QgcPath }
    if (-not $IgPath) { $IgPath = $saved.IgPath }
}
if (-not $InstructorPcIp) { $InstructorPcIp = Read-Host "Instructor PC's IP address" }
$InstructorPcIp = Assert-IPv4 $InstructorPcIp
@{ InstructorPcIp = $InstructorPcIp; QgcPath = $QgcPath; IgPath = $IgPath } |
    ConvertTo-Json | Set-Content $configFile -Encoding utf8
Write-Host "Instructor PC: $InstructorPcIp"

# 2. Firewall: the host sends MAVLink to QGC (GCS 1 on 14550, GCS 2 and 3 on 14551 and 14552)
if (-not $SkipFirewall) { Set-InboundRule 'UAV Trainer - QGC (UDP 14550-14552)' UDP 14550-14552 $InstructorPcIp }

if (-not (Wait-Url "http://${InstructorPcIp}:5080/api/health" 15)) {
    Write-Warning "No answer from http://${InstructorPcIp}:5080. Start the instructor PC first, and check both PCs are on the same network."
}

# 3. QGroundControl
if (-not $QgcPath) {
    $QgcPath = "$env:ProgramFiles\QGroundControl\bin\QGroundControl.exe",
        "$env:ProgramFiles\QGroundControl\QGroundControl.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (Get-Process QGroundControl -ErrorAction SilentlyContinue) { Write-Host 'QGroundControl is already running.' }
elseif ($QgcPath -and (Test-Path $QgcPath)) { Start-Process $QgcPath; Write-Host 'Started QGroundControl.' }
else { throw 'QGroundControl not found. Install it, or pass -QgcPath <path to QGroundControl.exe>.' }

# 4. The IG: the host sends it CIGI on 8004 (IG_IP on PC A), and it reads the terrain from the host
if ($IgPath) {
    if (-not (Test-Path $IgPath)) { throw "IG not found at $IgPath." }
    if (-not $SkipFirewall) { Set-InboundRule 'UAV Trainer - IG (UDP 8004)' UDP 8004 $InstructorPcIp }
    if (-not (Get-Command ffmpeg -ErrorAction SilentlyContinue)) { Write-Warning 'FFmpeg is not on the PATH, so QGroundControl will get no video (see ig/README.md).' }
    # 1280x720 is the size of the video. The window may be covered by QGroundControl, but not minimized.
    Start-Process $IgPath -WorkingDirectory (Split-Path $IgPath -Parent) -ArgumentList "-TilesUrl=http://${InstructorPcIp}:5080/tiles",
        '-windowed', '-ResX=1280', '-ResY=720', '-ForceRes'
    Write-Host 'Started the IG.'
}
else { Write-Host 'No IG configured (-IgPath); QGroundControl only.' }
Write-Host 'Ready. QGroundControl connects when the instructor starts a class.' -ForegroundColor Green
