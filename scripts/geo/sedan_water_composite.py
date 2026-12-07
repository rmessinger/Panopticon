#!/usr/bin/env python3
"""Create candidate comparison media for the installed Sedan water proof."""
from __future__ import annotations

import argparse
import hashlib
import json
import sys
from pathlib import Path

# The pinned proof venv uses the host's GDAL/Pillow/numpy packages.
SYSTEM_PACKAGES = Path("/usr/lib/python3/dist-packages")
if SYSTEM_PACKAGES.exists():
    sys.path.append(str(SYSTEM_PACKAGES))
import numpy as np
from PIL import Image, ImageDraw, ImageFont


def sha(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def load_grid(path: Path):
    data = json.loads(path.read_text())
    n = int(data["n"])
    points = np.asarray(data["points"], dtype=float)
    if n < 2 or points.shape != (n * n, 5) or not np.isfinite(points).all():
        raise ValueError(f"invalid {n}x{n} control grid: {path}")
    return data, points


def font(size=22):
    try:
        return ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", size)
    except OSError:
        return ImageFont.load_default()


def label(draw, xy, text, size=22):
    f = font(size)
    box = draw.textbbox(xy, text, font=f)
    draw.rectangle((box[0] - 6, box[1] - 4, box[2] + 6, box[3] + 4), fill=(0, 0, 0))
    draw.text(xy, text, fill="white", font=f)


def offon_subtitle(max_height_delta, max_screen_delta):
    if max_height_delta == 0:
        return "Identical camera | identical pixel geometry | no OFF/ON reprojection"
    return (f"Same world camera; ON terrain re-referenced by {max_height_delta:g} game units | "
            f"screen positions within {max_screen_delta:.4f} px | no OFF/ON reprojection")


def create(args):
    paths = {name: Path(getattr(args, name)) for name in ("off_frame", "on_frame", "off_grid", "on_grid", "ortho")}
    out = Path(args.out)
    if out.exists():
        raise ValueError(f"refusing existing output root: {out}")

    off = Image.open(paths["off_frame"]).convert("RGB")
    on = Image.open(paths["on_frame"]).convert("RGB")
    if off.size != on.size:
        raise ValueError("OFF/ON frame dimensions differ")
    og, op = load_grid(paths["off_grid"])
    ng, npnt = load_grid(paths["on_grid"])
    if og.get("n") != ng.get("n"):
        raise ValueError("OFF/ON control-grid n differs")
    n = int(og["n"])
    # Columns: u, v, sx, sy, z. The water opt-in may re-reference the vertical
    # origin of the ON package, so only screen positions must agree.
    screen_tolerance = 0.01
    screen_delta = np.maximum(np.abs(op[:, 2] - npnt[:, 2]), np.abs(op[:, 3] - npnt[:, 3]))
    over = int((screen_delta > screen_tolerance + 1e-9).sum())
    if over:
        raise ValueError(f"OFF/ON control-grid screen positions differ by more than 0.01 px at {over} points")
    max_screen_delta = float(screen_delta.max())
    max_height_delta = float(np.abs(op[:, 4] - npnt[:, 4]).max())
    h, w = off.height, off.width

    # Screen positions agree within 0.01 px; heights may differ when the water
    # opt-in re-references the vertical origin. The difference is explicitly
    # amplified using the same global RGB scale for all channels.
    a, b = np.asarray(off, dtype=np.int16), np.asarray(on, dtype=np.int16)
    delta = np.abs(a - b)
    peak = int(delta.max())
    amp = 1 if peak == 0 else min(8, max(1, int(np.ceil(255 / peak))))
    diff = np.clip(delta * amp, 0, 255).astype(np.uint8)
    panels = [off, on, Image.fromarray(diff)]
    panel_w = 800
    panel_h = round(h * panel_w / w)
    top, gutter = 90, 12
    canvas = Image.new("RGB", (3 * panel_w + 4 * gutter, panel_h + top + gutter), (22, 22, 22))
    draw = ImageDraw.Draw(canvas)
    titles = ["Installed Generals | water OFF", "Installed Generals | water ON",
              f"Absolute difference | {'amplified x' + str(amp) if amp > 1 else 'not amplified'}"]
    for i, (im, title) in enumerate(zip(panels, titles)):
        x = gutter + i * (panel_w + gutter)
        canvas.paste(im.resize((panel_w, panel_h), Image.Resampling.LANCZOS), (x, top))
        label(draw, (x + 8, 8), title, 20)
    label(draw, (gutter, 57), offon_subtitle(max_height_delta, max_screen_delta), 19)

    out.mkdir(parents=True)
    candidate = out / "candidate"
    candidate.mkdir()
    offon_path = candidate / "off-on.png"
    canvas.save(offon_path, optimize=True)

    # Crop the pinned 5500x5500 aerial window and derive the installed view from
    # the supplied ground-referenced grid, never from camera corners.
    from osgeo import gdal
    ds = gdal.Open(str(paths["ortho"]))
    if ds is None:
        raise ValueError(f"cannot open ortho raster: {paths['ortho']}")
    aerial = np.stack([ds.GetRasterBand(i).ReadAsArray(23, 375, 5500, 5500)
                       for i in (1, 2, 3)], axis=0)
    aerial = np.moveaxis(aerial, 0, -1)
    if aerial.dtype != np.uint8:
        aerial = np.clip(aerial, 0, 255).astype(np.uint8)
    size = min(1100, max(256, w))
    aerial_im = Image.fromarray(aerial, "RGB").resize((size, size), Image.Resampling.LANCZOS)
    points = npnt.reshape(n, n, 5)
    sx, sy = points[:, :, 2], points[:, :, 3]
    xs, ys = np.meshgrid(np.arange(size) + .5, np.arange(size) + .5)
    u, v = xs / size, 1 - ys / size
    fi, fj = u * (n - 1), (1 - v) * (n - 1)
    i0, j0 = np.clip(np.floor(fi).astype(int), 0, n - 2), np.clip(np.floor(fj).astype(int), 0, n - 2)
    ti, tj = fi - i0, fj - j0

    def interp(g):
        return ((1 - tj) * ((1 - ti) * g[j0, i0] + ti * g[j0, i0 + 1]) +
                tj * ((1 - ti) * g[j0 + 1, i0] + ti * g[j0 + 1, i0 + 1]))

    px, py = interp(sx), interp(sy)
    fx, fy = px - .5, py - .5
    x0, y0 = np.floor(fx).astype(int), np.floor(fy).astype(int)
    ax, ay = (fx - x0)[..., None], (fy - y0)[..., None]
    inside = (fx >= -.5) & (fx <= w - .5) & (fy >= -.5) & (fy <= h - .5)
    x0c, x1c = np.clip(x0, 0, w - 1), np.clip(x0 + 1, 0, w - 1)
    y0c, y1c = np.clip(y0, 0, h - 1), np.clip(y0 + 1, 0, h - 1)
    frame = np.asarray(on, dtype=float)
    topv = frame[y0c, x0c] * (1 - ax) + frame[y0c, x1c] * ax
    botv = frame[y1c, x0c] * (1 - ax) + frame[y1c, x1c] * ax
    warped = topv * (1 - ay) + botv * ay
    warped[~inside] = (30, 30, 30)
    installed = Image.fromarray(np.clip(warped, 0, 255).astype(np.uint8))
    header, gap = 100, 10
    comp = Image.new("RGB", (size * 2 + gap, size + header), (22, 22, 22))
    comp.paste(aerial_im, (0, header))
    comp.paste(installed, (size + gap, header))
    d = ImageDraw.Draw(comp)
    label(d, (8, 8), "2022 IGN BD ORTHO | north-up full extent", 18)
    label(d, (size + gap + 8, 8), "Installed Generals water ON | grid-derived north-up", 18)
    label(d, (8, 48), "Parallax/relief not corrected | 2022 ortho vs 2024-11-30 LiDAR", 18)
    aerial_path = candidate / "aerial-on.png"
    comp.save(aerial_path, optimize=True)

    outputs = (offon_path, aerial_path)
    receipt = {
        "status": "candidate only, not accepted evidence",
        "inputs": {k: {"path": str(v), "sha256": sha(v)} for k, v in paths.items()},
        "outputs": {p.name: {"path": str(p), "sha256": sha(p), "dimensions": _dimensions(p),
                              "bytes": p.stat().st_size} for p in outputs},
        "cameraGrid": {"offOnDimensionsEqual": True,
                       "gridPointsEqual": bool(np.array_equal(op, npnt)),
                       "gridScreenPositionsWithinTolerance": True,
                       "gridN": n, "offGridSha256": sha(paths["off_grid"]),
                       "onGridSha256": sha(paths["on_grid"]),
                       "screenPositionTolerancePixels": screen_tolerance,
                       "maxScreenPositionDifferencePixels": max_screen_delta,
                       "maxHeightDifferenceGameUnits": max_height_delta,
                       "comparison": "screen positions compared within 0.01 px; heights may differ when the water opt-in re-references the vertical origin; the ON grid drives the warp"},
        "difference": {"absolute": True, "amplified": amp > 1, "factor": amp,
                       "panelLabel": f"Absolute difference | {'amplified x' + str(amp) if amp > 1 else 'not amplified'}",
                       "sharedScale": "single global maximum absolute RGB delta"},
        "aerialComparison": {"insideFrameCoverageFraction": float(inside.mean()),
                             "resampling": "33x33 ground-referenced sx/sy bilinear interpolation; grid rows are north-to-south (row 0 north, row 32 south), selected by fj=(1-v)*(n-1); then bilinear RGB sampling",
                             "ortho": "EPSG:32631 pixel window x=23,y=375,w=h=5500, rendered north-up full extent"},
        "caveats": ["Water levels are provisional rendering estimates, not survey truth.",
                    "No terrain grading claim beyond the installed test package evidence.",
                    "2022 ortho and 2024-11-30 LiDAR are not contemporaneous.",
                    "No independent per-reach gauges.",
                    "Shoreline classifier land-FPR gate failed; no shoreline accuracy claim.",
                    "Aerial comparison is exploratory; parallax and relief are not corrected.",
                    "Candidate media only; independent vision review required."]
    }
    receipt_path = candidate / "receipt.json"
    receipt_path.write_text(json.dumps(receipt, indent=2, sort_keys=True) + "\n")
    if any(p.stat().st_size >= 20_000_000 for p in outputs):
        raise ValueError("candidate PNG exceeds 20 MB")
    return receipt_path


def _dimensions(path):
    with Image.open(path) as image:
        return list(image.size)


def main():
    parser = argparse.ArgumentParser()
    for arg in ("off-frame", "on-frame", "off-grid", "on-grid", "ortho", "out"):
        parser.add_argument("--" + arg, required=True)
    args = parser.parse_args()
    try:
        print(create(args))
    except Exception as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    main()
