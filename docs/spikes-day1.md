# Day 1 spike results (2026-12-11)

Run on a dev laptop (Intel Iris, 16 GB RAM, no discrete GPU), so the Unreal spikes are still open.

| Spike | Result | Notes |
|---|---|---|
| S0 SITL offline | **PASS** | Native Windows binary, no network. Scripted run: VTOL takeoff → transition (MC → FW in ~10 s) → 2 waypoints with 8 m/s wind → GPS loss → datalink loss → failsafe RTL after 4.7 s → QRTL → VTOL landing, disarmed 0 m from home. |
| S1 Gimbal via MAVLink | **PASS** (with change) | QGC's command `DO_GIMBAL_MANAGER_PITCHYAW` is accepted and `GIMBAL_DEVICE_ATTITUDE_STATUS` tracks it exactly, settling in ~2 s. We use the simulated **MAVLink v2 gimbal (AVT CM62)**. The simulated Siyi ZT30 is unusable: its roll runs away to ±90°. |
| S2 Parameter names | **PASS** | See the table in `sitl/README.md`. The spec now uses `SIM_GPS1_ENABLE`. |
| U0 Host + app scaffold | **PASS** | ASP.NET Core (**.NET 10**: .NET 8 left support in Nov 2026) serves the React + CesiumJS app and `/tiles`. The globe renders offline with Cesium's bundled imagery and makes zero external requests. |
| T0 Data download | partial | One 3DEP 1 m DEM tile (x47y359) + one NAIP 2023 0.3 m quarter-quad over KAVQ. The full-area download is not done yet. |
| T1 Local terrain tiles | see below | |
| G0–G2 Unreal | **not run** | Needs a GPU PC with UE 5.8 installed. |

## Findings that change the plan

1. **The host must hold SITL's SERIAL0 connection open.** SITL exits when that client disconnects. This goes into S3/S4.
2. **The router must forward the gimbal's own MAVLink component (1/154)**, not only the autopilot's.
3. **SITL flies over a flat earth.** For AGL and terrain collisions to match what the IG shows, SITL needs terrain data generated from the same DEM. New task for T or S.
4. **Request `EXTENDED_SYS_STATE` explicitly** to get VTOL and transition state for the instructor UI.
5. **Data download speed:** NAIP from Planetary Computer came down at roughly 1 MB/s here, so the full 30×30 km set (~40–50 GB raw) needs a day of downloading. Start it early on a wired machine.
