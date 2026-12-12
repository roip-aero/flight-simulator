# Host and SITL run in Docker on the instructor PC; the GCS PC runs only IG and QGC

The demo uses two PCs. PC A (instructor) runs a Docker Compose stack with the host (which serves the instructor web app and `/tiles`) and the Linux-built ArduPlane SITL instances; the instructor uses Chrome on PC A. PC B (GCS) runs only the Unreal IG and QGroundControl. The instructor PC no longer hosts a trainee station, so it needs no GPU.

This keeps the instructor-side placement from [0004](0004-all-sitl-on-instructor-pc.md) but moves it into containers: the pinned Windows (Cygwin) SITL binaries cannot run in a Linux container, so SITL is built natively for Linux from the commit in `sitl/bin/git.txt` and selected with `UAVTRAINER_SITL_EXE`.

## Decisions

- **Demo size:** one class, one GCS, two PCs. The model still supports 1–3 GCS per class.
- **Networking:** PC A runs Docker Desktop on Windows. The compose file publishes the needed ports; MAVLink and CIGI go from the host to PC B's address, which is config (class/GCS), and QGC listens on UDP 14550. Docker on a Linux PC A with `network_mode: host` is an alternative.
- **Terrain:** the IG on PC B reads `/tiles` from the host over the LAN (one copy of the tiles). Fallback: a local tile copy on PC B if the Cesium-for-Unreal spike fails.
- **Delivery (air-gapped):** build the image once on a connected machine, `docker save`/`docker load` it on PC A. Tiles and SITL terrain data are mounted as volumes, not baked in.
- **Windows SITL binaries:** stay in the repo as an optional dev path (host run natively on Windows without Docker).

## Consequences

The Linux SITL build runs in Docker Desktop (see [docker.md](../docker.md)); the two-PC link to a real QGC is not yet tried. PC A remains a single point of failure, acceptable for a demo.
