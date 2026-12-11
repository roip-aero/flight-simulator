"""Download the raw rasters for the demo area into terrain/data/raw.

  USGS 3DEP 1 m DEM tiles  -> USGS_1M_12_x..y.._<project>.tif   (from the USGS TNM API / S3)
  NAIP 2023 0.3 m tiles    -> naip_m_<quad>_<qq>_12_030_<date>.tif (from Microsoft Planetary Computer)

Resumable: partial files are kept as *.part and continued with HTTP Range on the next run,
finished files are skipped. Stdlib only, so any Python 3.10+ runs it:

  python -I terrain/download_area.py [--dry-run] [--workers 3]

Then build tiles with terrain/build_tiles.sh.
"""
from __future__ import annotations

import argparse
import concurrent.futures as cf
import json
import os
import re
import sys
import time
import urllib.request
from pathlib import Path

# Marana, AZ (KAVQ) demo box, see docs/adr/0005.
BBOX = (-111.40, 32.28, -111.08, 32.55)  # west, south, east, north
DEM_PROJECT = "AZ_PimaCounty_2021_B21"   # one survey covers every 10 km cell in the box
NAIP_YEAR = "2023"
RAW = Path(__file__).resolve().parent / "data" / "raw"
UA = {"User-Agent": "uav-trainer-terrain-download"}


def get_json(url: str, body: dict | None = None) -> dict:
    data = json.dumps(body).encode() if body is not None else None
    headers = dict(UA, **({"Content-Type": "application/json"} if body is not None else {}))
    for attempt in range(5):
        try:
            with urllib.request.urlopen(urllib.request.Request(url, data, headers), timeout=120) as r:
                return json.load(r)
        except OSError as e:
            if attempt == 4:
                raise
            print(f"  retry {url[:60]}...: {e}", flush=True)
            time.sleep(10 * (attempt + 1))
    raise AssertionError


def dem_items() -> list[tuple[str, str]]:
    w, s, e, n = BBOX
    url = ("https://tnmaccess.nationalmap.gov/api/v1/products?"
           "datasets=Digital%20Elevation%20Model%20(DEM)%201%20meter"
           f"&bbox={w},{s},{e},{n}&max=200&outputFormat=JSON")
    out = {}
    for it in get_json(url)["items"]:
        u = it["downloadURL"]
        m = re.search(r"(x\d+y\d+)_(.+)\.tif$", u)
        if m and m[2] == DEM_PROJECT:
            out[m[1]] = u
    return [(u.rsplit("/", 1)[1], u) for u in sorted(out.values())]


def naip_items() -> list[tuple[str, str]]:
    body = {"collections": ["naip"], "bbox": list(BBOX),
            "datetime": f"{NAIP_YEAR}-01-01/{NAIP_YEAR}-12-31", "limit": 200}
    feats = get_json("https://planetarycomputer.microsoft.com/api/stac/v1/search", body)["features"]
    out = []
    for f in feats:
        href = f["assets"]["image"]["href"]
        base = href.rsplit("/", 1)[1]
        # m_3211139_sw_12_030_20230903_20240119.tif -> naip_m_3211139_sw_12_030_20230903.tif
        name = "naip_" + re.sub(r"_\d{8}(\.tif)$", r"\1", base)
        out.append((name, href))
    return sorted(out)


def naip_sign(href: str) -> str:
    token = get_json("https://planetarycomputer.microsoft.com/api/sas/v1/token/naip")["token"]
    return f"{href}?{token}"


def download(name: str, url: str) -> str:
    dest = RAW / name
    if dest.exists():
        return f"skip  {name}"
    part = dest.with_suffix(dest.suffix + ".part")
    naip = "naipeuwest" in url
    for attempt in range(20):
        have = part.stat().st_size if part.exists() else 0
        req = urllib.request.Request(naip_sign(url) if naip else url,
                                     headers=dict(UA, Range=f"bytes={have}-"))
        try:
            with urllib.request.urlopen(req, timeout=120) as r:
                if r.status == 200 and have:  # server ignored Range: start over
                    have = 0
                total = have + int(r.headers.get("Content-Length", 0))
                with open(part, "ab" if have else "wb") as f:
                    while chunk := r.read(1 << 20):
                        f.write(chunk)
            if part.stat().st_size >= total:
                part.rename(dest)
                return f"done  {name} ({total / 1e9:.2f} GB)"
        except urllib.error.HTTPError as e:
            if e.code == 416:  # already complete
                part.rename(dest)
                return f"done  {name}"
            print(f"  {name}: HTTP {e.code}, retrying", flush=True)
        except OSError as e:
            print(f"  {name}: {e}, resuming", flush=True)
        time.sleep(min(60, 5 * (attempt + 1)))
    return f"FAIL  {name}"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--workers", type=int, default=3)
    a = ap.parse_args()

    items = dem_items() + naip_items()
    print(f"{len(items)} files for bbox {BBOX}", flush=True)
    if a.dry_run:
        for name, _ in items:
            print(("have  " if (RAW / name).exists() else "need  ") + name)
        return 0
    RAW.mkdir(parents=True, exist_ok=True)
    failed = 0
    with cf.ThreadPoolExecutor(a.workers) as ex:
        for res in ex.map(lambda it: download(*it), items):
            print(res, flush=True)
            failed += res.startswith("FAIL")
    print(f"finished, {failed} failed", flush=True)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
