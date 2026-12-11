# UAV Trainer Demo — Spec

## Purpose

A demo showing that our UAV pilot-training simulator — currently built on VegaPrime (image generation) and VR-Forces (scenario/CGF) plus our own instructor app — can be replaced by open-source and custom tools. Audience: stakeholders, with engineers judging feasibility. Success = one full lesson loop runs end to end: instructor builds a lesson, starts it, trainees fly it, instructor injects events live, debrief replays it. Breadth over fidelity. Timeline: a couple of weeks, team effort. Guiding rule: **as minimal as possible**.

## Aircraft

Aeronautics Orbiter-class hybrid VTOL (quadplane: VTOL lift motors + forward pusher). One UAV per GCS. Flight model is ArduPilot SITL's built-in `quadplane` model roughly tuned toward Orbiter numbers — not a validated Orbiter model.

## Scope

**In**
- Lesson editor (create/edit/save lessons, JSON import/export)
- 1–3 classes per instructor (data model supports N; demo and hardening cover 1)
- 1–3 GCS seats per class, all seats in a class share one world
- Weather (per class): wind/gusts, cloud ceiling, visibility/fog, rain, time of day
- Malfunctions (per seat): pusher engine failure, single VTOL motor failure, GPS loss, datalink loss, low battery, camera failure — scheduled (T+mm:ss) or manual-only; instructor can inject/clear any malfunction live
- Instructor live controls: pause/freeze, reposition, change weather, inject/clear malfunction
- Scripted CGF: entities following paths with simple triggers (e.g. start moving when UAV within X km)
- EO/IR payload video shown inside QGroundControl, gimbal steered by gamepad through QGC
- Debrief: 2D/3D track replay with event timeline in the instructor app

**Out**
Logins/users, trainee roster, scoring/grading, reactive CGF AI, 3D (IG) debrief replay, multiple UAVs per GCS, realistic/validated Orbiter flight model, lesson versioning, instructor 3D IG god view.

## Stack

| Concern | Choice |
|---|---|
| Autopilot + physics | ArduPilot SITL (ArduPlane, `--model quadplane`), pinned prebuilt Windows binaries in repo; native Linux build possible via `UAVTRAINER_SITL_EXE` (see `sitl/README.md`) |
| Trainee GCS | QGroundControl (MAVLink), UDP H.264 video on port 5600 |
| Image generator (IG) | Unreal Engine 5.8 + Cesium for Unreal 2.32, payload camera only |
| Host | C# / .NET 10, single ASP.NET Core process |
| Instructor app | React + CesiumJS (served by host), REST + SignalR |
| Host ↔ IG | Custom minimal CIGI 3.3 subset (see ADR 0002) |
| Entity interop | DIS v7 via OpenDisNet behind a thin interface |
| Storage | SQLite (lessons, sessions, recordings), lessons exportable as JSON |
| Terrain | Marana, AZ — NAIP 2023 0.3 m imagery + USGS 3DEP 1 m DEM, served locally |

Runs fully offline on Windows (air-gapped).

## Topology

```
Instructor PC                                   GCS PC (one per extra seat)
┌───────────────────────────────────────┐       ┌──────────────────────────┐
│ Host (ASP.NET Core)                   │       │ Unreal IG (payload cam)  │
│  ├ MAVLink router (per seat)          │◄─────►│ QGroundControl           │
│  ├ Malfunction/weather injection      │ CIGI  └──────────────────────────┘
│  ├ CGF runner ──► DIS publisher       │ MAVLink
│  ├ CIGI sender (per seat IG)          │ H.264 (IG → QGC, same PC)
│  ├ Recorder (SQLite)                  │
│  └ Web API + SignalR + React app      │
│ SITL × N (all seats, -I0..-In)        │
│ Seat 1: Unreal IG + QGroundControl    │
│ Browser: instructor app (CesiumJS)    │
└───────────────────────────────────────┘
```

- All SITL instances run on the instructor PC; GCS PCs run only the IG and QGC (ADR 0004).
- QGC never talks to SITL directly: the host routes MAVLink per seat, which gives datalink-loss injection, recording, instructor telemetry and `SIM_*` parameter injection in one place.
- Gimbal: QGC joystick → `DO_GIMBAL_MANAGER_PITCHYAW` → host → SITL simulated MAVLink v2 gimbal (AVT CM62: `MNT1_TYPE` 6, `--serial5=sim:avt_cm62_gimbal:`) → `GIMBAL_DEVICE_ATTITUDE_STATUS` → host → IG view.
- IG renders the payload view, encodes H.264 (NVENC/FFmpeg), streams RTP/UDP to the seat's QGC video widget.
- Weather/IR rendering uses only built-in Unreal features (Sky Atmosphere, Volumetric Clouds, Height Fog, Niagara rain); IR = post-process white-hot/black-hot palette with stencil-tagged hot objects.

## Malfunction mapping

| Malfunction | Mechanism |
|---|---|
| Pusher engine failure | `SIM_ENGINE_FAIL` bit 2 (output 3) + `SIM_ENGINE_MUL` 0 |
| Single VTOL motor failure | `SIM_ENGINE_FAIL` bit 4–7 (outputs 5–8) + `SIM_ENGINE_MUL` 0 |
| GPS loss | `SIM_GPS1_ENABLE=0` |
| Low battery | `SIM_BATT_VOLTAGE` / `SIM_BATT_CAP_AH` |
| Datalink loss | host drops MAVLink packets for the seat; GCS failsafe → RTL ending in VTOL landing (fixed in seat params) |
| Camera failure | CIGI command to the seat's IG (blank/frozen video) |
| Wind | `SIM_WIND_SPD`, `SIM_WIND_DIR`, `SIM_WIND_TURB` (class-wide, applied to every seat's SITL) |

## Lesson model

- **Lesson** = name, home (runway or VTOL pad), time of day, weather, CGF entities (model + path + start trigger), malfunctions (scheduled or manual-only, per seat), optional preloaded mission waypoints.
- **Class** = a running instance of one lesson with 1–3 seats; owns weather and CGF.
- **Seat** = 1 SITL + 1 IG + 1 QGC; owns its UAV and its malfunctions.
- Recording = time-stamped state/event log per class session.

## Hardware

Per PC: RTX 4060 Ti 16 GB (minimum), 32 GB RAM, NVMe SSD. One Unreal instance per PC.

## Demo configuration

One class, 2 seats, 2 PCs (instructor PC hosts seat 1, GCS PC hosts seat 2).

## Acceptance script

1. Instructor builds lesson "Find the truck": wind 8 m/s, a truck driving a road, scheduled GPS loss at T+6:00.
2. Instructor starts it as one class with 2 seats.
3. Each trainee: VTOL takeoff → transition to forward flight → fly to search area.
4. Trainee finds the truck on EO video in QGC.
5. Instructor adds fog live; trainee switches to IR.
6. GPS loss fires on schedule.
7. Instructor injects datalink loss → UAV RTLs.
8. UAV completes VTOL landing at home.
9. Debrief: track replay with event timeline.

## Platforms

Demo target is Windows. The host, instructor app and tile pipeline are cross-platform (.NET 10, web, bash + docker) and can run on Linux or in containers, along with SITL built natively for Linux. The Unreal IG and QGroundControl need a GPU and a display, so they stay on the GCS PCs. Linux/Docker is untested.

## Repo layout

```
host/         .NET 10 host
ig/           Unreal project
instructor/   React + CesiumJS
terrain/      offline pipeline: GDAL → quantized-mesh terrain + imagery tiles
sitl/         pinned Windows SITL binaries + seat params (Git LFS); Linux build optional
docs/         spec, ADRs
GLOSSARY.md
```

## Day-1 risks to spike

Results are in [spikes-day1.md](spikes-day1.md). Still open: SimBlocks CIGI plugin, Cesium for Unreal local tiles, Unreal H.264 → QGC latency (all need a GPU PC). New from the spikes: SITL needs terrain data from the same DEM so AGL matches the IG.

## Data attribution

Imagery: USDA NAIP (public domain). Elevation: USGS 3DEP (public domain). Credit both in the app's about screen.
