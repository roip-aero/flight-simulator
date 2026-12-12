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

Copy `uavtrainer.tar`, `compose.yaml`, `lessons/` (the demo lesson, to import) and `terrain/out/` to PC A, keeping `terrain/out` next to `compose.yaml`. Then on PC A:

```powershell
docker load -i uavtrainer.tar
```

## Run

Set `QGC_IP` to the GCS PC's address, then start. It must be numbers: a host name is ignored and the host falls back to its own loopback.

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
- **SITL terrain data** is not mounted yet (S5b), so SITL flies over flat ground at home altitude.
