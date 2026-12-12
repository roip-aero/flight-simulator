# Demo Task Breakdown

Derived from [demo-spec.md](demo-spec.md). Assumes ~2 weeks (10 working days) and 4 people. Estimates are in ideal days. IDs show dependencies (`needs:`).

Workstreams map to people:
- **S**: Sim & host core (C#), owns the MAVLink and SITL side
- **G**: IG (Unreal C++)
- **T**: Terrain pipeline, then CGF / DIS (C#)
- **U**: Instructor app (React + CesiumJS)

## Week 1, day 1–2: spikes (kill the risks first)

| ID | Task | Who | Est | Done when |
|---|---|---|---|---|
| S0 | Pin SITL Windows binaries + quadplane params into `sitl/` (Git LFS). Run SITL `-I0` offline, QGC connects, VTOL takeoff → transition → RTL → VTOL land. | S | 1 | Manual flight works with no network |
| S1 | Spike: SITL simulated gimbal on QuadPlane (`MNT1_TYPE` + `--serial5=sim:…`). QGC gamepad moves it; `GIMBAL_DEVICE_ATTITUDE_STATUS` changes. | S | 0.5 | Gimbal recipe recorded in `sitl/README.md`, or fallback chosen (host-simulated gimbal) |
| S2 | Spike: confirm `SIM_*` names in pinned build (`SIM_GPS1_ENABLE` vs `SIM_GPS_DISABLE`, `SIM_ENGINE_FAIL` bits for pusher and each VTOL motor, battery, wind). | S | 0.5 | Malfunction table in spec updated with exact names/values |
| T0 | Download Marana data: NAIP 2023 RGB (0.3 m) + 3DEP 1 m DEM for the box. Store outside git; script the download in `terrain/`. | T | 1 | Raw data on a shared drive, scripted |
| T1 | Spike: DEM → quantized-mesh (`ctb-tile -f Mesh` via the tum-gis docker image, or `quantized-mesh-encoder`), imagery → TMS/XYZ tiles (GDAL). Serve locally. | T | 1 | CesiumJS shows Marana terrain + imagery from local tiles |
| G0 | UE 5.8 project in `ig/` + Cesium for Unreal 2.32, loading T1's local terrain and imagery (no ion). **Written, not compiled:** see [ig/README.md](../ig/README.md); needs a GPU PC. | G | 1 | Unreal shows Marana from local tiles (needs T1; start with a small test tile) |
| G1 | Spike: SimBlocks CIGI-Unreal plugin, timeboxed to 1 day. | G | 1 | Go/no-go decision recorded in ADR 0002 |
| G2 | Spike: render target → NVENC/FFmpeg H.264 → RTP/UDP → QGC video widget on port 5600. Measure latency. **Written, not compiled:** frames are read back and piped to FFmpeg/NVENC ([ig/README.md](../ig/README.md)); latency is not measured. | G | 1 | Unreal view visible inside QGC |
| U0 | Scaffold `instructor/` (React + Vite + CesiumJS, offline assets) and the `host/` ASP.NET Core skeleton serving it. | U | 1 | Host serves the app; CesiumJS globe loads with no network. **Done.** |

**Checkpoint, end of day 2:** all spikes are resolved, and any fallbacks are chosen and written into the spec.

## Week 1, day 3–5: build the pieces

| ID | Task | Who | Est | needs |
|---|---|---|---|---|
| S3 | GCS launcher (was "seat"): host starts/stops SITL with `-I n`, home position, seat params, `MAV_SYSID` per seat. | S | 1 | S0 |
| S4 | MAVLink router per seat: SITL ↔ host ↔ QGC (UDP). Parses position, attitude, gimbal and mode. Includes a drop-packets switch for datalink loss. | S | 2 | S3 |
| S5 | Fixed GCS-failsafe seat params: datalink loss → RTL → VTOL land at home. **Done in `sitl/params/gcs.parm`.** | S | 0.5 | S0 |
| S5b | SITL terrain: generate SITL terrain data from the same 3DEP DEM so AGL and collisions match the IG. **Done:** `terrain/build_sitl_terrain.sh` (see [sitl/README.md](../sitl/README.md)); checked within 0.5 m of the DEM. | S | 1 | T2 |
| G3 | CIGI receiver in Unreal (custom subset or SimBlocks per G1): Entity Control (ownship + CGF), View Control (payload cam on gimbal), IG Control (freeze). **Decoder done and tested** against the host's encoder; the Unreal part is written but not compiled ([ig/README.md](../ig/README.md)). | G | 2 | G0, G1 |
| G4 | Payload camera: FOV/zoom, gimbal mount on the ownship entity, streaming via G2. **Zoom done in the host** (QGC → host → CIGI, see [sitl/README.md](../sitl/README.md)), not yet tried with a real QGC; the IG side is written but not compiled. Streaming is written with G2. | G | 1 | G2, G3 |
| T2 | Bake the full 30×30 km tileset; share one tile server between the IG and CesiumJS. | T | 1 | T1 |
| T3 | DIS publisher interface + OpenDisNet implementation (Entity State PDUs for UAVs and CGF). | T | 1 | — |
| U1 | Domain model + SQLite (Lesson, Class, Seat, Malfunction, Weather, CGF Entity) + REST CRUD + JSON import/export. | U | 1.5 | U0 |
| U2 | Lesson editor UI: home, time of day, weather, malfunctions (scheduled/manual), CGF paths drawn on the CesiumJS map. | U | 2 | U1. **Done** in `instructor/`. |

## Week 2, day 6–8: wire it together

| ID | Task | Who | Est | needs |
|---|---|---|---|---|
| S6 | Class runtime: start a lesson as a Class with N GCS, a scheduler for timed malfunctions, live inject/clear, pause/freeze, reposition. | S | 2 | S4, U1 |
| S7 | CIGI sender in the host: per seat, ownship + gimbal + CGF entities + weather/time of day → that seat's IG. | S | 1 | S4, G3. **Host side done** ([cigi.md](cigi.md)): sent when `Gcs:Ig:{n}` is set; the IG's decoder reads it (G3), not yet tried in Unreal. |
| S8 | Malfunction + weather mapping: `SIM_*` PARAM_SET per seat, wind applied class-wide, camera failure via CIGI, datalink via router. | S | 1 | S2, S6 |
| G5 | Weather in the IG: clouds/ceiling, fog/visibility, rain (Niagara), time of day, all driven by CIGI. **Written, not compiled:** fog, cloud layer and rain in [ig/](../ig/README.md) (rain is a post-process effect, not Niagara); its material script is not run. The weather mapping is tested. | G | 1.5 | G3 |
| G6 | IR mode: post-process white-hot/black-hot palette, hot-object stencil on vehicles and people, toggled by CIGI. **Switch done in the host:** the trainee picks EO or IR in QGC's stream picker (see [sitl/README.md](../sitl/README.md)), not yet tried with a real QGC. The IG side and its material script are written but not run. | G | 1 | G4 |
| G7 | Camera-failure effect (frozen/blank) via a CIGI user packet. **Written, not compiled:** the picture goes black in the IG ([ig/README.md](../ig/README.md)). The host side is done and tested. | G | 0.5 | G4 |
| T4 | CGF runner: path following on the terrain, start triggers (time, UAV within X km), publishes to the host (→ CIGI) and DIS. | T | 2 | T3, S6. **Done:** `GET /api/classes/{id}/live` lists entities; DIS is off unless `Dis:Enabled=true` (`Dis:Address`, `Dis:Port`). CIGI output came with S7. |
| T5 | 3D models for the truck, cars and a person (free or own assets), stencil-tagged as hot. | T | 0.5 | G6 |
| U3 | Live class view: SignalR telemetry, UAVs + CGF + tracks on CesiumJS, malfunction/weather/freeze controls per GCS/class. | U | 2 | U2, S6. **Done:** the app shows the live class (SignalR `/hubs/class`); IR, clouds and camera failure wait for the IG. |
| S9 | Recorder: time-stamped state + event log per class session in SQLite. | S | 1 | S6. **Done:** `GET /api/classes/{id}/recording` returns events and 2 Hz tracks per GCS; recordings include CGF entities since T4. |
| U4 | Debrief: replay of the track and entities on CesiumJS with an event timeline and scrubbing. | U | 1.5 | S9, U3. **Done:** the app lists past classes and replays tracks and entities with a scrubbable event timeline; ending a class opens its debrief. |

## Week 2, day 9–10: harden and rehearse

| ID | Task | Who | Est | needs |
|---|---|---|---|---|
| X1 | Two-PC setup: PC A (Docker stack with host + SITL, instructor in Chrome) and PC B (GCS: IG + QGC). Published ports, firewall rules, PC B's IP in config, a one-click start script per PC. **Scripts done** (`demo/`, see [docker.md](docker.md)); still to try on two real PCs with QGC and the IG. | S+G | 1 | X5 |
| X5 | Dockerize the host + Linux ArduPlane SITL (built from `sitl/bin/git.txt`, `UAVTRAINER_SITL_EXE`), compose file, offline `docker save`/`load` delivery, tiles and SITL terrain as volumes. See ADR 0006. | S | 1.5 | S3. **Done:** `docker compose build` / `up` (see [docker.md](docker.md)); SITL terrain (S5b) comes in with the tiles mount. |
| X6 | Rename "seat" to "GCS" in code (`SeatRouter`, `SeatLauncher`, `SeatTelemetry`, the Seat entity, API, `seat.parm`, `run-seat.ps1`). Do once the router edits are committed. **Done.** | S | 0.5 | S4, U1 |
| X2 | Build the "Find the truck" lesson and tune timings (truck route, GPS loss at T+6:00). | U+T | 0.5 | U2, T4. **Done:** `lessons/find-the-truck.lesson.json`, timings in [lessons/README.md](../lessons/README.md). |
| X3 | Run the acceptance script end to end at least 3 times; fix whatever breaks. | all | 1.5 | X1, X2 |
| X4 | Offline check: unplug the network and run X3 again. Add NAIP/USGS credits to the about screen. | all | 0.5 | X3 |

## Critical path

S0 → S3 → S4 → S6 → S8 / S7 → X1 → X3. The host core (S) is the bottleneck, so it should get the strongest C# developer, and U should take S9 if S falls behind.

## Cut list (if time runs out, cut in this order)

1. Debrief scrubbing: keep a static full-track view plus an event list (U4)
2. CGF triggers: keep only time-based start (T4)
3. Rain: keep fog and clouds only (G5)
4. DIS publishing: keep the interface, stub the output (T3)
5. Camera-failure effect (G7)
6. Reposition (S6)
