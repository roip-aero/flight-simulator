# Running PC A in Docker

The instructor PC runs one container: the host, the instructor web app it serves, and a Linux build of ArduPlane SITL ([ADR 0006](adr/0006-host-and-sitl-in-docker-gcs-pc-runs-ig-and-qgc.md)). The SITL is built from the commit in `sitl/bin/git.txt`, the same one as the pinned Windows binaries.

## Build (needs internet)

```powershell
docker compose build
```

## Deliver to an offline PC

On the connected PC:

```powershell
docker save -o uavtrainer.tar uavtrainer-host
```

Copy `uavtrainer.tar`, `compose.yaml`, `demo/`, `lessons/` (the demo lesson, to import) and `terrain/out/` to PC A, keeping the folders next to `compose.yaml`. The start script below loads the image on first run.

To PC B copy only `demo/`.

## Start the two PCs

Both PCs must be on the same network. Find each PC's IPv4 address with `ipconfig`.

1. **PC A (instructor):** double-click `demo\start-instructor-pc.cmd`. It asks for PC B's address once (saved as `QGC_IP` in `.env`), allows TCP 5080 from PC B, starts Docker Desktop and the stack, and opens the instructor app.
2. **PC B (GCS):** install QGroundControl, then double-click `demo\start-gcs-pc.cmd`. It asks for PC A's address once (saved in `demo\gcs-pc.config`), allows UDP 14550–14552 from PC A and starts QGroundControl. Once the IG is built, pass it once with `-IgPath <exe>`.

Windows asks for administrator rights the first time, to add the firewall rule. To change a saved address, pass `-GcsPcIp` (PC A) or `-InstructorPcIp` (PC B).

If QGC never connects, look in Windows Defender Firewall on PC B for a rule that *blocks* QGroundControl (left by dismissing its first-run prompt): a block rule wins over the script's allow rule. On PC A, check the same for Docker Desktop.

## Run by hand

Set `QGC_IP` to the GCS PC's address, then start. It must be numbers: a host name is ignored and the host falls back to its own loopback.

Once the GCS PC runs an IG, set `IG_IP` to its address the same way (or add it to `.env`): the host then sends it [CIGI](cigi.md) on UDP 8004.

```powershell
$env:QGC_IP = '192.168.1.20'
```

```powershell
docker compose up -d --no-build
```

Open <http://localhost:5080> on PC A. Stop with `docker compose down`; lessons, classes and recordings stay in the `data` volume.

- **QGC** on the GCS PC listens on UDP 14550 (GCS 1), the default. GCS 2 and 3 are sent to 14551 and 14552.
- **Tiles:** the IG reads `http://<PC A>:5080/tiles`. Allow TCP 5080 through PC A's firewall.
- **DIS** is off, and its broadcasts would not leave Docker Desktop's network.
- **SITL terrain** is read from `terrain/out/sitl` (build it with `terrain/build_sitl_terrain.sh`), inside the same mount as the tiles. Without it SITL flies over flat ground.
