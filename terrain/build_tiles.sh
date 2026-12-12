#!/usr/bin/env bash
# Build local Cesium tiles from raw rasters in terrain/data/raw:
#   USGS_1M_*.tif  (3DEP 1 m DEM, UTM)   -> terrain/out/terrain  (quantized-mesh + layer.json)
#   naip_*.tif     (NAIP 4-band, UTM)    -> terrain/out/imagery  (XYZ PNG tiles)
# The host serves terrain/out at /tiles. Needs Docker; runs fully offline once images are pulled.
#
# Usage: [STAGES=dem,terrain,imagery] terrain/build_tiles.sh [max_imagery_zoom] [max_terrain_zoom]
#   Imagery z19 ~ 0.25 m/px (uses NAIP's full 0.3 m). Terrain from a 1 m DEM goes to z19 by
#   default, which took ~45 min for ONE 10x10 km DEM tile (~110k tiles); z16 is enough for the
#   instructor map and cuts that ~64x.
set -euo pipefail

export MSYS_NO_PATHCONV=1   # Git Bash: keep /data paths intact for docker
here="$(cd "$(dirname "$0")" && pwd -W 2>/dev/null || pwd)"
max_zoom="${1:-19}"
max_terrain_zoom="${2:-16}"
stages="${STAGES:-dem,terrain,imagery}"   # e.g. STAGES=imagery to rebuild only imagery
coarse_zoom=10
gdal=ghcr.io/osgeo/gdal:ubuntu-small-latest
ctb=tumgis/ctb-quantized-mesh:latest
run() { docker run --rm -v "$here:/data" -w /data "$@"; }

mkdir -p "$here/data/work" "$here/out"

stage() { [[ ",$stages," == *",$1,"* ]]; }

if stage dem; then
echo "== DEM: mosaic + reproject to EPSG:4326 (+ 1/16 copy for coarse zooms)"
run "$gdal" bash -c '
  gdalbuildvrt -overwrite data/work/dem_utm.vrt data/raw/USGS_1M_*.tif &&
  gdalwarp -overwrite -t_srs EPSG:4326 -r bilinear -ot Float32 -dstnodata -9999 \
    -co TILED=YES -co COMPRESS=DEFLATE data/work/dem_utm.vrt data/work/dem_4326.tif &&
  gdal_translate -outsize 6.25% 0 -r average -co TILED=YES -co COMPRESS=DEFLATE \
    data/work/dem_4326.tif data/work/dem_4326_lo.tif'
fi

if stage terrain; then
echo "== DEM: quantized-mesh tiles"
# ctb-tile reads the whole source window for a tile in one call, which overflows GDAL's int32
# buffer size for coarse tiles over the full 1 m mosaic ("Integer overflow ... Could not create
# an overview"). So zooms above $coarse_zoom come from the full DEM, the rest from the 1/16 copy.
rm -rf "$here/out/terrain"; mkdir -p "$here/out/terrain"
run "$ctb" bash -c "
  ctb-tile -f Mesh -C -N -s $max_terrain_zoom -e $((coarse_zoom + 1)) -o out/terrain data/work/dem_4326.tif &&
  ctb-tile -f Mesh -C -N -s $coarse_zoom -e 0 -o out/terrain data/work/dem_4326_lo.tif &&
  ctb-tile -f Mesh -C -N -s $max_terrain_zoom -l -o out/terrain data/work/dem_4326.tif"
fi

if stage imagery; then
echo "== Imagery: RGB mosaic + XYZ tiles (z10..$max_zoom)"
# RESUME=1 keeps existing tiles and only fills in missing ones (after an interrupted run).
# gdal2tiles' process pool stalled here on Docker Desktop's Windows file share, so use
# 'gdal raster tile' with threads instead.
[[ "${RESUME:-0}" == 1 ]] && resume=--resume || { resume=; rm -rf "$here/out/imagery"; }
run "$gdal" bash -c "
  gdalbuildvrt -overwrite -b 1 -b 2 -b 3 data/work/naip_rgb.vrt data/raw/naip_*.tif &&
  gdal raster tile --min-zoom 10 --max-zoom $max_zoom -r average --convention xyz \
    --skip-blank --webviewer none --parallel-method thread -j ALL_CPUS $resume \
    data/work/naip_rgb.vrt out/imagery"
fi

echo "== Done: $(find "$here/out/terrain" -name '*.terrain' | wc -l) terrain tiles, $(find "$here/out/imagery" -name '*.png' | wc -l) imagery tiles"
