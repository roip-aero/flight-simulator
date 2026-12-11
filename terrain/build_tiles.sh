#!/usr/bin/env bash
# Build local Cesium tiles from raw rasters in terrain/data/raw:
#   USGS_1M_*.tif  (3DEP 1 m DEM, UTM)   -> terrain/out/terrain  (quantized-mesh + layer.json)
#   naip_*.tif     (NAIP 4-band, UTM)    -> terrain/out/imagery  (XYZ PNG tiles)
# The host serves terrain/out at /tiles. Needs Docker; runs fully offline once images are pulled.
#
# Usage: terrain/build_tiles.sh [max_imagery_zoom] [max_terrain_zoom]
#   Imagery z19 ~ 0.25 m/px (uses NAIP's full 0.3 m). Terrain from a 1 m DEM goes to z19 by
#   default, which took ~45 min for ONE 10x10 km DEM tile (~110k tiles); z16 is enough for the
#   instructor map and cuts that ~64x.
set -euo pipefail

export MSYS_NO_PATHCONV=1   # Git Bash: keep /data paths intact for docker
here="$(cd "$(dirname "$0")" && pwd -W 2>/dev/null || pwd)"
max_zoom="${1:-19}"
max_terrain_zoom="${2:-16}"
gdal=ghcr.io/osgeo/gdal:ubuntu-small-latest
ctb=tumgis/ctb-quantized-mesh:latest
run() { docker run --rm -v "$here:/data" -w /data "$@"; }

mkdir -p "$here/data/work" "$here/out"

echo "== DEM: mosaic + reproject to EPSG:4326"
run "$gdal" bash -c '
  gdalbuildvrt -overwrite data/work/dem_utm.vrt data/raw/USGS_1M_*.tif &&
  gdalwarp -overwrite -t_srs EPSG:4326 -r bilinear -ot Float32 -dstnodata -9999 \
    -co TILED=YES -co COMPRESS=DEFLATE data/work/dem_utm.vrt data/work/dem_4326.tif'

echo "== DEM: quantized-mesh tiles"
rm -rf "$here/out/terrain"; mkdir -p "$here/out/terrain"
run "$ctb" bash -c "
  ctb-tile -f Mesh -C -N -s $max_terrain_zoom -o out/terrain data/work/dem_4326.tif &&
  ctb-tile -f Mesh -C -N -s $max_terrain_zoom -l -o out/terrain data/work/dem_4326.tif"

echo "== Imagery: RGB mosaic + XYZ tiles (z10..$max_zoom)"
rm -rf "$here/out/imagery"
run "$gdal" bash -c "
  gdalbuildvrt -overwrite -b 1 -b 2 -b 3 data/work/naip_rgb.vrt data/raw/naip_*.tif &&
  gdal2tiles.py --xyz -z 10-$max_zoom -r average --processes=4 --webviewer=none \
    data/work/naip_rgb.vrt out/imagery"

echo "== Done: $(find "$here/out/terrain" -name '*.terrain' | wc -l) terrain tiles, $(find "$here/out/imagery" -name '*.png' | wc -l) imagery tiles"
