# SITL GCS

Pinned ArduPilot SITL (ArduPlane `PlaneStable`, 4.7.4-beta1, commit in `bin/git.txt`). These are the Cygwin binaries Mission Planner uses, from `firmware.ardupilot.org/Tools/MissionPlanner/sitl/PlaneStable/`. They run natively on Windows with no network.

## Run a GCS

```powershell
./sitl/run-gcs.ps1 -Instance 0 -Wipe
```

- Instance N: SERIAL0 on TCP `5760+10N` (host router), SERIAL1 on `5762+10N` (spare).
- Params are `params/quadplane.parm` (ArduPilot autotest defaults) + `params/gcs.parm` (ours).
- Runtime output goes to `run/gcsN/`.

## Windows, Linux and Docker

The pinned `bin/ArduPlane.elf` is a **Cygwin Windows build**: it runs natively on Windows only. The host launcher (`UavTrainer.Sitl`) picks the SITL binary in this order:

1. the `executable` argument to `GcsLauncher`,
2. the `UAVTRAINER_SITL_EXE` environment variable (relative paths resolve against `sitl/`),
3. `bin/ArduPlane.elf`.

On Linux or in Docker (the `Dockerfile` does this, see [docs/docker.md](../docs/docker.md)), build ArduPlane SITL natively from the commit in `bin/git.txt` (`./waf configure --board sitl && ./waf plane`) and point `UAVTRAINER_SITL_EXE` at it. The params, ports and gimbal arguments are the same. Checked in Docker on the ground: start, telemetry, pause, resume and end. Not flown. `run-gcs.ps1` is Windows-only; the host launcher replaces it.

## MAVLink router (`host/UavTrainer.Mavlink`)

`GcsRouter` joins one GCS's SERIAL0 stream to its QGC over UDP. Frames are forwarded byte for byte; the host decodes heartbeat, attitude, global position, extended sys state and the gimbal's attitude status into `GcsTelemetry`.

SITL simulates the gimbal but no camera, and QGC offers zoom and IR only for a camera. So the router also answers as one (`PayloadCamera`, component 100 of the UAV): it heartbeats along with the autopilot, reports zoom and video streams as its only abilities, and handles `MAV_CMD_SET_CAMERA_ZOOM` (step, continuous and percentage). Zoom runs from 60° to 3° of horizontal view and goes to that GCS's IG over CIGI. Commands for it never reach SITL, and datalink loss cuts it off like everything else. Written against QGC 5.0.8's source; not yet tried with QGC itself.

**EO/IR switch:** the camera offers QGC three video streams, "EO", "IR white hot" and "IR black hot". They are one video on UDP 5600, and picking one only changes what the IG draws. QGC also sets its video source to that port by itself. QGC always starts on the first stream, so meeting the camera again (after a pause or datalink loss of more than 5 s) puts the payload back on EO; zoom is kept. If G2 ends up streaming another size, rate or port, change the constants in `PayloadCamera`.

- QGC listens on UDP 14550 by default, so point `GcsRouterOptions.Qgc` at that port on the GCS PC. The router follows QGC's source address for replies.
- `LinkDropped = true` blocks frames both ways between SITL and QGC (datalink loss). The host keeps its telemetry and can still send its own commands.
- The host never sends heartbeats of its own. SITL's `FS_GCS` failsafe must see only the trainee's QGC, or datalink loss would never trigger.
- The router requests `EXTENDED_SYS_STATE` itself after the first autopilot heartbeat.
- The CRC is not checked on forwarded frames (trusted local link); only the host's own frames are built with a CRC.

## Malfunction mapping (`host/UavTrainer.Runtime/SitlEffects.cs`)

- **GCS system id is `MAV_SYSID`.** `SYSID_THISMAV` no longer exists in this build and is silently ignored (every GCS came up as 1).
- **Battery:** the vendor params have `BATT_MONITOR` 0, so `gcs.parm` turns it on. Low battery sets `SIM_BATT_VOLTAGE` to 10.5 V (healthy 12.6 V); QGC warns below `BATT_LOW_VOLT` 10.8 V with no automatic action.
- **Engines:** `SIM_ENGINE_FAIL` is rebuilt from all active engine failures on the GCS, with `SIM_ENGINE_MUL` 0.
- **Verified on live SITL:** every parameter is accepted and echoed back, and the battery voltage in telemetry sags and recovers. **Not verified:** the effect of an engine failure or wind on an aircraft in flight.
- **Camera failure** has no effect until the CIGI sender exists (S7); the class reports an `effect-error`.

## Gotchas found in the day 1 spikes

- **SITL exits when the SERIAL0 TCP client disconnects.** The host must hold that connection for the life of the GCS.
- **Pausing SITL: suspend the process.** `SIM_SPEEDUP=0` is accepted but frames and physics keep going. Suspending the process (`NtSuspendProcess`, or `kill -STOP` on Linux) stops everything and it resumes cleanly (verified: 0 frames while suspended, normal rate after). While frozen no GCS heartbeat reaches SITL, so the runtime sets `FS_GCS_ENABL` 0 before freezing and restores it a couple of seconds after resuming. Not yet checked in flight: whether SITL's clock jumps after resume.
- **SERIAL0 starts with a text banner** (`Init ArduPlane V…`, free RAM, etc.) before any MAVLink frame. The router must skip bytes until a frame header (0xFE v1 / 0xFD v2).
- **A PANIC leaves the process alive, holding its ports.** Kill `ArduPlane.elf` before relaunching (note: the process name includes `.elf`).
- **`EXTENDED_SYS_STATE` (VTOL and landed state) isn't in any default stream.** Request it with `MAV_CMD_SET_MESSAGE_INTERVAL`.
- **Gimbal messages are MAVLink 2 only** (pymavlink: `MAVLINK20=1`, dialect `ardupilotmega`).
- **Serial-device names for `--serial5=sim:<name>:`**: `siyi_zt30`, `topotek`, `viewpro`, `avt_cm62_gimbal`. An unknown name causes a PANIC.
- **The simulated gimbal is a separate MAVLink component (sysid 1, compid 154).** The router must forward its traffic.
- **Terrain:** `terrain/build_sitl_terrain.sh` turns the map's DEM into ArduPilot terrain files (`terrain/out/sitl/*.DAT`, 30 m spacing, matching `TERRAIN_SPACING` in `gcs.parm`; about 5 minutes for the full area). The host copies them into each SITL's run folder and takes home altitude from the same DEM, so ground height, AGL and collisions match what the maps draw. Without the files SITL flies over a flat earth at the lesson's home altitude. Set `Sitl:Terrain` to read them from somewhere else.

## Parameter reference (verified in this build)

| Purpose | Parameter / value |
|---|---|
| GPS loss | `SIM_GPS1_ENABLE` 0 / 1 (`SIM_GPS_DISABLE` no longer exists) |
| Pusher (forward) motor | output 3 (`SERVO3_FUNCTION` 70 = throttle) → `SIM_ENGINE_FAIL` bit 2 |
| VTOL motors 1–4 | outputs 5–8 (`SERVO5..8_FUNCTION` 33–36) → `SIM_ENGINE_FAIL` bits 4–7 |
| Failed motor thrust scale | `SIM_ENGINE_MUL` (0 = dead) |
| Battery | `SIM_BATT_VOLTAGE`, `SIM_BATT_CAP_AH` |
| Wind | `SIM_WIND_SPD`, `SIM_WIND_DIR`, `SIM_WIND_TURB` |
| RC failure | `SIM_RC_FAIL` |
| Datalink-loss failsafe | `FS_GCS_ENABL` 1, `FS_LONG_TIMEOUT` 5, `FS_LONG_ACTN` 1 (RTL), `Q_RTL_MODE` 1 (VTOL land) |

`FS_SHORT_TIMEOUT` and `SYSID_MYGCS` no longer exist in this build. Don't rely on them.

## Spikes

- `spikes/s0_s2_flight.py`: scripted lesson. VTOL takeoff → transition → waypoints → GPS loss → datalink loss → failsafe RTL → VTOL landing. Also dumps the parameter names above.
- `spikes/s1_gimbal.py`: commands the gimbal the way QGC does (`DO_GIMBAL_MANAGER_PITCHYAW`) and checks `GIMBAL_DEVICE_ATTITUDE_STATUS`.

Setup: `py -3.13 -m venv sitl/.venv` then `sitl/.venv/Scripts/pip install pymavlink`.
