"""Write ArduPilot terrain files (N32W112.DAT ...) from a DEM in EPSG:4326, so SITL's ground matches the maps.

Run by build_sitl_terrain.sh inside the GDAL image. The layout follows libraries/AP_Terrain at the commit in
sitl/bin/git.txt: 2048-byte blocks of 28 (north) x 32 (east) heights, neighbours overlapping by one 4x4 square,
positioned from the south-west corner of each whole degree. SPACING must equal TERRAIN_SPACING in sitl/params/gcs.parm.
"""
import binascii
import math
import os
import struct
import sys

import numpy as np
from osgeo import gdal

SPACING = 30  # metres between grid points
NORTH, EAST = 28, 32  # points per block
STEP_NORTH, STEP_EAST = 24, 28  # points from one block's corner to the next
FORMAT_VERSION = 1


def f32(value):
    return struct.unpack("f", struct.pack("f", value))[0]


# ArduPilot's Location arithmetic, in degrees * 1e7
SCALE = f32(0.011131884502145034)
SCALE_INV = f32(89.83204953368922)


def longitude_scale(lat_e7):
    return max(f32(math.cos(f32(math.radians(lat_e7 * 1.0e-7)))), 0.01)


def offset(lat_e7, lon_e7, north_m, east_m):
    dlat = int(north_m * SCALE_INV)
    dlon = int((east_m * SCALE_INV) / longitude_scale(lat_e7 + dlat * 0.5))
    return lat_e7 + dlat, lon_e7 + dlon


def east_blocks(lat_degrees, lon_degrees):
    """Blocks per row in a degree file: ArduPilot computes each block's place in the file from this."""
    lat, lon = lat_degrees * 10**7, lon_degrees * 10**7
    _, far = offset(lat, lon + 10**7, 0, 2 * SPACING * EAST)
    metres = (far - lon) * longitude_scale(lat) * SCALE
    return int(metres / (SPACING * STEP_EAST))


class Dem:
    def __init__(self, path):
        self.data = gdal.Open(path)
        self.west, self.dx, _, self.north, _, self.dy = self.data.GetGeoTransform()
        self.width, self.height = self.data.RasterXSize, self.data.RasterYSize
        self.east = self.west + self.dx * self.width
        self.south = self.north + self.dy * self.height
        self.band = self.data.GetRasterBand(1)
        self.nodata = self.band.GetNoDataValue()

    def sample(self, lat, lon):
        """Bilinear heights at arrays of degrees; NaN outside the DEM or next to a hole in it."""
        col = (lon - self.west) / self.dx - 0.5
        row = (lat - self.north) / self.dy - 0.5
        inside = (col >= 0) & (col < self.width - 1) & (row >= 0) & (row < self.height - 1)
        heights = np.full(lat.shape, np.nan)
        if not inside.any():
            return heights
        col, row = col[inside], row[inside]
        c, r = col.astype(int), row.astype(int)
        c0, r0 = int(c.min()), int(r.min())
        window = self.band.ReadAsArray(c0, r0, int(c.max()) - c0 + 2, int(r.max()) - r0 + 2).astype(float)
        window[(window == self.nodata) | (window < -1000)] = np.nan
        c, r, fx, fy = c - c0, r - r0, col - c, row - r
        top = window[r, c] * (1 - fx) + window[r, c + 1] * fx
        bottom = window[r + 1, c] * (1 - fx) + window[r + 1, c + 1] * fx
        heights[inside] = top * (1 - fy) + bottom * fy
        return heights


def pack(lat_e7, lon_e7, heights, idx_north, idx_east, lat_degrees, lon_degrees):
    """One block, or None if no 4x4 square of it has data. A square's bit is set only if all 16 points do."""
    have = ~np.isnan(heights)
    squares = have.reshape(NORTH // 4, 4, EAST // 4, 4).all(axis=(1, 3))
    bitmap = sum(1 << int(i) for i in np.flatnonzero(squares))  # bit = east + 8 * north
    if not bitmap:
        return None
    values = np.rint(np.where(have, heights, 0)).astype("<i2").tobytes()

    def body(crc):
        return (struct.pack("<QiiHHH", bitmap, lat_e7, lon_e7, crc, FORMAT_VERSION, SPACING) + values
                + struct.pack("<HHhb", idx_north, idx_east, lon_degrees, lat_degrees))

    # the CRC (XMODEM) stops before version_minor, which must be 1 or ArduPilot calls the data expired
    block = body(binascii.crc_hqx(body(0), 0)) + b"\x01"
    return block.ljust(2048, b"\0")


def write_degree(dem, lat_degrees, lon_degrees, out_dir):
    name = "%s%02d%s%03d.DAT" % ("S" if lat_degrees < 0 else "N", abs(lat_degrees),
                                  "W" if lon_degrees < 0 else "E", abs(lon_degrees))
    ref_lat, ref_lon = lat_degrees * 10**7, lon_degrees * 10**7
    stride = east_blocks(lat_degrees, lon_degrees)
    blocks = {}
    north_step = STEP_NORTH * SPACING
    idx_north = 0
    while True:
        row_lat, _ = offset(ref_lat, ref_lon, idx_north * north_step, 0)
        if row_lat >= ref_lat + 10**7 or row_lat * 1e-7 > dem.north:
            break
        top_lat, _ = offset(row_lat, ref_lon, NORTH * SPACING, 0)
        if top_lat * 1e-7 >= dem.south:
            for idx_east in range(stride):
                lat_e7, lon_e7 = offset(ref_lat, ref_lon, idx_north * north_step, idx_east * STEP_EAST * SPACING)
                _, right = offset(lat_e7, lon_e7, 0, EAST * SPACING)
                if right * 1e-7 < dem.west or lon_e7 * 1e-7 > dem.east:
                    continue
                lats = np.empty((NORTH, EAST))
                lons = np.empty((NORTH, EAST))
                for n in range(NORTH):
                    for e in range(EAST):
                        la, lo = offset(lat_e7, lon_e7, n * SPACING, e * SPACING)
                        lats[n, e], lons[n, e] = la * 1e-7, lo * 1e-7
                block = pack(lat_e7, lon_e7, dem.sample(lats, lons), idx_north, idx_east, lat_degrees, lon_degrees)
                if block:
                    blocks[stride * idx_north + idx_east] = block
        idx_north += 1

    if blocks:
        with open(os.path.join(out_dir, name), "wb") as f:
            for number, block in sorted(blocks.items()):
                f.seek(number * 2048)
                f.write(block)
        print("%s: %d blocks" % (name, len(blocks)))


def main(dem_path, out_dir):
    dem = Dem(dem_path)
    os.makedirs(out_dir, exist_ok=True)
    for lat in range(math.floor(dem.south), math.floor(dem.north) + 1):
        for lon in range(math.floor(dem.west), math.floor(dem.east) + 1):
            write_degree(dem, lat, lon, out_dir)


if __name__ == "__main__":
    main(*sys.argv[1:3])
