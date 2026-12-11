<#
.SYNOPSIS
  Launch one SITL QuadPlane seat (offline, native Windows binary).

.DESCRIPTION
  Instance N listens on TCP 5760+10N (SERIAL0, for the host's MAVLink router) and
  5762+10N (SERIAL1, spare). The simulated MAVLink v2 gimbal (AVT CM62, MAVLink component 154) is on SERIAL5.
  Keep a client connected to SERIAL0: SITL stops when that connection closes.

.EXAMPLE
  ./sitl/run-seat.ps1 -Instance 0
#>
param(
  [int]$Instance = 0,
  [string]$HomeLocation = '32.4113,-111.2183,619,120',   # KAVQ: lat,lon,alt(m AMSL),heading
  [switch]$Wipe
)

$root = $PSScriptRoot
$run = Join-Path $root "run\seat$Instance"
New-Item -ItemType Directory -Force $run | Out-Null

# SITL reads one defaults file: vendor quadplane params + our seat params.
Get-Content (Join-Path $root 'params\quadplane.parm'), (Join-Path $root 'params\seat.parm') |
  Set-Content (Join-Path $run 'defaults.parm') -Encoding ascii

$simArgs = @('--model', 'quadplane', '--defaults', 'defaults.parm', '--home', $HomeLocation,
          "-I$Instance", '--serial5=sim:avt_cm62_gimbal:')
if ($Wipe) { $simArgs += '-w' }

Start-Process -FilePath (Join-Path $root 'bin\ArduPlane.elf') -ArgumentList $simArgs `
  -WorkingDirectory $run -RedirectStandardOutput "$run\stdout.txt" `
  -RedirectStandardError "$run\stderr.txt" -WindowStyle Hidden -PassThru
