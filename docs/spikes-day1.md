# Day 1 spike results (2026-12-11)

Run on a dev laptop (Intel Iris, 16 GB RAM, no discrete GPU), so the Unreal spikes are still open.

| Spike | Result | Notes |
|---|---|---|
| S0 SITL offline | **PASS** | Native Windows binary, no network. Scripted run: VTOL takeoff → transition (MC → FW in ~10 s) → 2 waypoints with 8 m/s wind → GPS loss → datalink loss → failsafe RTL after 4.7 s → QRTL → VTOL landing, disarmed 0 m from home. |
| S1 Gimbal via MAVLink | **PASS** (with change) | QGC's command `DO_GIMBAL_MANAGER_PITCHYAW` is accepted and `GIMBAL_DEVICE_ATTITUDE_STATUS` tracks it exactly, settling in ~2 s. We use the simulated **MAVLink v2 gimbal (AVT CM62)**. The simulated Siyi ZT30 is unusable: its roll runs away to ±90°. |
| S2 Parameter names | **PASS** | See the table in `sitl/README.md`. The spec now uses `SIM_GPS1_ENABLE`. |
| U0 Host + app scaffold | **PASS** | ASP.NET Core (**.NET 10**: .NET 8 left support in Nov 2026) serves the React + CesiumJS app and `/tiles`. The globe renders offline with Cesium's bundled imagery and makes zero external requests. |
| T0 Data download | **PASS** | `terrain/download_area.py` (resumable) fetched the full box: 16 3DEP 1 m DEM tiles (AZ_PimaCounty_2021_B21, 4 GB) + 30 NAIP 2023 0.3 m quarter-quads (58 GB), 62 GB in ~6 h. All 46 files open with GDAL and read through to their last pixels. Full-area tiles: terrain z0–16 (28k tiles), imagery z10–18 at 0.6 m (103k tiles); height at home 616 m. |
| T1 Local terrain tiles | **PASS** | `terrain/build_tiles.sh` (GDAL + cesium-terrain-builder in Docker). The host serves quantized-mesh (gzip) and XYZ imagery at `/tiles`. CesiumJS renders KAVQ offline at full detail, and terrain height at home reads 615.6 m (field elevation 619 m). Screenshot: [img/day1-kavq-instructor-view.jpg](img/day1-kavq-instructor-view.jpg). |
| G0–G2 Unreal | **not run** | Needs a GPU PC with UE 5.8 installed. |

## Findings that change the plan

1. **The host must hold SITL's SERIAL0 connection open.** SITL exits when that client disconnects. This goes into S3/S4.
2. **The router must forward the gimbal's own MAVLink component (1/154)**, not only the autopilot's.
3. **SITL flies over a flat earth.** For AGL and terrain collisions to match what the IG shows, SITL needs terrain data generated from the same DEM. New task for T or S.
4. **Request `EXTENDED_SYS_STATE` explicitly** to get VTOL and transition state for the instructor UI.
5. **Tile build time:** terrain to z19 from one 10×10 km DEM tile took ~45 min (110k tiles). Imagery z10–19 from one NAIP quarter-quad took 38 min (16k tiles). The script now caps terrain at z16, and the full area should be built on a fast machine overnight.
6. **Local imagery must sit on top of a base layer**, with its zoom range and footprint declared. Otherwise Cesium asks for zoom 0–9 tiles that don't exist and renders black. The host now reports the extent in `/api/health`.
7. **Data download speed:** NAIP from Planetary Computer came down at roughly 1 MB/s here, so the full 30×30 km set (~40–50 GB raw) needs a day of downloading. Start it early on a wired machine. (Actual full run: 62 GB in ~6 h at 1.3–3 MB/s; the limit is the line, not per-connection, so more parallel downloads don't help.)
8. **ctb-tile overflows on a large DEM** at coarse zooms (GDAL int32 read size over the 43k×37k mosaic). `build_tiles.sh` builds zooms 0–10 from a 1/16 downsampled copy.
9. **gdal2tiles' process pool stalled** on Docker Desktop's Windows file share partway through (one process left, ~20 tiles/min). `gdal raster tile` with threads and `--resume` finished it. Full-area build time on this laptop: DEM 13 min, terrain ~40 min, imagery z10–18 ~3 h.
