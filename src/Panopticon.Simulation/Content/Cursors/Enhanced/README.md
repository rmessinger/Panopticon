# Enhanced cursor set

Author: Panopticon contributors.
License: GPL-3.0, see [LICENSE.md](../../../../../LICENSE.md).

All artwork is original geometry authored for Panopticon. It uses only SVG primitives (`polygon`, `polyline`, `path`, `rect`, `circle`, `ellipse`, `line`) and does not reproduce any third-party cursor set.

## Contents

| Path | Role |
|---|---|
| `svg/*.svg` | 21 source files, 64x64 `viewBox`. Total under 50,000 bytes. |
| `*.ani` | 28 generated cursor files. Do not edit by hand. |
| `README.md` | This file. |

Each source file starts with the copyright header required by the license:

```xml
<!-- Copyright (c) Panopticon contributors. Licensed under GPL-3.0 (see LICENSE.md). -->
```

## Build

Entry point: `scripts/build-enhanced-cursors.py` (repository root).

```sh
python3 scripts/build-enhanced-cursors.py                 # writes the 28 .ani files
python3 scripts/build-enhanced-cursors.py --check         # also builds a second time and compares every output
python3 scripts/build-enhanced-cursors.py --out-dir DIR   # writes to DIR instead
```

Dependencies: Python 3, Pillow, PyGObject with the GdkPixbuf SVG loader (librsvg).

Pipeline: each frame is rasterized at 256 px (4x supersampling), scroll variants are rotated about the canvas centre, a drop shadow is added, and the result is downscaled with LANCZOS to 32, 48, and 64 px PNG sub-images. Output is deterministic: the same sources produce byte-identical `.ani` files.

## File format

Each `.ani` is a RIFF `ACON` with an `anih` header, an optional `rate` and `seq ` pair for animated cursors, and a `LIST/fram` of `icon` chunks. Each `icon` is a CUR directory with three PNG sub-images (32, 48, and 64 px). Hotspots scale from the 64-unit viewBox as `floor(hotspot * size / 64)`.

Animation attribute: `bfAttributes` is 3 when `seq ` is present and 1 otherwise. `DefaultFrameDisplayRate` is 10. Rates are in jiffies (1/60 s).

Animated sequences are palindromic. Frames are ordered `0 .. N-1 .. 1`, so a cursor with N unique frames has a sequence length of `2 * (N - 1)`.

## Cursor table

Hotspot values are `(x, y)` pixels at each output size. Static cursors have one frame. Animated cursors list the unique frame count, the sequence length, and the rate in jiffies per sequence step.

| Cursor | File | Type | Unique frames | Sequence length | Rate (jiffies) | Hotspot 32 | Hotspot 48 | Hotspot 64 |
|---|---|---|---|---|---|---|---|---|
| pointer | `pointer.ani` | static | 1 | 0 | n/a | (4,3) | (6,4) | (8,6) |
| scroll0 | `scroll0.ani` | static, East | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |
| scroll1 | `scroll1.ani` | static, SE | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |
| scroll2 | `scroll2.ani` | static, S | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |
| scroll3 | `scroll3.ani` | static, SW | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |
| scroll4 | `scroll4.ani` | static, W | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |
| scroll5 | `scroll5.ani` | static, NW | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |
| scroll6 | `scroll6.ani` | static, N | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |
| scroll7 | `scroll7.ani` | static, NE | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |
| select | `select.ani` | animated | 5 | 8 | 14, then 4 x 7 | (16,16) | (24,24) | (32,32) |
| move | `move.ani` | animated | 5 | 8 | 4 | (16,16) | (24,24) | (32,32) |
| no-action | `no-action.ani` | static | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |
| attack | `attack.ani` | animated | 5 | 8 | 4 | (16,16) | (24,24) | (32,32) |
| attack-move | `attack-move.ani` | animated | 5 | 8 | 4 | (16,16) | (24,24) | (32,32) |
| force-attack | `force-attack.ani` | animated | 5 | 8 | 4 | (16,16) | (24,24) | (32,32) |
| guard | `guard.ani` | animated | 4 | 6 | 6 | (16,16) | (24,24) | (32,32) |
| enter | `enter.ani` | animated | 4 | 6 | 5 | (16,16) | (24,24) | (32,32) |
| repair | `repair.ani` | animated | 5 | 8 | 4 | (6,6) | (9,9) | (12,12) |
| capture | `capture.ani` | animated | 4 | 6 | 6 | (16,16) | (24,24) | (32,32) |
| gather | `gather.ani` | animated | 4 | 6 | 6 | (16,16) | (24,24) | (32,32) |
| sell | `sell.ani` | static | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |
| rally | `rally.ani` | animated | 5 | 8 | 5 | (16,24) | (24,36) | (32,48) |
| waypoint | `waypoint.ani` | animated | 4 | 6 | 6 | (16,16) | (24,24) | (32,32) |
| place-valid | `place-valid.ani` | static | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |
| place-invalid | `place-invalid.ani` | static | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |
| ability-valid | `ability-valid.ani` | animated | 5 | 8 | 4 | (16,16) | (24,24) | (32,32) |
| ability-invalid | `ability-invalid.ani` | static | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |
| minimap | `minimap.ani` | static | 1 | 0 | n/a | (16,16) | (24,24) | (32,32) |

Scroll cursors are one source (`svg/scroll.svg`) rotated clockwise in 45 degree steps about the canvas centre. `scroll0` points East and the index increases clockwise.

The `repair` hotspot marks the upper-left jaw opening and rocks about that point. The `rally` hotspot marks the base of the flag inside the ground ring.
