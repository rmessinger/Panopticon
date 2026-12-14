#!/usr/bin/env python3
"""Build the Enhanced cursor set: 28 multi-size .ani files from 21 SVG sources.

Copyright (c) Panopticon contributors. Licensed under GPL-3.0 (see LICENSE.md).

Usage:
    python3 scripts/build-enhanced-cursors.py [--out-dir DIR] [--svg-dir DIR] [--check]

Options:
    --out-dir DIR  Output directory for the .ani files.
                   Default: src/Panopticon.Simulation/Content/Cursors/Enhanced
    --svg-dir DIR  Directory with the SVG sources. Default: <out-dir default>/svg
    --check        Build a second time into a temporary directory and require all
                   outputs to be byte-identical to the first build.

Pipeline per frame: librsvg renders the SVG at 256 px (4x supersampling), the scroll
variants rotate the raster clockwise about the canvas centre, a drop shadow is added,
and LANCZOS downsamples to 32, 48, and 64 px PNG sub-images.
"""

import argparse
import io
import math
import os
import shutil
import struct
import sys
import tempfile
from pathlib import Path

import gi

gi.require_version("GdkPixbuf", "2.0")
from gi.repository import GdkPixbuf  # noqa: E402
from PIL import Image, ImageFilter  # noqa: E402

REPO = Path(__file__).resolve().parent.parent
DEFAULT_OUT = REPO / "src/Panopticon.Simulation/Content/Cursors/Enhanced"

COPYRIGHT = "<!-- Copyright (c) Panopticon contributors. Licensed under GPL-3.0 (see LICENSE.md). -->"
SIZES = (32, 48, 64)
SUPERSAMPLE = 256
SVG_BYTE_LIMIT = 50_000
SHADOW_OFFSET = 6  # 1.5 viewBox units at 4x
SHADOW_BLUR = 3
SHADOW_OPACITY = 0.5
SHADOW_RGB = (5, 8, 16)
SCROLL_STEP_DEG = 45
CANVAS = 64

DEFAULT_RATE = 4

# Entry: output name, SVG stem, scroll index (or None), hotspot in 64-unit viewBox,
# animation spec (or None), and jiffy rates per seq entry (animated only).
# Animation spec keys: mode (scale | translate | rotate), frames (unique frames),
# pivot (rotate/scale centre in viewBox units), amp (scale factor delta, degrees,
# or unused), vec (translate displacement at full phase), rate (jiffies per step).
ANIM_SPECS = {
    "select": {"mode": "scale", "frames": 5, "pivot": (32, 32), "amp": -0.12, "rate": 4, "first_rate": 14},
    "move": {"mode": "scale", "frames": 5, "pivot": (32, 32), "amp": -0.18, "rate": 4},
    "attack": {"mode": "scale", "frames": 5, "pivot": (32, 32), "amp": -0.10, "rate": 4},
    "attack-move": {"mode": "scale", "frames": 5, "pivot": (32, 32), "amp": 0.08, "rate": 4},
    "force-attack": {"mode": "scale", "frames": 5, "pivot": (32, 32), "amp": 0.10, "rate": 4},
    "guard": {"mode": "scale", "frames": 4, "pivot": (32, 32), "amp": 0.05, "rate": 6},
    "enter": {"mode": "translate", "frames": 4, "vec": (6, 0), "rate": 5},
    "repair": {"mode": "rotate", "frames": 5, "pivot": (12, 12), "amp": 8, "rate": 4},
    "capture": {"mode": "rotate", "frames": 4, "pivot": (19.5, 19), "amp": 6, "rate": 6},
    "gather": {"mode": "translate", "frames": 4, "vec": (0, -6), "rate": 6},
    "rally": {"mode": "scale", "frames": 5, "pivot": (32, 48), "amp": 0.08, "rate": 5},
    "waypoint": {"mode": "translate", "frames": 4, "vec": (4.2, -4.2), "rate": 6},
    "ability-valid": {"mode": "scale", "frames": 5, "pivot": (32, 32), "amp": 0.06, "rate": 4},
}

STATIC_ENTRIES = [
    # (output name, svg stem, hotspot)
    ("pointer", "pointer", (8, 6)),
    ("no-action", "no-action", (32, 32)),
    ("sell", "sell", (32, 32)),
    ("place-valid", "place-valid", (32, 32)),
    ("place-invalid", "place-invalid", (32, 32)),
    ("ability-invalid", "ability-invalid", (32, 32)),
    ("minimap", "minimap", (32, 32)),
]

ANIMATED_ENTRIES = [
    # (output name, svg stem, hotspot)
    ("select", "select", (32, 32)),
    ("move", "move", (32, 32)),
    ("attack", "attack", (32, 32)),
    ("attack-move", "attack-move", (32, 32)),
    ("force-attack", "force-attack", (32, 32)),
    ("guard", "guard", (32, 32)),
    ("enter", "enter", (32, 32)),
    ("repair", "repair", (12, 12)),
    ("capture", "capture", (32, 32)),
    ("gather", "gather", (32, 32)),
    ("rally", "rally", (32, 48)),
    ("waypoint", "waypoint", (32, 32)),
    ("ability-valid", "ability-valid", (32, 32)),
]

SCROLL_HOTSPOT = (32, 32)


def build_entries():
    """Return the full entry list in fixed output order (28 entries)."""
    entries = []
    for name, stem, hotspot in STATIC_ENTRIES:
        entries.append({"name": name, "stem": stem, "scroll": None, "hotspot": hotspot, "anim": None})
    for k in range(8):
        entries.append({"name": f"scroll{k}", "stem": "scroll", "scroll": k, "hotspot": SCROLL_HOTSPOT, "anim": None})
    for name, stem, hotspot in ANIMATED_ENTRIES:
        entries.append({"name": name, "stem": stem, "scroll": None, "hotspot": hotspot, "anim": ANIM_SPECS[name]})
    return entries


def phase_period(frames):
    """Palindromic sequence 0..N-1..1 has period 2*(N-1)."""
    return 2 * (frames - 1)


def sequence_for(frames):
    return list(range(frames)) + list(range(frames - 2, 0, -1))


def rates_for(name, spec):
    seq_len = len(sequence_for(spec["frames"]))
    rates = [spec["rate"]] * seq_len
    if "first_rate" in spec:
        rates[0] = spec["first_rate"]
    return rates


def anim_transform(spec, k):
    """Transform attribute for unique frame k of an animated cursor."""
    period = phase_period(spec["frames"])
    mode = spec["mode"]
    if mode == "scale":
        px, py = spec["pivot"]
        v = (1 - math.cos(2 * math.pi * k / period)) / 2
        s = 1 + spec["amp"] * v
        return f"translate({px} {py}) scale({s:.4f}) translate({-px} {-py})"
    if mode == "translate":
        v = (1 - math.cos(2 * math.pi * k / period)) / 2
        dx, dy = spec["vec"]
        return f"translate({dx * v:.4f} {dy * v:.4f})"
    if mode == "rotate":
        px, py = spec["pivot"]
        angle = spec["amp"] * math.cos(2 * math.pi * k / period)
        return f"rotate({angle:.4f} {px} {py})"
    raise ValueError(f"unknown animation mode: {mode}")


def load_svg_text(svg_dir, stem):
    path = Path(svg_dir) / f"{stem}.svg"
    text = path.read_text(encoding="utf-8")
    if not text.startswith(COPYRIGHT):
        raise ValueError(f"{path}: missing required copyright header")
    return text


def render_svg(svg_text, scratch_dir):
    """Rasterize SVG text at SUPERSAMPLE x SUPERSAMPLE into an RGBA PIL image."""
    svg_path = os.path.join(scratch_dir, "frame.svg")
    with open(svg_path, "wb") as handle:
        handle.write(svg_text.encode("utf-8"))
    pixbuf = GdkPixbuf.Pixbuf.new_from_file_at_size(svg_path, SUPERSAMPLE, SUPERSAMPLE)
    if pixbuf.get_width() != SUPERSAMPLE or pixbuf.get_height() != SUPERSAMPLE:
        raise RuntimeError(f"unexpected rasterized size {pixbuf.get_width()}x{pixbuf.get_height()}")
    if pixbuf.get_n_channels() != 4:
        raise RuntimeError("rasterized SVG lacks an alpha channel")
    data = pixbuf.get_pixels()
    return Image.frombuffer("RGBA", (SUPERSAMPLE, SUPERSAMPLE), data, "raw", "RGBA", pixbuf.get_rowstride(), 1).copy()


def add_drop_shadow(img):
    alpha = img.getchannel("A")
    shifted = Image.new("L", img.size, 0)
    shifted.paste(alpha, (SHADOW_OFFSET, SHADOW_OFFSET))
    blurred = shifted.filter(ImageFilter.GaussianBlur(SHADOW_BLUR))
    shadow_alpha = blurred.point(lambda a: int(a * SHADOW_OPACITY))
    shadow = Image.new("RGBA", img.size, SHADOW_RGB + (0,))
    shadow.putalpha(shadow_alpha)
    return Image.alpha_composite(shadow, img)


def encode_png(img):
    buf = io.BytesIO()
    img.save(buf, format="PNG", compress_level=9)
    return buf.getvalue()


def frame_sub_images(raster, hotspot):
    """Return [(size, hot_x, hot_y, png_bytes)] for each size in SIZES."""
    out = []
    for size in SIZES:
        scaled = raster.resize((size, size), Image.LANCZOS)
        hx = int(hotspot[0] * size / CANVAS)
        hy = int(hotspot[1] * size / CANVAS)
        out.append((size, hx, hy, encode_png(scaled)))
    return out


def build_icon_chunk(sub_images):
    """ICO/CUR icon body: CUR directory with PNG sub-images at 32, 48, and 64 px."""
    count = len(sub_images)
    header = struct.pack("<HHH", 0, 2, count)
    offset = 6 + 16 * count
    directory = b""
    payload = b""
    for size, hx, hy, png in sub_images:
        directory += struct.pack("<BBBBHHII", size, size, 0, 0, hx, hy, len(png), offset)
        payload += png
        offset += len(png)
    return header + directory + payload


def riff_chunk(fourcc, body):
    pad = b"\x00" if len(body) % 2 else b""
    return fourcc.encode("ascii") + struct.pack("<I", len(body)) + body + pad


def build_ani(icon_bodies, rates, sequence):
    """Assemble a RIFF ACON file. Static cursors pass one icon body and no rates or sequence."""
    animated = sequence is not None
    frames = len(icon_bodies)
    steps = len(sequence) if animated else frames
    attributes = 3 if animated else 1
    anih = struct.pack("<9I", 36, frames, steps, 0, 0, 32, 1, 10, attributes)
    body = b"ACON" + riff_chunk("anih", anih)
    if animated:
        body += riff_chunk("rate", struct.pack(f"<{len(rates)}I", *rates))
        body += riff_chunk("seq ", struct.pack(f"<{len(sequence)}I", *sequence))
    fram_children = b"".join(riff_chunk("icon", icon) for icon in icon_bodies)
    body += riff_chunk("LIST", b"fram" + fram_children)
    return b"RIFF" + struct.pack("<I", len(body)) + body


def build_entry(entry, svg_dir, scratch_dir):
    stem = entry["stem"]
    base_svg = load_svg_text(svg_dir, stem)
    spec = entry["anim"]
    if spec is None:
        frame_texts = [base_svg]
    else:
        if base_svg.count('<g id="anim">') != 1:
            raise ValueError(f"{stem}.svg: expected exactly one <g id=\"anim\"> group")
        frame_texts = []
        for k in range(spec["frames"]):
            transform = anim_transform(spec, k)
            frame_texts.append(base_svg.replace('<g id="anim">', f'<g id="anim" transform="{transform}">', 1))

    icon_bodies = []
    for text in frame_texts:
        raster = render_svg(text, scratch_dir)
        if entry["scroll"] is not None:
            # PIL rotates counterclockwise for positive angles; clockwise steps are negative.
            raster = raster.rotate(-entry["scroll"] * SCROLL_STEP_DEG, resample=Image.BICUBIC, center=(SUPERSAMPLE / 2, SUPERSAMPLE / 2))
        composed = add_drop_shadow(raster)
        icon_bodies.append(build_icon_chunk(frame_sub_images(composed, entry["hotspot"])))

    if spec is None:
        return build_ani(icon_bodies, rates=None, sequence=None)
    return build_ani(icon_bodies, rates=rates_for(entry["name"], spec), sequence=sequence_for(spec["frames"]))


def build_all(out_dir, svg_dir):
    os.makedirs(out_dir, exist_ok=True)
    results = {}
    with tempfile.TemporaryDirectory(prefix="enhanced-cursors-") as scratch_dir:
        for entry in build_entries():
            data = build_entry(entry, svg_dir, scratch_dir)
            target = os.path.join(out_dir, f"{entry['name']}.ani")
            with open(target, "wb") as handle:
                handle.write(data)
            results[entry["name"]] = data
    return results


def svg_total_bytes(svg_dir):
    files = sorted(Path(svg_dir).glob("*.svg"))
    return sum(f.stat().st_size for f in files), len(files)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--out-dir", default=str(DEFAULT_OUT))
    parser.add_argument("--svg-dir", default=None)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args(argv)

    out_dir = os.path.abspath(args.out_dir)
    svg_dir = os.path.abspath(args.svg_dir) if args.svg_dir else os.path.join(str(DEFAULT_OUT), "svg")

    svg_bytes, svg_count = svg_total_bytes(svg_dir)
    if svg_count != 21:
        print(f"error: expected 21 SVG sources in {svg_dir}, found {svg_count}", file=sys.stderr)
        return 1
    if svg_bytes >= SVG_BYTE_LIMIT:
        print(f"error: SVG total {svg_bytes} bytes is not below {SVG_BYTE_LIMIT}", file=sys.stderr)
        return 1

    first = build_all(out_dir, svg_dir)
    ani_total = sum(len(v) for v in first.values())
    print(f"built {len(first)} .ani files into {out_dir}")
    print(f"svg total: {svg_bytes} bytes across {svg_count} files (limit < {SVG_BYTE_LIMIT})")
    print(f"ani total: {ani_total} bytes")

    if not args.check:
        return 0

    temp_dir = tempfile.mkdtemp(prefix="enhanced-cursors-check-")
    try:
        second = build_all(temp_dir, svg_dir)
        mismatches = []
        for name in sorted(first):
            a = first[name]
            with open(os.path.join(temp_dir, f"{name}.ani"), "rb") as handle:
                b = handle.read()
            if a != b:
                mismatches.append(name)
        identical = len(first) - len(mismatches)
        print(f"determinism: {identical}/{len(first)} files byte-identical on second build")
        if mismatches or len(second) != 28:
            print(f"error: nondeterministic outputs: {mismatches}", file=sys.stderr)
            return 1
    finally:
        shutil.rmtree(temp_dir, ignore_errors=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
