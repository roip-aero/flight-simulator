#!/usr/bin/env bash
# Build SITL's terrain files from the same DEM as the map tiles:
#   terrain/data/work/dem_4326.tif (made by STAGES=dem build_tiles.sh) -> terrain/out/sitl/*.DAT
# The host copies them into each SITL's run folder. Needs Docker; runs offline once the image is pulled.
#
# Usage: terrain/build_sitl_terrain.sh
set -euo pipefail

export MSYS_NO_PATHCONV=1   # Git Bash: keep /data paths intact for docker
here="$(cd "$(dirname "$0")" && pwd -W 2>/dev/null || pwd)"
dem="$here/data/work/dem_4326.tif"
[[ -f "$dem" ]] || { echo "Missing $dem: run STAGES=dem terrain/build_tiles.sh first." >&2; exit 1; }

rm -rf "$here/out/sitl"
docker run --rm -v "$here:/data" -w /data ghcr.io/osgeo/gdal:ubuntu-small-latest \
  python3 make_sitl_terrain.py data/work/dem_4326.tif out/sitl
