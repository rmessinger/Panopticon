# Deep Dive: Total War: SHOGUN 2 models (C12a, C12b, C12c)

> Expands phases C12a through C12c of [Track C: External Models & Animations](../track-c-external-assets.md).
>
> Audience: human design for reading Total War: SHOGUN 2 Complete Edition packs and importing
> static models, composite soldier parts, and battle animations through the C1-C3 contracts.

Purpose: add the Warscape-era Total War family next to the [C9](c9-total-war-3k-models.md)
THREE KINGDOMS family. SHOGUN 2 shares the pack, DB-table, and fragment concepts with C9 but
none of its binary model or clip layouts, so it is a separate phase group that reuses the C9 pack
seam. Its battles are formation-based like C9 and feed the same [Track M](../track-m-mass-battle.md)
and [B5](../track-b-scale.md) consumers.

Facts below were measured on 2026-10-29 against an operator-supplied SHOGUN 2 Complete Edition
install (`shogun2_complete_edition.exe`, 64-bit, DX11 shaders) with temporary Python parsers
outside the repository. Install root: `/mnt/pit2/Network Storage/Transfer/Shogun 2 Complete Edition`.

---

## 1. Scope

C12a supports:

- `PFHs` packs under `data/` with pack types `0x1`, `0x4`, `0x21`, `0x40`, and `0x41`;
- LZ4 block-compressed entries (pack flag `0x20`), exposed with uncompressed entries as a
  read-only, case-insensitive `FileSystem` across packs;
- `db\<table>_tables\<name>` DB tables for the unit-binding subset in section 6, with schemas
  ported from the RPFM SHOGUN 2 schema subset.

C12b supports:

- `RMV2` versions 0, 1, and 2 static models (buildings, ships, artillery, props);
- `VMPF` version 3 `.variant_part_mesh` soldier and horse parts in bind pose;
- the Complete Edition texture sets `texture_basecolor`, `texture_mra`, `texture_normal`, and
  `texture_colour_mask` on C3 metallic-roughness, from DX10 BC1 sRGB, BC3, BC7, and BC7 sRGB DDS,
  with legacy `texture_diffuse` parts as base colour only.

C12c supports:

- version 1 `.anim` clips with their embedded bone tables as runtime bone hierarchies;
- the 53 frame-rate-first `.anim` files (40-byte bone records, section 5);
- `VMPF` skin weights;
- `VRNT` (`.unit_variant`) versions 0 and 2: version 0 uses the 20-byte-header layout (268 of 268
  files parse), version 2 the 24-byte-header layout (974 of 974);
- `.unit_variant` composition: slots, per-slot mesh and texture choices, and a seeded per-soldier
  pick;
- animation tables and battle-configuration fragments binding slots such as `RIDER_COMBAT_READY`
  to weighted clips.

C12 rejects or defers:

- `.rigid_model` (`0x12345678` signature), `.animatable_rigid_model`, and
  `.rigid_model_animation` families: deferred, explicit failure with path;
- `VMPF` versions 0 and 2 (12 files) are not rejected: version 2 holds the horse body proof part,
  and versions 0, 2, and 3 share the header, part, and vertex layouts (section 4 gives the trailer
  differences);
- terrain, vegetation (`.tree_mesh`, `.tree_list`), audio (`.bnk`), and Bink movies;
- rider and mount pairing on one clip clock, which C9d designs; C12c stops at independent rider
  and horse clips.

## 2. Packs

Header (32 bytes): `PFHs` (`50 46 48 73`), u32 type word, u32 pack-reference count, u32
pack-reference byte size, u32 file count, u32 file-index byte size, u64 timestamp. The type word
holds the base type in its low nibble (Boot 0, Release 1, Patch 2, Mod 3, Movie 4) and flags
above it: `0x20` adds a u32 stored size to each index entry, `0x40` adds a u64 timestamp. The
reference index follows the header, then the file index. Each file index entry is a u64 absolute
data offset, a u32 uncompressed size, the u32 stored size when `0x20` is set, the u64 timestamp
when `0x40` is set, and a NUL-terminated backslash path. Entry data is 16-byte aligned.

Pack references are read as NUL-terminated UTF-8 strings. Every installed pack has zero
references, so that layout is not exercised by real data. In all 15 packs the reference and file
indices end exactly at 32 + reference byte size + file-index byte size, and the last entry ends
exactly at end of file.

Compressed entries are raw LZ4 blocks with no frame header. An entry is compressed when flag
`0x20` is set and its stored size differs from its uncompressed size; equal sizes mean raw bytes.
Every compressed entry in the installed packs decodes to its recorded size.

| Pack | Type word | Files | Compressed | Content |
|---|---|---|---|---|
| `audio.pack` | `0x1` | 32,288 | 0 | Audio, out of scope |
| `boot.pack` | `0x40` | 59 | 0 | Boot textures |
| `bp_orig.pack` | `0x1` | 26 | 0 | Not catalogued |
| `campaign_streaming.pack` | `0x1` | 28 | 0 | Not catalogued |
| `data.pack` | `0x21` | 24,802 | 24,793 | 4,111 `.anim`, 1,228 DB tables, 291 animation `.txt`, 99 RMV2 |
| `data_fots.pack` | `0x1` | 22,024 | 0 | Fall of the Samurai campaign and battle data |
| `local_global.pack` | `0x1` | 154 | 0 | Not catalogued |
| `models.pack` | `0x21` | 10,654 | 10,646 | 2,533 RMV2, 309 `.rigid_model`, 6,394 DDS |
| `models2.pack` | `0x21` | 4,731 | 4,731 | 1,242 `.unit_variant`, 562 `.variant_part_mesh`, 2,756 DDS |
| `movies.pack` | `0x4` | 528 | 0 | Movies, out of scope |
| `movies2.pack` | `0x4` | 138 | 0 | Movies, out of scope |
| `movies_fots.pack` | `0x4` | 31 | 0 | Movies, out of scope |
| `shaders.pack` | `0x41` | 786 | 0 | DX11 shaders |
| `terrain.pack` | `0x21` | 36,085 | 36,084 | 680 RMV2, terrain and vegetation |
| `web_content.pack` | `0x1` | 25,772 | 0 | Not catalogued |

The compressed column totals 76,254 entries across `data`, `models`, `models2`, and `terrain`.

`PFHs` is not the C9 `PFH5` layout: the index carries a u64 offset per entry instead of packing
data back to back, and compression is per entry.

## 3. RMV2 models

Measured 2026-12-21 by `census_rmv2.py` with the scratch walker `rmv2p.py` over all 3,317
`.rigid_model_v2` entries in the 15 packs. Every file walks to exactly its end of file, every
index block ends at its section end, and every index count is a multiple of 3.

| Version | Files | `data`, `models`, `terrain` | Other packs | Example |
|---|---|---|---|---|
| 0 | 65 | 62 | 3 (`bp_orig`) | `rigidmodels\buildings\castle_01_gate\castle_01_gate_piece09_destruct01_gate_closed.rigid_model_v2` |
| 1 | 562 | 561 | 1 (`models2`) | `rigidmodels\buildings\castle_02_keep_01\castle_02_keep_01_piece19_destruct01.rigid_model_v2` |
| 2 | 2,690 | 2,689 | 1 (`data_fots`) | `rigidmodels\artillery\armstrong_gun\armstrong_gun.rigid_model_v2` |

Paths are unique across packs. The earlier counts (62, 561, 2,688) omitted the three
uncatalogued packs, and the version 2 count was one short within the catalogued packs.

File header: 12 bytes, `RMV2`, u32 version, u32 LOD count. LOD count histogram: version 0 has
1 LOD in 60 files and 3 in 5; version 1 has 0 in 3, 1 in 336, 2 in 26, 3 in 196, 4 in 1;
version 2 has 0 in 19, 1 in 711, 2 in 257, 3 in 1,385, 4 in 149, 5 in 169.

LOD table: 20 bytes per LOD in all three versions.

| Offset | Type | Field |
|---|---|---|
| 0 | u32 | mesh count |
| 4 | u32 | total vertex bytes (sum of mesh vertex blocks) |
| 8 | u32 | total index bytes |
| 12 | u32 | first mesh offset, absolute |
| 16 | f32 | LOD distance (Armstrong gun: 100, 400, 1000) |

Versions 1 and 2 only: after the LOD table comes a u32 (0 in all 3,252 files) and a 512-byte
UTF-16LE skeleton name (`armstrong_gun.anim`). LOD 0 first mesh offset equals
12 + 20 x lodCount + 516 in all 3,230 files with LODs. Files with zero LODs end at byte 528.

Version 0: no u32 and no name. LOD 0 first mesh offset equals 12 + 20 x lodCount (castle gate
piece: 32). A 16-byte LOD record does not walk: the first offset is wrong in all 65 version 0
files.

The total vertex and index byte fields match the mesh blocks in every LOD except the 31 bow
wave LODs (`rigidmodels\naval\*\bow_wave.rigid_model_v2`, version 1 and 2), which declare 0
bytes while their single mesh holds 2,592 vertex bytes and 216 index bytes.

Mesh section: common header, material block, vertex block, index block. The next mesh starts
at this mesh offset plus `sectionSize`.

| Offset | Type | Field |
|---|---|---|
| 0 | u16 | material id |
| 2 | u16 | render flags (0 except 14 version 2 meshes) |
| 4 | u32 | section size |
| 8 | u32 | vertex offset, relative to the mesh start |
| 12 | u32 | vertex count |
| 16 | u32 | index offset, relative to the mesh start |
| 20 | u32 | index count |
| 24 | 6 x f32 | bounding box, min xyz then max xyz, model space |

Material block: from offset 48 to the vertex offset.

| Version | Layout |
|---|---|
| 0 | 64-byte model name, 512-byte texture slots, tail |
| 1 | 64-byte model name, 512-byte texture slots, tail |
| 2 | 64-byte shader name (`rigid_default`), 64-byte model name, 512-byte texture slots, tail |

Exceptions: version 0 material 7 is one 512-byte path with no name field. Version 1 and 2
material 14 start with a condition string (`night=on;`). Version 1 material 22 has an empty
block. Version 2 material 22 is a 64-byte shader name only.

Material tails by id (measured). Id, meshes, block bytes, texture slots, tail bytes, and what
the tail holds:

| Version | Id | Meshes | Block bytes | Slots | Tail bytes | Tail content |
|---|---|---|---|---|---|---|
| 0 | 0, 5 | 11 each | 748 | 1 | 172 | 124 bytes of condition text, then 12 f32 of 1.0 |
| 0 | 9, 31 | 41, 1 | 748 | 1 | 172 | 124 zero bytes, then 12 f32 of 1.0 |
| 0 | 10, 12 | 7, 7 | 748 | 1 | 172 | condition text, then 12 f32 of 1.0 |
| 0 | 7 | 15 | 512 | 0 | 0 | none (one path) |
| 1 | 4, 5, 17, 27 | 2, 2, 2, 1 | 1,088 | 2 | 0 | none |
| 1 | 14 | 188 | 128 | 0 | 64 | zero bytes |
| 1 | 15 | 26 | 640 | 1 | 64 | zero bytes |
| 1 | 20 | 24 | 608 | 1 | 32 | f32 values |
| 1 | 21 | 57 | 1,092 | 2 | 4 | i32 bone index |
| 1 | 22 | 19 | 0 | 0 | 0 | bow wave, no block |
| 1 | 26 | 6 | 112 | 0 | 48 | declared vertices, no block |
| 1 | 30 | 1 | 576 | 1 | 0 | none |
| 1 | 32, 37, 38, 40, 41 | 2,723, 380, 24, 85, 14 | 1,088 | 2 | 0 | none |
| 1 | 39 | 6 | 1,600 | 3 | 0 | none |
| 1 | 34, 35, 36 | 104, 1,139, 639 | 1,152 | 2 | 64 | zero bytes, no vertex block |
| 1 | 45 | 110 | 1,036 | 1 | 460 | Lantern light text, no vertex block |
| 1 | 54 | 56 | 1,100 | 2 | 12 | three f32 |
| 2 | 3, 8 | 189, 436 | 576 | 0 | 448 | vertex blocks, grass and tree billboard |
| 2 | 14 | 105 | 192 | 0 | 64 | zero bytes |
| 2 | 15 | 104 | 704 | 1 | 64 | zero bytes |
| 2 | 21 | 1,310 | 1,156 | 2 | 4 | i32 bone index |
| 2 | 22 | 12 | 64 | 0 | 0 | shader name only, bow wave |
| 2 | 26 | 237 | 176 | 0 | 48 | declared vertices, no block |
| 2 | 29, 30 | 6, 6 | 640 | 1 | 0 | none |
| 2 | 33, 37, 38, 41, 52, 53, 58, 61 | 48, 342, 33, 94, 6, 2, 293, 22 | 1,164 | 2 | 12 | three f32 |
| 2 | 40 | 250 | 1,152 | 2 | 0 | none |
| 2 | 43, 44 | 970, 1,322 | 672 | 1 | 32 | f32 values |
| 2 | 45 | 227 | 1,100 | 1 | 460 | declared vertices, no block |
| 2 | 54 | 5,389 | 1,164 | 2 | 12 | three f32 |
| 2 | 55, 56, 57 | 461, 1,685, 650 | 1,228 | 2 | 76 | no vertex block |
| 2 | 59 | 5,990 | 1,668 | 3 | 4 | i32 bone index |
| 2 | 60 | 1 | 1,300 | 2 | 148 | none |
| 2 | 62 | 1,087 | 1,668 | 3 | 4 | i32 bone index (`-1` or other) |

Material tail pivot. Version 1 id 54 and version 2 ids 33, 37, 38, 41, 52, 53, 54, 58, and 61
carry a 12-byte tail of three f32. For these ids, the decoded positions of a mesh match the
header box only after the tail is added to every position. Counts per id (`probe_C2.py`,
`out/probe_C2.txt`, 2026-12-21). Exact and inside are defined in the stride section.

| Version | Id | Meshes | Exact without tail | Exact only with tail | Exact with tail | Inside with tail | Outside without tail | Tail nonzero |
|---|---|---|---|---|---|---|---|---|
| 1 | 54 | 56 | 0 | 17 | 17 | 39 | 56 | 56 |
| 2 | 33 | 48 | 2 | 19 | 21 | 27 | 46 | 46 |
| 2 | 37 | 342 | 0 | 342 | 342 | 0 | 342 | 342 |
| 2 | 38 | 33 | 0 | 30 | 30 | 3 | 32 | 33 |
| 2 | 41 | 94 | 0 | 91 | 91 | 3 | 94 | 94 |
| 2 | 52 | 6 | 0 | 6 | 6 | 0 | 6 | 6 |
| 2 | 53 | 2 | 0 | 2 | 2 | 0 | 2 | 2 |
| 2 | 54 | 5,389 | 33 | 3,325 | 3,358 | 2,031 | 5,190 | 5,364 |
| 2 | 58 | 293 | 55 | 238 | 293 | 0 | 238 | 292 |
| 2 | 61 | 22 | 18 | 4 | 22 | 0 | 4 | 22 |

Rule: the 12-byte tail is a pivot. Its value is added to every decoded position of the mesh
before the box test. Every listed id with a nonzero tail matches its header box with the tail
added. The box test does not check individual vertices. Of the 6,011 stride 32 meshes that are
outside without the tail, 6,010 belong to the ids above (`round2.py`, `out/round2_a.txt`).

Condition text. The condition string is the tail (version 0: first 124 bytes of the 172-byte
tail; versions 1 and 2: the 64-byte tail), decoded as UTF-16LE up to the first NUL
(`round2b.py`, `out/round2b.txt`).

| Version | Id | Meshes | Condition string |
|---|---|---|---|
| 0 | 0 | 11 | `burning=off;` |
| 0 | 5 | 11 | `rain=off;burning=on` |
| 0 | 10 | 7 | `dry=off;rain=off;snow=off;` |
| 0 | 12 | 4 | `dry=off;rain=on;snow=off;` |
| 0 | 12 | 3 | empty |
| 1 | 14 | 188 | empty |
| 2 | 14 | 105 | empty |

Materials 0 and 5 of the castle gate piece (version 0, `rigidmodels\buildings\castle_01_gate\castle_01_gate_piece09`)
share vertex blocks, index blocks, bounding boxes, and texture slots. Id 0 has 11 meshes, all
`burning=off;`. Id 5 has 11 meshes, all `rain=off;burning=on`. Neither string is unconditional,
so id 5 is a condition, not the always case. Id 0 is conditional too. The importer rule for this
pair is not decided here.

Texture slots: slot 0 holds a texture set path with forward slashes. Empty slots are zero.
Measured: the Armstrong gun uses slot 0 `rigidmodels/artillery/textures/armstrong_gun` on
every mesh, slot 1 is empty. The castle gate uses `rigidmodels/buildings/textures/castle_01b`.
Renderable textured ids (slot 0 holds a path and the mesh has vertices): version 1 ids 4, 5, 17,
20, 21, 27, 32, 37 to 41, 54; version 2 ids 15 (3 meshes only), 21, 33, 37, 38, 40, 41, 43, 44,
52, 53, 54, 58, 59, 60, 61, 62; version 0 ids 0, 5, 7. Ids with vertices and no path: version 1
14, 15, 22, 30; version 2 3, 8, 14, 15, 22, 29, 30, 40. Ids with no vertex block: version 0 9,
10, 12, 31; version 1 34, 35, 36; version 2 55, 56, 57.

Vertex stride. Meshes with a vertex block, by stride. Each layout is checked by decoding the
positions and comparing the min and max with the bounding box within half-float tolerance
(2^-10 of the box extent, plus 0.001). Byte vectors use `b / 255 x 2 - 1` in z, y, x order;
the literal x, y, z reading agreed with the geometric normal in 72% of triangles, the reversed
reading in 100% (`winding2.py`, armstrong_gun barrel).

Exact and inside. Tolerance per axis is 2^-10 times max(|bound|, 1), plus 0.001. Exact: the
decoded minimum and maximum both match the header box faces within the tolerance. Inside: every
decoded position lies within the header box expanded by the tolerance, and the box is not exact.
Outside: neither. Where a 12-byte material tail applies, the pivot (material tail section) is added
before the test.

| Stride | Meshes | Layout by byte offset | Checks (2026-12-21) |
|---|---|---|---|
| 12 | 420 (version 1: 214, version 2: 206) | 0 to 7 half4 position (w scales xyz when nonzero); 8 to 11 half2 uv | 420 of 420 boxes exact |
| 16 | 3 (version 2, id 14) | 0 to 7 half4 position; 8 to 15 not decoded | 3 of 3 boxes exact |
| 24 | 31 (bow wave, ids 22) | 0 to 7 half4 first position; 8 to 15 half4 second position; 16 to 19 half2 uv and 20 to 23 f32, not checked | 31 of 31 boxes exact using bytes 8 to 15; first position inside box |
| 28 | 638 | Three layouts. Grass (id 3): byte vectors at 16 and 20 are unit length in every vertex, the vector at 12 is not. Tree billboard (id 8): half3 at 8 is unit length in every vertex. Flags (ids 29, 30): half2 uv at 8, byte vectors at 12, 16, 20 | 638 of 638 boxes exact |
| 32 | 17,079 (version 1: 3,299, version 2: 13,780) | 0 to 7 half4 position; 8 to 11 half2 uv; 12 to 15 half2 uv2; 16 normal; 20 tangent; 24 binormal; 28 colour, 4 bytes | Without pivot: 4,450 exact, 6,618 inside, 6,011 outside. With pivot on meshes that have a 12-byte tail: 8,525 exact, 8,554 inside, 0 outside. Normal unit in 99.97% of vertices, tangent 95.8%, binormal 92.4% |
| 40 | 1,087 (version 2, id 62; all in `rigidmodels\naval`, largest depth-3 folders `nihon_maru` 120, `o_ataka_bune` 91, `siege_tower_bune` 75) | 0 to 7 half4 position (w = 1, constant); 8 to 15 not a position (values -12.6 to 79.4), not decoded; 16 to 19 half2, first -2.85 to 6.25, second -0.28 to 1.17 (tile range, uv candidate); 20 to 22 normal, 23 zero; 24 to 26 tangent, 27 zero; 28 to 30 binormal, 31 zero; 32 to 34 is 255 in 1,078 meshes, 35 constant in 1,059 (colour candidate); 36 to 39 zero in all meshes | 1,087 of 1,087 pass (525 exact, 562 inside). Normal unit 99.99%, tangent and binormal 98.1%. Bytes 16 to 19 are the only uv candidate: every vertex lies in [0,1] in 721 meshes only. Bytes 22, 26, 30 are the third bytes of 3-byte vectors, not floats. Two uv sets: not established |
| 44 | 75 (version 0: 22, version 1: 53; `rigidmodels\campaignbuildings` 46, `rigidmodels\buildings` 28, `rigidmodels\skybox` 1) | 0 to 11 f32 x3 position; 12 f32 uv u, range -0.105 to 1.041, in [0,1] for 26 meshes; 16 f32 uv v, range 0 to 1, in [0,1] for all 75; 20 to 27 f32 x2 uv2, zero in all 75 meshes; 28 to 30 normal, 31 zero; 32 to 34 tangent, 35 zero; 36 to 38 binormal, 39 zero; 40 to 43 colour | 75 of 75 exact. Normal unit 100%, tangent and binormal 97.7%. No second uv set: uv2 is zero |
| 52 | 2,331 (version 0: 15, version 1: 24, version 2: 2,292; all version 2 in `battleterrain\vegetation\climate`) | 0 to 7 half4 position (w = 1, constant); 8 to 13 half3 normal, 14 zero; 16 to 21 half3 tangent, 22 zero; 24 to 29 half3 binormal, 30 zero; 32 to 35 half2 uv, first -4.16 to 5.0, second -17.39 to 4.83 (tile range, in [0,1] for 820 and 648 meshes); 36 to 51 eight half values, each in [0,1] in all 2,292 meshes: halves at 40 and 42 take only 0 and 1, the other six vary; byte 40 is zero in all meshes | 2,331 of 2,331 exact. Normal unit 99.98%, tangent and binormal 99.95%. Two uv sets: not established (36 to 51 may be a second uv set or colour) |

Vertices with a 4th byte above 0 in byte vectors: the 4th byte is 0 or 255 in all stride 28, 44,
and 52 vectors. In version 1 material 40 binormals it is above 0 in 25,952 vertices, and the
scaled vector is unit length in 290 of 50,946 vertices. The W scale rule is not confirmed for
that mesh.

Stride 0 (declared vertices, no block): version 1 116 meshes, version 2 464 meshes (bow wave
ids 26 and 45). No vertex block: version 0 56, version 1 1,882, version 2 2,796 meshes.

Mesh totals: 93 (version 0), 5,608 (version 1), 21,277 (version 2), 26,978 in all.

Index block: u16, index count multiple of 3 in every mesh, every index below the vertex count.

Failures: none after the walker was corrected. The first pass failed for 65 version 0 files
(16-byte LOD record) and for 22 zero-LOD files (walker end check). No file fails the walk.

Largest mesh: 56,019 vertices (`rigidmodels\buildings\fmv_castle_01_keep_01\fmv_castle_01_keep_01_piece01_destruct01.rigid_model_v2`,
version 1, LOD 0, id 32). No RMV2 mesh exceeds 65,535 vertices.

Files over 3 MB: 30 (22 version 2, 8 version 1), all sampled. The largest is
`rigidmodels\buildings\cinematics_win_scene_buildings\cinematics_win_scene_buildings_piece01_destruct01.rigid_model_v2`
at 10,613,112 bytes (version 1, 20 meshes, 311,466 vertices).

Model space: left-handed, Y-up, metres (units inferred, no unit field).

Handedness. World positions at frame 0 (parent x local, `probe_A.py`, `out/probe_A.txt`,
2026-12-21). Both characters face +z: the man's toe bones (16, 19) are at z 0.137 and the foot
bones (12, 13) at z -0.035; the horse's head bone (30) is at z 1.107 and its tail bone (24) at
z -1.695. In both, Left bones sit at negative x and Right bones at positive x.

| Clip | Bone (index) | x | y | z |
|---|---|---|---|---|
| man | LeftUpLeg (5) | -0.0970 | 0.9589 | 0.0063 |
| man | RightUpLeg (6) | 0.0965 | 0.9589 | 0.0063 |
| man | LeftArm (22) | -0.1820 | 1.4054 | 0.0135 |
| man | RightArm (23) | 0.1820 | 1.4054 | 0.0135 |
| man | Left_Brow (27) | -0.0170 | 1.6472 | 0.0637 |
| man | Right_Brow (30) | 0.0167 | 1.6472 | 0.0637 |
| man | Left_Mouth (28) | -0.0050 | 1.5575 | 0.0836 |
| man | Right_Mouth (31) | 0.0048 | 1.5575 | 0.0836 |
| man | LeftToeBase (16) | -0.1107 | 0.0251 | 0.1372 |
| man | RightToeBase (19) | 0.1102 | 0.0251 | 0.1372 |
| horse | LeftUpLeg (1) | -0.1683 | 1.6580 | -0.6465 |
| horse | RightUpLeg (2) | 0.1683 | 1.6580 | -0.6465 |
| horse | LeftForearm (31) | -0.1190 | 0.6656 | 0.6612 |
| horse | RightForearm (32) | 0.1171 | 0.6657 | 0.6616 |
| horse | LeftEar (34) | -0.0955 | 2.4275 | 1.2453 |
| horse | RightEar (36) | 0.0955 | 2.4275 | 1.2453 |

In a right-handed Y-up space, a character facing +z has its left side at +x (left = up x forward).
The Left bones sit at -x, so the space is left-handed. This relies on the bone names being
anatomical.

Evidence:

| Evidence | Measurement | Reading |
|---|---|---|
| Horse body, skinned (`horse_base.anim` frame 0) | x -0.368 to 0.368, y -0.004 to 2.671, z -2.043 to 1.701 | Longest span z (3.74), height y (2.68): forward axis z, up axis y |
| Ashigaru head, skinned (`shogun2_tpose.anim` frame 0) | x -0.093 to 0.093, y 1.395 to 1.757, z -0.051 to 0.169 | Centre about 1.58 along y, near 0 along x and z |
| Keeps and towers (174 files) | Tallest along y in 143, along z in 29, along x in 2 | Tallest along y |
| Buildings (1,019 files) | Minimum along y within 0.5 of 0 in 60%; along x 13%; along z 15% | Base on the y plane |
| Battleterrain trees and shrubs (619 files) | Minimum along y within 0.5 of 0 in 83%; along x 2%; along z 3% | Base on the y plane, tallest along y in 329 |
| Cloud cards (`cloudcard_a` to `_d`) | Extents x 200 to 400, y 200, z 0 | Upright billboards in Y-up |

Files whose base lies on the z plane but not the y plane (22 files): mostly flat planes and
cards (cloud cards, flags, effects). `rigidmodels\buildings\paddy_field_a\paddy_field_a_piece01_destruct01.rigid_model_v2`
has its base on z = 0 with extents x 97, y 27, z 150. Its orientation is not settled by
these measurements. No file shows a complete Z-up set.

Winding: front faces are counter-clockwise. Stored normals point outward, and the geometric
normal of each triangle (cross product of edges 1 to 0 and 2 to 0) agrees in sign with the
stored normal of its first vertex in 100% of triangles of `barrel_lod01` (1,094 triangles),
`bits_lod01` (4,080), and the left wheel (528).

Import census (WI-C12b-03). `Shogun2Rmv2Tests` reads all 3,317 `.rigid_model_v2` entries (versions 0, 1, and 2: 65, 562, and 2,690) and imports LOD 0 of each with `Rmv2ModelImporter`. 3,140 files import, and 665 of them skip meshes: 1,720 with no geometry, 306 with an unsupported vertex layout, and 67 duplicates. 177 files fail: 22 with no LODs and 155 with no importable LOD 0 mesh (grass with stride 28 and id 3, empty decals, bow waves with stride 24, and declared-only meshes with stride 0 and id 26). The largest imported mesh has 56,019 vertices. Stored-normal agreement over the imported triangles is 98.91% for stride 32, 99.87% for stride 40, and 99.85% for stride 44. For stride 52, the half3 vectors agree in 66.97% of 646,107 triangles when read in stored order (x, y, z) and in 53.55% when reversed (z, y, x), so the stored order is used. A 400-mesh scratch sample gave 66.15% and 52.80%. Neither order reaches the 95% level met by the other strides, so the stride 52 normal orientation is not established.



Bone-bound meshes (WI-C12b-03). A material tail of exactly 4 bytes holds an i32 bone index; 0 or more
sets `Rmv2Mesh.BoneIndex`, and other tails leave it null. Bound vertices are stored in that bone's space,
so the importer poses them with the bone's frame 0 world transform from the clip named by `SkeletonName`,
before the axis conversion. The skeleton name is a full pack path (for example
`rigidmodels\artillery\armstrong_gun\armstrong_gun.anim`), so it is the clip path; a bare name resolves
beside the model. Measured by `/tmp/opencode/c12b/probe/rmv2_pose.py` on the Armstrong gun: unposed, the
source-space box is x -0.848 to 0.848, y -1.878 to 1.202, z -0.997 to 0.717; posed on frame 0, it is
x -0.848 to 0.848, y -0.002 to 1.428, z -1.202 to 1.878, with the 1.43 m wheels on the ground. Census
`/tmp/opencode/c12b/probe/rmv2_pose_census.py`: 130 files have a skeleton name, bone-bound meshes, and the
clip present (version 1: 9, version 2: 121). All pose with every bone index inside the clip's bone table,
and the posed box lands on y = 0 (artillery, ships, gatling gun). The 46 version 1 files under
`rigidmodels\campaignbuildings\` have bound meshes but an empty skeleton name; they import unposed with a
warning. `Shogun2Rmv2Tests` asserts both counts.

## 4. Soldier parts and textures

Measured 2026-12-21 by `vmpf_census.py` with the scratch walker `vmpfp.py` over all 563
`.variant_part_mesh` entries (`models2.pack` 562, `bp_orig.pack` 1). Every file walks to exactly
its end of file. Parts live under `variantmodels\unitparts\<culture>\<slot>\<part>\mesh.variant_part_mesh`
with a sibling `tex\` folder.

| Version | Format 0 (rigid) | Format 1 (skinned) | Format 2 (named) | Files |
|---|---|---|---|---|
| 0 | 0 | 1 | 0 | 1 |
| 2 | 1 | 10 | 0 | 11 |
| 3 | 54 | 484 | 13 | 551 |

Attachment flag set in 63 files, all version 3 format 1. Part count histogram: 1 (136 files),
2 (10), 3 (9), 4 (404), and one file each with 20, 33, 131, and 142 parts. Parameter counts
(floats, vec4): 0, 0 in 551 files; 13, 3 in 6; 9, 2 in 3; and one file each of 33, 3; 31, 3;
15, 3.

Header: 36 bytes.

| Offset | Type | Field |
|---|---|---|
| 0 | char x4 | `VMPF` |
| 4 | u32 | version (0, 2, 3) |
| 8 | u32 | vertex format (0, 1, 2) |
| 12 | u32 | attachment flag |
| 16 | u32 | part count |
| 20 | u32 | total vertices (0 in 2 files) |
| 24 | u32 | total indices (0 in 2 files) |
| 28 | u32 | float parameter count |
| 32 | u32 | vec4 parameter count |

The part sums are authoritative where the header totals are 0 (`campaign_euro_general`, version 2;
horse, version 0).

Part record: u32 vertex count, u32 index count, vertex block, u16 indices. Format 2 prefixes each
part with 276 bytes (80-byte UTF-16 name, i32 bone index, three 64-byte material names).

Vertex format 0 (stride 64, version 3 format 0 measured):

| Offset | Type | Field |
|---|---|---|
| 0 | f32 x3 | position |
| 12 | f32 | w (0 in the sampled file) |
| 16, 20, 24 | 3 bytes each, then 1 zero byte | normal, tangent, binormal (z, y, x order) |
| 28 | f32 x2 | uv |
| 36 | 8 zero bytes | |
| 44 | 4 bytes | colour |
| 48 | 8 zero bytes | |
| 56 | f32 x2 | constant (1, 1) |

Vertex format 1 (stride 48, version 0 stride 40). Measured on the head and horse parts:

| Offset | Type | Field |
|---|---|---|
| 0 | half x3 | position for influence 0, in bone 0 space |
| 6 | half | uv u |
| 8 | half x3 | position for influence 1, in bone 1 space (zero for single-influence vertices, except as noted in section 4 skinning) |
| 14 | half | uv v |
| 16 | half x4 | constant (0, 1 values) |
| 24, 28 | 3 bytes each, then 1 bone byte | normal for influence 0 and 1 (bone at 27, 31) |
| 32, 36, 40, 44 | 3 bytes each, then 1 byte | tangent 0, binormal 0, tangent 1, binormal 1; the byte at 35 is weight0 |
| 39, 43, 47 | 1 byte each | zero |

Version 0 stride 40 omits the tangent 1 and binormal 1 group (bytes 40 to 47).

Format 2 stride 64: parts are named. Measured on the 13 format 2 files (101,592 vertices,
`probe_F2.py`, `round2c.py`). The 3-byte vectors at 16, 20, 24 are unit length (tolerance 0.03) in
100% of vertices at offset 16 and 91.0% at offsets 20 and 24, under both the z, y, x and the x, y, z
reading. A norm does not depend on component order, so this test does not select the byte order.
Part positions are in the bone's own space: for the 78 parts whose bone lies away from the origin in
the `shogun2_tpose.anim` frame 0 pose, the vertex centroid is nearer the origin than the bone in
78 of 78. The other 252 parts use bones 1, 2, and 3, whose frame 0 world translation is the origin
(bone 1 transform is the identity), so they do not discriminate. Five parts have no bone index.

Trailer, in order:

| Item | Size | Present when |
|---|---|---|
| Attachment | 100 bytes: 32-byte name, 16 f32, u32 bone | Attachment flag set, format not 2 (version 3 format 1, 63 files) |
| Float parameters | 68 bytes each: 64-byte name, f32 | Always |
| Vec4 parameters | Version 0: 66 + 2n + 16 bytes (name, count n, name repeated, 4 f32). Versions 2 and 3: 80 bytes (64-byte name, 4 f32) | Always |
| Name slots, format 0 and 1 | 64 bytes each. Version 3: 4 (skeleton, then three material sets). Version 2: 1. Version 0: 0 | Always |
| Skeleton name, format 2 | 80 bytes | Format 2 only |

Version 0 has no name slot. The brief's candidate (one slot) does not walk: the horse file ends
exactly after its vec4 records.

Skinning storage (format 1). A vertex stores its position once per influence, in that bone's
space. Model-space point is w0 x M(bone0) x p0 + (1 - w0) x M(bone1) x p1, with w0 = weight0 /
255. Bone indices address the bone table of the reference clip. Measured with `skin_run.py`,
`skin_check.py` (xyzw quaternions, untransposed, world = parent x local):

| Part | Vertices, LOD 0 | Bone 0 histogram | Two-influence vertices (weight0 below 255) | Single-influence with position1 zero |
|---|---|---|---|---|
| `variantmodels\unitparts\japan\heads\ashigaru\mesh.variant_part_mesh` (version 3) | 695 | 14: 42, 17: 51, 21: 431, 24: 18, 25: 101, 27: 4, 28: 22, 30: 4, 31: 22 | 283 | 412 of 412 |
| `variantmodels\unitparts\horse\_horseparts\body\horsebody\mesh.variant_part_mesh` (version 2) | 1,976 | 31 bones, most often 30 (558) and 0 (128) | 1,536 | 372 of 440 |

Horse single-influence vertices with non-zero position1: 68, with bone 1 in {18, 22, 27, 33, 34,
36}. The brief's claim that single-influence vertices always zero position1 holds for the head only.
Two-influence vertices never have position1 zero. Median distance between position0 and
position1 for two-influence vertices: 0.112 (head), 0.383 (horse), in bone space.

Head LOD 0 bone pairs (bone 0, bone 1): 20 pairs in total; the most frequent are (25, 21) 56,
(17, 14) 42, (14, 17) 39, (21, 24) 16.

Skin check against the reference clips (frame 0, the bind pose): the head max gap between
M0 x p0 and M1 x p1 over two-influence vertices is 0.00008 m, 0.017% of the skinned box diagonal
(0.462 m). The horse max gap is 0.00130 m, 0.028% of the diagonal (4.660 m). Frame 0, frame 1,
and the last frame are identical in both clips (`skin_run.py`, `animp.py`).

Reference clips. The man clip is `animations\shogun_animation\battle\men\reference\shogun2_tpose.anim`
(`data.pack`). The horse has no clip named `tpose`. The clip used is
`animations\shogun_animation\battle\animals\horse\reference\horse_base.anim` (`data.pack`).

Skeleton census (`probe_B.py`, `probe_B3.py`, `out/probe_B.txt`, `out/probe_B3.txt`, 2026-12-21).
Name is slot 0 for versions 2 and 3 formats 0 and 1, and the 80-byte skeleton name for format 2.
Bones needed is the maximum bone index used by a skeleton's skinned or named parts, plus 1. Format 0
parts carry no bone index, so the need comes from the same name's other formats. Version 0 has no
name slot.

| Version, format | Name | Files | Bones needed | Reference clips with enough bones |
|---|---|---|---|---|
| 0, 1 | none | 1 | 40 | 3 |
| 2, 0 | `man_shogun` | 1 | 48 | 2 |
| 2, 1 | `horse` | 9 | 40 | 3 |
| 2, 1 | `man` | 1 | 41 | 2 |
| 3, 0 | `man_shogun` | 54 | 48 | 2 |
| 3, 1 | `man_shogun` | 464 | 48 | 2 |
| 3, 1 | `horse` | 3 | 40 | 3 |
| 3, 1 | `bird` | 5 | 8 | 9 |
| 3, 1 | `deer` | 5 | 28 | 7 |
| 3, 1 | `bear` | 1 | 28 | 7 |
| 3, 1 | `whale` | 1 | 32 | 4 |
| 3, 1 | `campaign_ship` | 5 | 6 | 9 |
| 3, 2 | `man_shogun` | 13 | 48 | 2 |

Reference clips (version 1, all frames identical, EOF exact), all under `animations\shogun_animation\`:

| Path | Bones | Frames |
|---|---|---|
| `battle\men\reference\shogun2_tpose.anim` | 48 | 67 |
| `campaign\reference\cam_reference.anim` | 48 | 101 |
| `battle\animals\horse\reference\horse_base.anim` | 40 | 13 |
| `battle\animals\whale\reference\whale_ref_skel.anim` | 32 | 67 |
| `battle\animals\deer\reference\deer_ref_skel.anim` | 28 | 67 |
| `campaign\animals\deer\reference\deer_ref_skel.anim` | 28 | 67 |
| `campaign\animals\bear\reference\bear_ref_skel.anim` | 28 | 101 |
| `battle\animals\birds\reference\birds_ref_skel.anim` | 8 | 67 |
| `campaign\animals\birds\reference\birds_ref_skel.anim` | 8 | 67 |

`battle\animals\bear\reference\bear_ref_skel.anim` also parses to EOF with 0 bones and 101 frames.
It is excluded. Static non-reference clips with enough bones (all frames identical) number 23 for
`man_shogun`, 23 for `man`, 24 for `horse`, 26 for `bear` and `deer`, 28 for `bird`, 24 for `whale`,
and 43 for `campaign_ship`. Their paths are in `out/clips_v1.json`.

Every skeleton has at least one reference clip with enough bones, so no skeleton lacks one. The test
checks bone count and static frames only. Bone names and hierarchy are not compared, except that the
man and horse clips were matched to geometry in the bind-pose fit below.

Head bone names by index: 0 Hips, 14 Spine2, 17 Neck, 21 Head, 24 Eyes, 25 Jaw, 27 Left_Brow,
28 Left_Mouth, 30 Right_Brow, 31 Right_Mouth.

Bind pose from geometry alone (`bindgeo.py`). Edges are fitted with a rigid map from position0
to position1 for each bone pair with at least 6 samples. The head graph has 16 edges over 9 bones,
all connected to bone 21 (Head). Max relative residual 0.0054 of the point spread. Frames agree with
the clip to 0.0002 m translation and 0.003 rotation matrix difference. The horse graph has 57 edges over 36 bones. Bones 10 and 14
(shoulders) have 2 samples each and stay unreached; the other 34 bones agree with the clip to 0.004 m.
Max relative residual 0.0022.

Texture sets (versions in the head folder). Decoded base mips with `texsem.py`, which
converts texture2ddecoder output (BGRA) to RGBA. The decoder returns BGRA: a crafted BC1 block of
pure red gives bytes `00 00 ff ff`.

| Set | Map | Size | Mips | Format | R mean (min, max) | G mean | B mean | A mean |
|---|---|---|---|---|---|---|---|---|
| Head | basecolor | 1152 x 1152 | 11 | BC7 sRGB (99) | 100.1 (0, 255) | 73.1 | 65.0 | 252.9 |
| Head | mra | 1152 x 1152 | 11 | BC7 (98) | 2.5 (0, 18) | 178.2 | 0.0 (0, 4) | 207.2 |
| Head | normal | 1152 x 1152 | 10 | BC3 (77) | 0.0 (0, 0) | 127.3 | 0.0 (0, 0) | 127.8 |
| Head | colour mask | 1152 x 1152 | 10 | DXT1 | 0 | 0 | 0 | 255 |
| Armstrong | basecolor | 2048 x 2048 | 12 | BC7 sRGB (99) | 65.8 (15, 206) | 57.6 | 50.7 | 254.9 |
| Armstrong | mra | 2048 x 2048 | 12 | BC3 (77) | 0.0 (0, 0) | 241.6 | 0.0 (0, 0) | 182.6 |
| Armstrong | normal | 2048 x 2048 | 12 | BC3 (77) | 0.0 (0, 0) | 125.1 | 0.0 (0, 0) | 128.8 |
| Castle 01b | basecolor | 2048 x 4096 | 13 | BC7 sRGB (99) | 120.4 | 115.7 | 102.2 | 4.3 |
| Castle 01b | mra | 2048 x 4096 | 13 | BC7 (98) | 0.4 (0, 255) | 188.0 | 0.0 (0, 16) | 254.7 |
| Castle 01b | normal | 2048 x 4096 | 13 | BC3 (77) | 0.0 (0, 0) | 125.9 | 0.0 (0, 0) | 126.5 |

Channel findings from the table above:

MRA. G carries the varying, mid-to-high signal in all three sets, so G is the roughness candidate.
R and B are near zero in the head and Armstrong sets. A varies in the head and Armstrong sets and is
near 255 in the castle set. R is sparse (mostly 0 with some 255) in the castle set. The sample does
not identify the metal or occlusion channel. The glTF layout (occlusion R, roughness G, metal B)
is not confirmed: R would have to be mostly bright for occlusion, and B would have to vary for metal.

Normal. X is in A and Y is in G, both centred near 128 (signed components). R and B are constant 0,
so Z is not stored. This is the X in alpha layout. The brief's test (A near 255) does not apply
because signed components centre at 128.

Colour mask. The head mask decodes to a single RGB colour over all 1,152 x 1,152 texels, so no
channel varies in the sample. The Armstrong and castle sets have no colour mask file in their sets.

Castle alpha. Castle basecolor A is mostly 0 (mean 4.3) with 256 distinct values, not a constant.

Preview PNGs (written to `/tmp/opencode/c12b/probe/out/`): `head_basecolor.png`, `head_normal.png`,
`head_colour_mask.png`, `head_mra_R.png`, `head_mra_G.png`, `head_mra_B.png`, `head_mra_A.png`,
`armstrong_basecolor.png`, `armstrong_normal.png`, `armstrong_mra_R.png`, `armstrong_mra_G.png`,
`armstrong_mra_B.png`, `armstrong_mra_A.png`, `castle_basecolor.png`, `castle_normal.png`,
`castle_mra_R.png`, `castle_mra_G.png`, `castle_mra_B.png`, `castle_mra_A.png`.

Texture files per part folder (562 folders, measured with `final2.py`). Map files: basecolor 438
(BC7 sRGB 250, BC7 188), mra 438 (BC7 265, BC3 167, BC7 sRGB 6), normal 473 (BC3 431, DXT5 37, BC7 5),
colour mask 383 (DXT1 166, BC1 sRGB 123, BC7 94), diffuse 35 (DXT5 21, DXT1 14). The earlier
counts (547, 556, 634, 637, 235) were not reproduced by this method.

Texture map counts (`probe_G.py`, `probe_G2.py`, `probe_G3.py`, `out/probe_G*.txt`). Files named
exactly `texture_<map>.dds` across all 15 packs, duplicates across packs counted: basecolor 559,
mra 570, normal 649, colour mask 636, diffuse 224. Under `variantmodels` (exact name): 543, 554,
632, 635, 212. Part folders holding a `tex` file of that name: 438, 438, 473, 383, 35. Earlier values:
547, 556, 634, 637, 235. No tested method reproduces all five. The nearest method (name prefix or
substring under `variantmodels`) gives 543, 554, 635, 635, 213. The earlier method is not recorded,
so the folder counts above are the measured values.

DDS census over all 12,298 entries (`probe_G.py`, `out/dds_census.json`): `models.pack` 6,394,
`models2.pack` 2,756, `terrain.pack` 3,148.

| Format | Kind | Entries |
|---|---|---|
| DXT5 | FourCC | 3,286 |
| DXT1 | FourCC | 3,083 |
| BC3 UNORM (dxgi 77) | DX10 | 1,639 |
| uncompressed RGB | none | 1,376 |
| BC7 UNORM SRGB (dxgi 99) | DX10 | 934 |
| BC7 UNORM (dxgi 98) | DX10 | 823 |
| DXT3 | FourCC | 728 |
| BC1 UNORM SRGB (dxgi 72) | DX10 | 233 |
| BC3 UNORM SRGB (dxgi 78) | DX10 | 195 |
| BC6H UF16 (dxgi 95) | DX10 | 1 |

Names follow the DXGI format enumeration. The dxgi values were read from the headers, not matched to
names by a lookup table.

RMV2 texture path storage for the proof models (`final_stats.py`, `texsem.py`):

| Model | Slot 0 value | Files for the stem |
|---|---|---|
| Armstrong gun (version 2) | `rigidmodels/artillery/textures/armstrong_gun` (slot 1 empty) | Folder form: `rigidmodels\artillery\textures\armstrong_gun\armstrong_gun_basecolor.dds` (BC7 sRGB 99, 2048 x 2048, 12 mips, 5,113,317 bytes), `_mra.dds` (BC3 77, 4,581,754 bytes), `_normal.dds` (BC3 77, 4,799,349 bytes). Legacy, one level up: `armstrong_gun_diffuse.dds` (DXT1), `armstrong_gun_gloss_map.dds` (DXT1), `armstrong_gun_normal.dds` (DXT5) |
| Castle gate piece (version 0) | `rigidmodels/buildings/textures/castle_01b` | `castle_01b_basecolor.dds` (BC7 sRGB 99, 2048 x 4096, 13 mips, 10,782,816 bytes), `_mra.dds` (BC7 98, 8,134,004 bytes), `_normal.dds` (BC3 77, 10,777,113 bytes), legacy `_diffuse.dds` (DXT5), `_gloss_map.dds` (DXT1) |

The Armstrong set resolves as `<slot>\<basename>_<suffix>.dds`. The castle set resolves as
`<slot>_<suffix>.dds`. Both forms exist in the packs.

Sizes above are stored sizes in `models.pack`. DDS headers are 148 bytes for DX10 formats and
128 bytes for legacy formats.

Import census (WI-C12b-04). The installed census over the 563 `.variant_part_mesh` entries imports
557 files and fails 6: the version 0 skinned part with no skeleton name (1) and the `campaign_ship`
parts, which have no mapped clip (5). Version 3 format 1, version 2 format 1, and version 3 format 2
parts bind through their reference clip frame 0. Format 0 parts (55 files) import their positions as
stored; a note records that their placement belongs to the `.unit_variant` composition. Format 2
files group parts by prop after stripping a trailing `_lod<N>`; each prop imports its lowest LOD.
A format 2 part is placed through its clip bone, or left in model space when its bone index is -1
(5 parts). Head LOD 0 imports 695 vertices and 2,832 indices, with a largest two-influence gap of
0.000078 m over 283 vertices. The horse body imports 1,976 vertices and 9,492 indices, with a largest
gap of 0.001303 m over 1,536 vertices.

UV convention. Stored VMPF and RMV2 uv values are top-origin. The importers write UV0 (and UV1 where
the layout has it) as `(u, 1 - v)`, the flip `NifSceneConverter` applies
(`src/Panopticon.Simulation/Content/Importing/Nif/NifSceneConverter.cs:494`). The PBR shaders flip v
again on every sample (`src/Panopticon.Simulation/Assets/Shaders/PbrMetallicRoughness.frag:69`,
`SelectUV`), so the imported value and the shader flip cancel. Raw format reads (`VmpfFile`,
`Rmv2File`) keep the stored values. The conversion is `Rmv2ModelImporter.ToEngineUv`.

VMPF part materials import as `Mask` with cutoff 128/255 (`variantmesh_alpha_ref`, `fx\variantcommon.hlsl:26`). This is likely the game's clip but not confirmed: the main-pass clip depends on `allow_clip` (`variantstandardfragments.hlsl:80-85`), whose setter is not identified. RMV2 materials stay `Opaque`.

## 5. Animation

Version 1 clip header: u32 version, f32 frame rate, f32 duration, u32 bone count, then per bone a
u16 length, a UTF-16 name, and an i32 parent index. Each clip carries its own bone table; no
separate skeleton files exist.

Frame block (version 1, measured on animated clips): u32 frame count, then for each frame every bone
in table order, 28 bytes per record. Record: f32 `tx`, `ty`, `tz` (bytes 0 to 11), then f32 `qx`,
`qy`, `qz`, `qw` (bytes 12 to 27). Quaternions are xyzw. The event block follows: u32 event count,
then per event a u32 string count, and per string a u16 character count and UTF-16LE characters.

Worked example: `animations\shogun_animation\battle\men\yari\yari_charge\yar_charge_599cm.anim`
(18,752 bytes, 48 bones, 20 fps, duration 0.6, 13 frames). The frame block starts at offset 1,276.
Frame 0, bone 0 (`Hips`, parent -1) at 1,276 is `15 22 b3 bb f9 8a 51 3f 63 92 fe 3c f8 fe 44 3f
e2 fb 1c 3f fd 52 16 3e 40 6e cf bd`, which decodes to translation (-0.005467, 0.818527, 0.031076)
and quaternion (0.769516, 0.613218, 0.146801, -0.101285). Frame 0, bone 1 (`Weapon1`) at 1,304 has
translation (0.171376, 0.917122, 0.799140). The frame block ends at 18,748, the event count there is
0, and the walk ends at EOF (18,752).

Census (scratch `census.py`, 2026-12-21; per-clip outputs in `out/anim_census.md`):

| `.anim` entries | data.pack | models.pack | Result |
|---|---|---|---|
| Version 1, parses to EOF | 4,044 | 138 | Exact |
| Version 1, 4 trailing bytes | 14 | 0 | The `testdata\cinematic` clips |
| Version 1, exception | 0 | 0 | None |
| Frame rate first | 53 | 0 | Decoded, see below |

Version 1 total: 4,196 (4,058 in data.pack at 20 fps, 138 in models.pack at 30 fps). The earlier
figures (3,756 clips; 3,666 at 20 fps, 90 at 30 fps) did not reproduce. Every `.anim` path lives in
one pack, so the winning pack is unambiguous.

Skeleton tables: 73 distinct (names, parents) tables among version 1 clips. The largest groups are
48 bones (3,703 clips, most men clips), 40 bones (171, horse), 48 bones (64, the `shogun2_tpose`
tree), 28 bones (38, deer), and 7 bones (18, Armstrong gun). The two 48-bone men tables differ only
in the spelling of the roll bones: `shogun2_tpose` uses `LeftForearmRoll` and `RightForearmRoll`,
the other clips use `LeftForeArmRoll` and `RightForeArmRoll`. Exact name comparison splits them.

Frame rate first (53 files, all in data.pack, 32 under `animations\engine` and 21 under
`animations\campaignpieces`). Decision: supported.

- Header: f32 frame rate at 0, f32 duration at 4, u32 bone count at 8, bone table from 12 as in
  version 1, u32 frame count. Frame and event blocks follow the version 1 walk.
- Record: 40 bytes per bone per frame. Bytes 0 to 27 are the version 1 record. Bytes 28 to 39 are
  three f32 per bone. They are undecoded: the reader skips them and does not decode them. They are
  constant (0.001) in 18 files and vary in 35 (standard deviation 0.001 to 0.014).
- Evidence: the 40-byte walk reaches EOF exactly in 53 of 53 files, with the header frame count.
  The 28-byte record reaches EOF in 0 of 53. `frames == round(duration x rate) + 1` holds in 53
  of 53. Quaternion |norm - 1| is at most 0.0024.
- Risk: if the three undecoded floats affect pose, these clips need a re-review. They include the
  campaign ship and engine cannon clips that C12b reports as unmapped.

Proof clips (all in data.pack, under `animations\shogun_animation\battle\`):

| Proof clip | Path | Bound by |
|---|---|---|
| `yari_charge` | `men\yari\yari_charge\yar_charge_599cm.anim` (`_alt1` to `_alt4` also exist) | `CHARGE` in `shogun_man_yari_combat_fragment` and `shogun_man_yari_pike_combat_fragment`, which name `YAR_CHARGE_599cm` and `_ALT1` to `_ALT4`. `yari_charge.anim` in the same folder is not referenced. |
| `yari_combat_idle1` | `men\yari\yari_combat_ready\yari_combat_idle1.anim` | `COMBAT_GUARD_1` in `shogun_man_yari_combat_fragment` |
| `yar_banzai_cheer01` | `men\yari\yari_celebrate\yar_banzai_cheer01.anim` | None. No animation text file names it; the `yari_celebrate` fragments name `YAR_Banzai_Cheer04` and `_Cheer05`. |
| `horse_combat_idle_01` | `animals\horse\horse_combat_idle_01.anim` | `COMBAT_IDLE_1` in `shogun_horse_fragment`, `shogun_horse_katana_combat_fragment`, and `shogun_horse_yari_combat_fragment` |
| `horse_stand_idle_01` | `animals\horse\horse_stand_idle_01.anim` | `STAND_IDLE_1` in `shogun_horse_fragment` |

The animated proof uses the resolved charge variant and `horse_stand_idle_01`, and `yar_banzai_cheer01` is unbound.

Frame count and duration: `frames == round(duration x frame rate) + 1` holds in all 4,196 version
1 clips and in all 53 frame-rate-first clips. The other rules fail often: `floor + 1` holds in
2,682 clips and `ceil + 1` in 2,611. The five proof clips have 0 events. Frame-rate-first clips do
carry events (for example `FIRE_TIME` with values `1.00`, `0.90`, `0.80`, `0.70`).

Stored quaternions are not unit length in animated clips. Max over frames and bones of |norm(q) - 1|:
`yar_charge_599cm` 0.0619, `yari_combat_idle1` 0.0623, `yar_banzai_cheer01` 0.137,
`horse_combat_idle_01` 1.0e-6, `horse_stand_idle_01` 1.9e-7. Corpus: maximum 0.474
(`men\nodachi\nodachi_stand\nod_cw45.anim`), and 3,524 of 4,195 clips exceed 1e-3. The error sits
mostly on face and limb bones and changes between frames. The static tpose reference is exact. The
importer normalizes quaternions, so rotations are unit length after normalization. The cause of the
stored non-unit norms is open.

Bind consistency (frame 0 against the reference clips):

- Men: the parent table matches `shogun2_tpose` in all 48 bones. Names differ in two entries, the
  roll bones (`ForearmRoll` in the tpose, `ForeArmRoll` in the clips).
- Horse: names and parents match `horse_base` in all 40 bones.
- `yari_combat_idle1` and `yari_charge` differ from the tpose translation by up to 1.13 m on the
  weapon bones and 0.22 m on `Hips`. Apart from the animated bones, the largest translation
  difference is 0.034 m (`Right_Brow`). Rotations differ from the tpose on 44 to 46 bones (max
  178.5 degrees), so the tpose is not a rest pose for rotation.
- Horse frame 0 differs from `horse_base` by up to 39.4 degrees on 34 bones. The `Hips` translation
  differs by 0.65 m, and every other bone by under 4e-7 m.

Animated channels (bones whose translation changes over the clip): `yar_charge_599cm` and
`yari_combat_idle1` animate 4 bones (`Hips`, `Weapon1` to `Weapon3`), `horse_combat_idle_01`
animates 1 (`Hips`), and `yar_banzai_cheer01` animates 39. Rotations change on 29 of 48 bones
(`yar_charge_599cm`), 37 of 48 (`yari_combat_idle1`), 39 of 48 (`yar_banzai_cheer01`), and 36 of 40
(`horse_combat_idle_01`).

Sign continuity: `yar_charge_599cm` has 0 sign flips in 576 consecutive-frame pairs (12 pairs
across 48 bones), and `horse_combat_idle_01` has 0. In the corpus, 652 version 1 clips have at least
one flip (largest: `nodachi_sync_death_05`, 261). Shortest-arc interpolation needs a dot-product sign
check for those clips.

### Tables and fragments

The 291 animation text files under `animations\` are a line grammar, not JSON. They split into
2 table files, 62 flat fragment files (60 `animations\battleconfiguration\*_fragment.txt` plus
2 engine slot files), 28 `matched_combat` files, and 199 marker sidecars.

All 291 files use CRLF line endings and `//` comments. Files are UTF-8, with a BOM only on
sidecars. Table, fragment, and `matched_combat` files start with `version 1`. Sidecars have no
version line.

Table file: blocks of the form `animation_table <name> { skeleton_type <type>; fragment <name>
[default_equipment_display = <enum>, ...]; mount_table <name> }`. Members may appear in any order.

Fragment file: slot lines `SLOT filename = "path.anim"`, each followed by optional attributes
separated by whitespace or commas. The first attribute follows the path after whitespace on the
same line, without a comma, and a comma may end a line. Two lines end with a trailing comma
(`shogun_man_bow_fragment.txt` line 17, `sabre_yari.txt` line 57). Attributes: `blend_in_time`,
`selection_weight`, `equipment_usage`, `special` (repeatable on one line), and the on/off booleans
`primary_weapon`, `secondary_weapon`, `defensive`, `ambient`, and `personal`. `SLOT cancel` lines
carry no filename. A fragment name resolves to `animations\battleconfiguration\<name>.txt`.

Marker sidecars: the first token is `Marker`, `SMarker`, or `MMarker`. The last two are typos in
one file each (`MMarker` at `horse_gallop_jump.txt` line 9). Position forms are `Ns`, `Nms`, and
`N:N.N`, the last kept as raw text.

Matched combat entries carry the keys `alliance`, `start`, `end`, `equipment_usage`, and `filename`.

Override rule (inferred from file order, not confirmed at runtime): across a table's fragments in
order, a later fragment that defines a slot replaces the earlier definition entirely. Variant lines
for the same slot within the winning fragment accumulate. Evidence: `STAND_IDLE_1` is defined in
`shogun_man_unarmed_fragment` and again in `shogun_man_yari_fragment`, and the later definition
wins. A `SLOT cancel` in the winning fragment resolves to a named cancelled-slot reason (inferred).

Weights: `selection_weight` appears only on single-variant lines, with values 0.02 to 1.0, never 0.
The resolver picks with weight `selection_weight` when present, else 1, using the same seeded hash
as the variant composer.

Resolution results (measured):

- 291 of 291 text files parse.
- 4,810 of 4,810 fragment clip references resolve (case-insensitive).
- 21 distinct `man_animations_table` values, all defined.
- `mount_animations_table` is null in 244 of 340 rows, `shogun_mount_horse_katana` in 71, and
  `shogun_mount_horse_yari` in 25.

Proof unit `Inf_Spear_Yari_Ashigaru` (table `shogun_man_yari_pike`):

- CHARGE is defined only in `shogun_man_yari_pike_combat_fragment`, as five variants
  (`yar_charge_599cm` and `_alt1` to `_alt4`, no weights).
- COMBAT_IDLE_1 `KAT_CR_Non_combat_Idle_1.anim`, COMBAT_GUARD_1 `KAT_CR_Combat_Idle_1.anim`,
  STAND_IDLE_1 `YAR_S_STAND_IDLE_1.anim`.
- Seed 1 picks for soldiers 0 to 15 of the yari charge: alt3, alt4, alt4, base, alt1, alt1, alt2,
  alt3, alt3, alt4, alt1, alt1, alt3, alt2, alt2, alt3 (five distinct values; `base` is
  `yar_charge_599cm`).
- Chosen clips import with 48 of 48 and 40 of 40 bone targets present, 0 missing.

Horse `shogun_mount_horse_yari` (`skeleton_type horse`): STAND_IDLE_1 `horse_stand_idle_01.anim`
and COMBAT_IDLE_1 `horse_combat_idle_01.anim`. No CHARGE slot exists. The proof horse uses
STAND_IDLE_1, the plain idle slot, since no slot named IDLE exists.

### Import

AnimFile reads both record sizes (28 and 40 bytes) and decodes events. Trailing bytes after the event
block are accepted.

`Shogun2AnimationImporter` (id `ANIM`) imports each clip as `ImportedAnimation` with bone-name
channels `TranslationX`, `TranslationY`, `TranslationZ`, and `Quaternion`. Key time is frame / frame
rate.

Channels are offsets on the reference bind. Offset = `local * inverse(bind local)` in engine space,
because the runtime composes `AnimatedOffset * bind`. The bind is frame 0 of the reference clip whose
canonicalized bone names and parents match: 3,979 clips use a reference (`man_shogun`, `horse`,
`whale`, `deer`, `bear`, `bird`). 203 clips match no reference and use their own frame 0, so their
offsets are identity at frame 0.

Axis conversion: rotations are conjugated as matrices by the (x,y,z) to (z,-x,y) basis change.
Translations go through `Shogun2AxisSystem`. Measured world position error against
`ToEnginePosition` of the source world is 2.4e-7 to 1.3e-6 m at every frame of the man and horse
references and the four proof clips. Quaternions are normalized and kept in one hemisphere between
frames.

Bone-name canonicalization: `LeftForearmRoll` and `RightForearmRoll` map to `LeftForeArmRoll` and
`RightForeArmRoll`. One shared function in `Shogun2SkeletonImporter` performs this.

Skeleton import from the clip bone table (frame 0 as bind, inverse bind = inverse of the engine world
matrix) is reachable through `Rmv2ModelImporter.ImportSkeleton`, given a skeleton name (`man_shogun`,
`man`, `horse`, ...) or a clip path.

Corpus import census (4,249 `.anim` entries):

| Outcome | Clips | Notes |
|---|---|---|
| Imports with channels | 4,182 | 53 frame-rate-first; 3,979 on a reference bind; 203 on their own frame 0 |
| Gap: duplicate bone names after canonicalization | 56 | Rigid building and prop clips. Name-bound channels cannot address them. |
| Gap: non-finite translation | 10 | `campaign\men\missionary\walk\sho_mis_*`. `Weapon3` translation is NaN in frame 0. |
| Gap: no bones | 1 | `bear_ref_skel.anim` in `battle\animals\bear\reference` |
| Unnamed failures | 0 | None |

Total: 4,182 + 56 + 10 + 1 = 4,249.

## 6. Unit binding

- `.unit_variant` files start `VRNT`: version 2 in 974 of 1,242 files, version 0 in 268 files.
- Files are named `<variant>.<role>.unit_variant`: roles include `soldier` (182), `officer`
  (170), `standard_bearer` (66), and `musician` (12). Horse and advisor files such as
  `horse_shogun_cav_samurai_chestnut.unit_variant` have no role part (518 files).
- `.unit_variant` files carry no weights. Each slot lists mesh and texture-stem choices as UTF-16
  paths. The composer picks one choice per slot uniformly by a seeded hash. The game's own
  selection rule is unknown from the files.

### Variant file layout

Version 2 header, 24 bytes, u32 little-endian (ashigaru soldier value in the last column):

| Offset | Type | Field | Value |
|---|---|---|---|
| 0x00 | char[4] | signature `VRNT` | `VRNT` |
| 0x04 | u32 | version | 2 |
| 0x08 | u32 | category count | 16 |
| 0x0C | u32 | category table offset | 24 in all version 2 files |
| 0x10 | u32 | mesh table offset | 8,472 (24 + 16 x 528); equals 24 + count x 528 in all 974 files |
| 0x14 | u32 | unknown header word | 1 in 973 files, 0 in 1 |

Category record, 528 bytes, at 24 + 528 x i:

| Offset | Type | Field |
|---|---|---|
| 0 | u16[256] | slot name, UTF-16LE, NUL-padded, lowercase in this data |
| 512 | u32 | index, unknown meaning; equals the position in 12,613 of 12,713 categories, differs in 100 (91 files) |
| 516 | u32 | unknown; 0 in all 12,713 version 2 category rows |
| 520 | u32 | mesh count (0 allowed) |
| 524 | u32 | first mesh, index into the mesh table |

Mesh record, 1,026 bytes, at mesh table offset + 1,026 x m:

| Offset | Type | Field |
|---|---|---|
| 0 | u16[256] | part mesh path, UTF-16LE, no extension, pack-root relative, mixed `/` and `\` separators |
| 512 | u16[256] | texture stem, UTF-16LE, no suffix |
| 1,024 | u16 | kind, unknown meaning; 0 in all 9,867 version 2 records |

Version 0 uses a 20-byte header instead of 24. All 268 version 0 files parse to EOF. Its records
are read by the scratch parser `probe/vrnt0.py` and are not documented here beyond the census
below; the kind field is 0 in all 2,966 version 0 records.

Path rules: a mesh path resolves as `<path>.variant_part_mesh`, lowercase, with `\` separators.
A texture stem has no suffix. It resolves by appending `_basecolor`, `_normal`, `_mra`, or
`_colour_mask` and the `.dds` extension.

Census (version 2 and version 0):

- 974 version 2 and 268 version 0 files parse, with 0 failures.
- 9,867 version 2 records and 12,833 choices in total (version 2 and version 0).
- 0 unresolved mesh paths.
- 6 unresolved texture stems, all in `variantmodels/units/horse_cav_.unit_variant`, stem
  `VariantModels/UnitParts/HORSE/_HorseParts/tex1_is/texture`. This is a dangling reference in
  the install data.
- 16 distinct slot names: heads, legs, arms, helmets, hands, torsos, shoulders, crests, masks,
  thigh_armours, campaign, back, body, hat, head, saddle. Horse files use body, hat, head, and
  saddle.
- Duplicates: 86 version 2 files repeat a mesh path within one slot, and 22 repeat a texture stem.

Part placement:

- All 15 mesh records of the ashigaru soldier are VMPF version 3, vertex format 1 (skinned), on
  skeleton `man_shogun`.
- Of the 339 distinct chosen part files, 19 are rigid (VMPF format 0). A rigid part stores no bone
  index. These are imported as stored and not attached. Placement of rigid crests, horns, and
  `noble_head_kabuki` is a named gap.
- The Head bone is index 21, at (0.000, 1.543, 0.034) in the frame 0 world transform of
  `shogun2_tpose.anim`.

### DB table layout

Measured 2026-12-21. Tables live at `db\<table>_tables\<file>` and follow the layout the RPFM
reader documents.

| Field | Size | Content |
|---|---|---|
| GUID marker | 4 | `FD FE FC FF` |
| GUID | 2 + 2n | Sized UTF-16 string: u16 character count (36), then the characters |
| Version marker | 4 | `FC FD FE FF`, only in versioned tables |
| Version | 4 | i32 table version, only after the version marker |
| Unknown | 1 | `1` in every installed table; must be 0 or 1 |
| Row count | 4 | u32 |
| Rows | | Every column in schema order, with no padding; the table ends after the last row |

Both markers are optional in the layout and the GUID marker is present in every installed table.
The header is 91 bytes with a version marker and 83 bytes without.

Column encodings: `Boolean` is one byte, 0 or 1. `I32` and `F32` are 4 bytes little-endian.
`StringU16` is a u16 character count followed by UTF-16LE characters. `StringU8` is a u8 byte
count followed by UTF-8 bytes. An optional string is one 0 or 1 byte, followed by the sized string
only when the byte is 1. Localised columns such as `units.on_screen_name` are stored in the
`text\db\*.loc` files of `local_global.pack`, not in the table binary.

| Table | File | Version | Rows | Columns |
|---|---|---|---|---|
| `units` | `db\units_tables\units` | 13 | 432 | 37 |
| `unit_stats_land` | `db\unit_stats_land_tables\unit_stats_land` | 16 | 340 | 113 |
| `battle_entities` | `db\battle_entities_tables\battle_entities` | none | 42 | 21 |
| `mount_variants` | `db\mount_variants_tables\mount_variants` | none | 24 | 3 |
| `uniforms` | `db\uniforms_tables\uniforms` | 3 | 331 | 8 |

All five tables ship in `data.pack` only. `units` and `unit_stats_land` share the `key` column,
and every `unit_stats_land` key is a `units` key.

### Resolution chain

The variant name is data, not a naming rule: the `uniforms` table binds each unit to its
`.unit_variant` files. The `officer`, `musician`, and `standard_bearer` columns of
`unit_stats_land` are role identifiers, not variant names.

| Step | Column | Target |
|---|---|---|
| Unit | `units.key` | The unit record |
| Land battle stats | `unit_stats_land.key` | Same key |
| Man entity | `unit_stats_land.man_entity` | `battle_entities.key` |
| Mount entity | `unit_stats_land.mount_entity` | `battle_entities.key`; null for infantry |
| Man animation table | `unit_stats_land.man_animations_table` | An `animation_table` name in `animations\animation_tables\animation_tables.txt` |
| Mount animation table | `unit_stats_land.mount_animations_table` | Same file; null for infantry |
| Mount model | `unit_stats_land.mount_model` | `mount_variants.mount_key` |
| Mount display | `mount_variants.display_key` | `variantmodels\units\<key lowercased>.unit_variant`, one weighted pick |
| Soldier variant | `uniforms.Filename` in the row whose `uniforms.Unit` is the unit key | `variantmodels\units\<name lowercased>.soldier.unit_variant` |
| Officer variant | `uniforms.officer_filename` | The same name with `.officer.unit_variant` |
| Standard bearer variant | `uniforms.standard_bearer_filename` | The same name with `.standard_bearer.unit_variant` |
| Musician variant | `uniforms.musician_filename` | The same name with `.musician.unit_variant` |

`uniforms.Faction` narrows a row to one faction, and null marks the default row. Three units have
an `ikko_ikki` row beside their default row. Every `man_entity`, `mount_entity`, `mount_model`,
and animation table value in `unit_stats_land` resolves. Every `uniforms.Filename` (331 rows)
and every `mount_variants.display_key` (24 rows) names a pack entry. One `officer_filename`
(`Special_Inf_tercos`) and 14 `standard_bearer_filename` values (13 Fall of the Samurai
artillery, cavalry, and general units, plus `Special_Inf_tercos`) name files that the installed
packs do not hold; the engine fallback for those is not recorded.

Uniforms census by role: soldier files exist for 331 of 331 rows. Officer files exist for 329
rows, and 2 rows are missing. Standard bearer files exist for 153 rows, and 30 rows are missing.
Musician files exist for 11 rows. Distinct missing files: 15 (1 officer, 14 standard bearer).

Observed values for the proof unit `Inf_Spear_Yari_Ashigaru`:

| Column | Value |
|---|---|
| `units.category`, `class`, `unit_caste` | `infantry_melee`, `infantry_spearman`, `ashigaru` |
| `unit_stats_land.man_entity` | `shogun_inf_yari_ash` (`battle_entities.type` `man`) |
| `unit_stats_land.man_animations_table` | `shogun_man_yari_pike`: `skeleton_type man_shogun`, fragments `shogun_man_unarmed_fragment`, `shogun_man_yari_fragment`, `shogun_man_yari_pike_combat_fragment`, `shogun_horse_rider_fragment`, `shogun_horse_rider_yari_combat_fragment`, and `mount_table shogun_mount_horse_yari` |
| `unit_stats_land.mount_model`, `mount_entity`, `mount_animations_table` | All null |
| `uniforms.Uniform_Name`, `Faction` | `Default_Yari_Ashigaru`, null |
| `uniforms.Filename` | `Ashigaru_Inf_Yari_Ashigaru`, the soldier variant of section 7 |
| `uniforms.officer_filename` | `Samurai_Inf_Yari_Ashigaru` |
| `uniforms.standard_bearer_filename` | `Ashigaru_Inf_Yari_Ashigaru` |
| `uniforms.musician_filename` | null |

Mount example, `Cav_Spear_Yari_Cavalry`: `mount_model` `shogun_horse_samurai` has six
`mount_variants` rows (`Horse_Shogun_Cav_Samurai_Chestnut`, `_Brown`, `_Palomino`, `_Tan`, `_Bay`,
`_Grey`, weight 1 each), `mount_entity` `shogun_horse_yari` (`battle_entities.type` `horse`), and
`mount_animations_table` `shogun_mount_horse_yari`. Its rider rows are `man_entity`
`shogun_inf_samurai` and `man_animations_table` `shogun_man_yari`.

The horse texture stem and body mesh come from the `body` slot of the mount variant file, for
example `horse_shogun_cav_samurai_chestnut.unit_variant` (version 0), stem
`VariantModels/UnitParts/HORSE/_HorseParts/Chestnut/texture`.

Composition proof numbers (seed 1): 16 ashigaru soldiers compose to 16 distinct signatures. Each
has 48 bones, 7 skinned picks, and 0 rigid picks. The squad makes 15 part imports and 97 cache
hits (15 distinct keys). Per-soldier time is 0.14 ms minimum, 2.74 ms mean, and 22.91 ms maximum.
Repeats with the same seed are identical. The Chestnut horse composes with 40 bones and 4
sub-objects. The mount pick at seed 1 for `Cav_Spear_Yari_Cavalry` is
`Horse_Shogun_Cav_Samurai_Tan`.

## 7. Proof units

| Unit | Mesh | Clips |
|---|---|---|
| `ashigaru_inf_yari_ashigaru` soldier | `variantmodels\units\ashigaru_inf_yari_ashigaru.soldier.unit_variant`, part `variantmodels\unitparts\japan\heads\ashigaru\mesh.variant_part_mesh` | `yari_charge` from table resolution (slot CHARGE, five variants), `yari_combat_idle1` |
| horse | `variantmodels\unitparts\horse\_horseparts\body\horsebody\mesh.variant_part_mesh` | `horse_stand_idle_01` from table resolution (slot STAND_IDLE_1) |
| static | castle gate piece (RMV2 v0) and Armstrong gun (RMV2 v2) | none |

Static proof (WI-C12b-05): `SHOGUN2_PATH="/mnt/pit2/Network Storage/Transfer/Shogun 2 Complete Edition" CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" dotnet run --project src/Panopticon.Tools.TestHarness -- --built-in-scenario Shogun2Proof --headless` imports the four assets through `PackFileSystem` and `Rmv2ModelImporter` and captures each beside `AIRNGR_SKN`. Per asset (meshes, vertices, triangles; bound roles each with its remap): castle gate piece 4, 450, 150; BaseColor, MetallicRoughness, Normal, and Occlusion x4, x2, x4, x2. Armstrong gun 6, 9,551, 7,345; each role x6. Ashigaru head 1, 695, 944; each role x1. Horse body 1, 1,976, 3,164; each role x1. Missing textures are 0 for all four. Scale: the Ranger's 14.61 legacy units are 4.4531 m through `W3dLengths.ToMeters`, so 2.474 engine metres per metre (assumes a 1.8 m human). The v2 captures are `c12b-05-castle-gate-piece-beside-ranger-v2.png` (144,655 bytes), `c12b-05-armstrong-gun-beside-ranger-v2.png` (53,037 bytes), `c12b-05-ashigaru-head-beside-ranger-v2.png` (22,388 bytes), and `c12b-05-horse-body-beside-ranger-v2.png` (46,330 bytes) on the viewer; the v1 files (uncalibrated, 3.3 times the wrong scale) stay. Two clean runs produced byte-identical PNGs and validation guide (SHA-256 compared). The castle and horse first failed in `ImageSharpTexture` because ImageSharp backs mip level 1 with several buffers; the upload now copies such a level into one array. The Armstrong gun is posed on its skeleton clip (section 3) and stands on its wheels with the barrel level.

Animated proof (WI-C12c-06): `SHOGUN2_PATH="/mnt/pit2/Network Storage/Transfer/Shogun 2 Complete Edition" CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" dotnet run --project src/Panopticon.Tools.TestHarness -- --built-in-scenario Shogun2Proof --headless` runs at seed 1. Each of the 16 `Inf_Spear_Yari_Ashigaru` soldiers resolves through table `shogun_man_yari_pike` and fragment `shogun_man_yari_pike_combat_fragment` to slot CHARGE, which has five variants (`yar_charge_599cm` and `_alt1` to `_alt4`). The squad has 5 distinct charge variants and 16 distinct compositions. Composition takes 25.0 ms for 16 soldiers, from 0.1 ms to 9.8 ms per soldier. The part cache has 97 hits and 19 imports for 19 distinct parts. Missing animation targets and missing textures are 0. The horse, `Cav_Spear_Yari_Cavalry`, resolves through table `shogun_mount_horse_yari` and fragment `shogun_horse_fragment` to slot STAND_IDLE_1, the plain idle slot since no slot named IDLE exists, and plays clip `horse_stand_idle_01.anim`. Its mount composition is body 0, hat 1, head 0, saddle 0, composed in 6.6 ms with 0 missing textures and 0 missing targets. Two same-seed runs produced identical SHA-256 lines for all 43 files. The stage composes twice and compares signatures and variant paths, with 0 mismatches. Captures: squad stills at 1280 x 1280 at 0.00, 0.30, and 0.60 s; a closeup of soldiers 08 to 15 at 1280 x 1280; horse stills at 512 x 512 at 0.00, 0.50, and 1.00 s; and two GIFs. Viewer files: `c12c-squad-charge-t0.00-v1.png`, `c12c-squad-charge-t0.30-v1.png`, `c12c-squad-charge-t0.60-v1.png`, `c12c-squad-composition-closeup-v1.png`, `c12c-horse-idle-t0.00-v1.png`, `c12c-horse-idle-t0.50-v1.png`, `c12c-horse-idle-t1.00-v1.png`, `c12c-squad-charge-v1.gif`, `c12c-horse-idle-v1.gif`, and the frames under `frames/c12c-animated-v1/`. Vision review of the closeup found about four visibly distinct looks, differing in face and neck, chest panel, shoulders, sleeves, forearm wraps, and legs. Ranger placement is the grid candidate (offset -2 m, -4 m from the grid centre) with the smallest minimum screen gap over 357 candidates, measured from the stage projection: 15.5 px at 0.00 s, 129.7 px at 0.30 s, and 259.2 px at 0.60 s. Vision review measured silhouette gaps of 52, 174, and 305 px. The scale is 2.474 engine metres per metre, as in the static proof.

Proof lighting: the animated stage uses a flat ambient (the mean of the six `ambient_cube_*` faces of `weather\japan\land\autumn\day\dry\default_autumn_day_dry.environment` times `ambient_light_fudge_factor`) and a sun of `sun_colour` times a calibrated 1.0; the six-face cube ambient is tracked by OP #1263, and the stage's lighting is not a shared default.

Weapon: the composed infantry soldier carries the prop named by `unit_stats_land.equipment_theme` (schema index 10), which is `shogun_long_yari` for `Inf_Spear_Yari_Ashigaru`.
The match strips `shogun_` and looks up `Long_yari` in `variantmodels\equipment\mesh1.variant_part_mesh` (texture stem `variantmodels/equipment/texture1`). This rule is
inferred from `warscape_equipment_items`, not documented; the `mesh2` fallback and its texture stem `texture2` are inferred and unconfirmed. The prop imports at LOD 1 with 341
vertices in bone space and binds to bone 1 (`Weapon1`), so it follows the charge clip. Known gaps: the weapon takes no faction tint, and the horse and rider carry no weapon.

Closeup views: `squad-composition-closeup` (orbit -pi/4), `squad-composition-closeup-side` (orbit -pi/2, camera on -Y, +X to screen right), and `squad-composition-closeup-front` (orbit 0, camera at +X). The side and front views use elevation 0. The stage asserts the drawn weapon axis angle to +X below 20 degrees for each closeup soldier.

## 8. References

- RPFM (github.com/Frodo45127/rpfm, MIT): pack layouts and DB schemas, including SHOGUN 2. The
  schema subset may be ported with credit.
- AssetEditor (github.com/donkeyProgramming/TheAssetEditor): factual reference only, as in C9.
- `robert-d-schultz/rmv2_anim_blender_import_export` (GPL-3.0): factual reference for the RMV2,
  VMPF, and version 1 anim layouts only; no code is copied.
- No Total War asset is committed.

## 9. Phase split

| Phase | Deliverable | Proof | Cards |
|---|---|---|---|
| C12a | `PFHs` variant of the shared pack file system with LZ4 entries, DB reader for section 6 | All packs enumerate with section 2 counts; every compressed entry decodes to its size; proof unit rows resolve | [`WI-C12a-01`](https://projects.reid-corp.com/work_packages/437), [`WI-C12a-02`](https://projects.reid-corp.com/work_packages/438) |
| C12b | RMV2 v0-v2 static models, `VMPF` v3 parts in bind pose, Complete Edition texture sets on C3 PBR | Castle gate piece, Armstrong gun, ashigaru head, and horse body render textured beside a Generals Ranger | [`WI-C12b-01`](https://projects.reid-corp.com/work_packages/439), [`WI-C12b-02`](https://projects.reid-corp.com/work_packages/440), [`WI-C12b-03`](https://projects.reid-corp.com/work_packages/441), [`WI-C12b-04`](https://projects.reid-corp.com/work_packages/442), [`WI-C12b-05`](https://projects.reid-corp.com/work_packages/443) |
| C12c | Version 1 clips with embedded skeletons, `VMPF` skins, `.unit_variant` composition, tables and fragments | A seeded yari ashigaru squad renders with distinct variants and plays `yari_charge`; the horse plays an idle | [`WI-C12c-01`](https://projects.reid-corp.com/work_packages/444), [`WI-C12c-02`](https://projects.reid-corp.com/work_packages/445), [`WI-C12c-03`](https://projects.reid-corp.com/work_packages/446), [`WI-C12c-04`](https://projects.reid-corp.com/work_packages/447), [`WI-C12c-05`](https://projects.reid-corp.com/work_packages/448), [`WI-C12c-06`](https://projects.reid-corp.com/work_packages/449) |

Card order: `WI-C12a-01` and `WI-C12b-02` first, in parallel. `WI-C12a-02` and `WI-C12b-01` after
`WI-C12a-01`. `WI-C12b-03` after `WI-C12b-01`; `WI-C12b-04` after `WI-C12b-02` and `WI-C12b-03`;
`WI-C12b-05` last in C12b. `WI-C12c-01` after `WI-C12a-01`; `WI-C12c-02` after `WI-C12c-01`;
`WI-C12c-03` after `WI-C12b-04` and `WI-C12c-02`; `WI-C12c-04` after `WI-C12c-03`; `WI-C12c-05`
after `WI-C12a-02` and `WI-C12c-02`; `WI-C12c-06` last.

### Implementation decisions

- Shared pack project: `Panopticon.FileFormats.Pack` holds `PackFile` with one header variant per
  magic (`PFHs` here, `PFH5` added by [C9a](c9-total-war-3k-models.md#9-phase-split)) and the DB
  table reader, which takes a caller-supplied schema. `PackFileSystem` lives in `Panopticon.IO`
  beside `BigFileSystem`. Whichever of C9a and C12a lands first creates both.
- LZ4: one in-repo `Lz4BlockDecoder` in a new `Panopticon.FileFormats.Lz4` project, shared with
  C10a `alz4` entries. Whichever of C10a and C12a lands first creates it. No package is added.
- SHOGUN 2 readers live in `Panopticon.FileFormats.Shogun2`: `Rmv2File` (versions 0 to 2),
  `VmpfFile`, `VrntFile`, `AnimFile`, the DB schema subset, and the animation-table and fragment
  text parsers. No engine dependency.
- DB tables: `DbTable` in `Panopticon.FileFormats.Pack` decodes rows through a caller-supplied
  `DbSchema`, so later Total War titles supply their own schema class. `Shogun2DbSchema` lists
  the five section 6 tables, ported from RPFM (MIT, credited in the file header). A versioned
  table must match the schema version, and a table without a version marker is version 0.
- Importers: `Rmv2ModelImporter` (id `RMV2`, models and parts) and `Shogun2AnimationImporter` (id
  `ANIM`). Asset keys are pack paths, for example
  `variantmodels\unitparts\japan\heads\ashigaru\mesh.variant_part_mesh`. Bone-bound RMV2 meshes are posed on the model skeleton clip's frame 0 (section 3).
- Textures: `DdsFile` gains the `DX10` extended header, and `DdsBlockDecoder` gains BC7. The
  `ImportedImageDecoder` DDS branch decodes the base mip to RGBA for imported sources and lets the
  materializer regenerate mips, the same route as C10a DDT. W3D textures keep their GPU path.
  Tangent frame (`tangent_handedness.py`): stored tangents and binormals follow the standard
  UV-derived handedness on uv set 0 (100% of 7,216 Armstrong gun triangles, 93.8% or more on the
  castle gate). Tangents and binormals pass through unchanged and G is used as stored, with no
  green flip.
- MRA maps: the channel roles are measured in section 4 ("Channel findings"). Metallic-roughness
  binds `<stem>_mra.dds` as stored: G is roughness and B is metal. B is near zero in two of three
  sets, so parts render dielectric. Occlusion binds the same file with R taken from A
  (`OcclusionFromAlpha`). Normal binds `<stem>_normal.dds` with R taken from A, G as stored, B
  reconstructed from X and Y, and A set to 255 (`NormalXInAlphaYInGreen`). R of MRA is not used.
  The remap runs after decode (`ImportedChannelRemap`); the pack is not modified.
- VMPF positions: the bind pose of a skinned (format 1) part is the frame 0 world transform of its
  reference clip: `shogun2_tpose.anim` for the man skeleton and `horse_base.anim` for the horse
  skeleton (section 4, "Skinning storage"). `AnimFile` is the minimal version 1 reader added by
  WI-C12b-04 (bone table, frame access, world transforms). WI-C12c-02 extends it into the animation
  reader. `campaign_ship` (5 files) and the version 0 skinned part with no skeleton name stay unmapped
  and fail with a named message.
- Colour masks: the faction tint is baked into the base colour texture at import. A part is tinted
  when its stem has a base colour, a `_colour_mask.dds`, a non-zero blend, and a faction is requested.
  The rule is the game shader's per-slot lerp, `c = lerp(c, F<n>*c, mask.<channel>*blend.<n>)` for
  `n` = 0, 1, 2, applied in sequence on linear values (`fx__variantstandardfragments.hlsl` lines 87 to
  96). Faction triples come from `faction_uniform_colours` (per faction) and `uniform_to_faction_colours`
  (per uniform and role, overriding the faction row). Slot order 0, 1, 2 equals table order and is
  inferred. The blend is the xyz of the part's `faction_col` vec4, or (1, 1, 1) when the part has none
  (assumption). The baked image is an embedded uncompressed 32-bit TGA (no PNG encode); legacy `_diffuse` sets
  and parts without a mask are unchanged. Known gaps: `fac` and `facti` are not read; the distance fade tint
  (`faction_colours[4]`) is not applied; the bake loop is about 20 ms per atlas; texture decode
  (DDS block decode through the shared decoder) is the floor, about 3.5 s for the 14 bakes of the squad
  in the proof run, so the squad composition with tint takes about 3.8 s. The decode cost is tracked by OP #1262 (cut the SHOGUN 2 tint bake decode cost below 1 s per squad).
- Composition: `Shogun2UnitVariantComposer` picks each slot's choice uniformly (duplicates in a
  slot weight a choice naturally) by a `System.Random` seeded with FNV-1a 32-bit over the UTF-8
  bytes of `{seed}|{unitKey}|{role}|{soldierIndex}`. Mount variants use the real `mount_variants`
  weights with role `mount`. Parts are cached per composition batch. The merged `ImportedModel`
  carries the reference clip skeleton with Embedded origin. Composition runs once per soldier,
  never per frame.
- Install discovery: `SHOGUN2_PATH` names the install root that holds `data/`. Tests that need it
  are `Category=Interactive`, like the EE2 and AoE3 tests.
- `ImportedMesh.Indices` is `ushort`: an RMV2 or `VMPF` mesh over 65,535 vertices fails with file and
  mesh name; no SHOGUN 2 split rule is needed unless the investigation finds one.
- Animation text resolver: `AnimationTableSet`, `FragmentFile`, `MatchedCombatFile`, and
  `AnimationMarkerFile` in `Panopticon.FileFormats.Shogun2` parse the section 5 text classes.
  `Shogun2AnimationResolver` (`src/Panopticon.Simulation/Content/Importing/Shogun2/`) resolves a
  unit in order: DB column, animation table, fragments, slot, then the seeded pick. Marker sidecars
  use the lenient first-token rule of section 5.
- Custom tables: `animations\custom_animation_tables\animation_tables.txt` is parsed but not used
  for resolution. Its 46 tables repeat the main file with custom fragments appended, and
  `shogun_man_donderbuss` and `shogun_man_musket_trained_sabre` exist only in the main file. The
  main file is the resolution source, so the appended custom fragments are not loaded.

## 10. Risks

- Unknown vertex formats: section 3 and 4 layouts are undecoded, so C12b starts with an
  investigation card before any import code.
- Composite cost: like C9, composition happens once per seed and hands B5 a merged result.
- LZ4 throughput: models packs are over 5 GB each; entries decode lazily per open, never per pack.

## 11. Architecture diagrams

Types marked new are added by C12 cards (or by C9a and C10a if they land first); the rest exist
today.

```mermaid
classDiagram
  class FileSystem {
    GetFile(path) FileSystemEntry
    GetFilesInDirectory(path, pattern, option)
  }
  class BigFileSystem
  class PackFileSystem {
    new
    PackFileSystem(dataDirectory)
    GetFile(path) FileSystemEntry
  }
  class PackFile {
    new
    Read(stream, path) PackFile$
    Variant
    Entries
  }
  class PackEntry {
    new
    Path
    Offset
    UncompressedSize
    StoredSize
  }
  class Lz4BlockDecoder {
    new
    Decode(source, destination)$
  }
  class DbTable {
    new
    Read(stream, path, schema) DbTable$
    Rows
  }
  class Shogun2DbSchema {
    new
    Units
    BattleEntities
    MountVariants
    UnitStatsLand
    Uniforms
  }
  FileSystem <|-- BigFileSystem
  FileSystem <|-- PackFileSystem
  PackFileSystem --> PackFile : one per .pack
  PackFile --> PackEntry
  PackFileSystem ..> Lz4BlockDecoder : flag 0x20 entries
  DbTable ..> Shogun2DbSchema

  class Rmv2File {
    new
    Read(stream) Rmv2File$
    Version
    Lods
  }
  class VmpfFile {
    new
    Read(stream) VmpfFile$
    Vertices
    Influences
  }
  class VrntFile {
    new
    Read(stream) VrntFile$
    Slots
  }
  class AnimFile {
    new
    Read(stream) AnimFile$
    FrameRate
    Bones
    Frames
  }
  class AnimationTableSet {
    new
    Parse(text) AnimationTableSet$
  }
  class FragmentFile {
    new
    Parse(text) FragmentFile$
  }

  class IModelImporter
  class IAnimationImporter
  class AssetImportContext {
    FileSystem
  }
  class Rmv2ModelImporter {
    new
    Id RMV2
    ImportModel(name, context)
    ImportSkeleton(name, context)
  }
  class Shogun2AnimationImporter {
    new
    Id ANIM
    ImportAnimation(name, context)
  }
  class Shogun2MaterialConverter {
    new
    Convert(textureDirectory, context) ImportedMaterial
  }
  class Shogun2UnitVariantComposer {
    new
    Compose(variantPath, skeleton, seed, context) ImportedModel
  }
  class Shogun2AnimationResolver {
    new
    Resolve(unitKey, slot, context) Shogun2ClipChoice
  }
  IModelImporter <|.. Rmv2ModelImporter
  IAnimationImporter <|.. Shogun2AnimationImporter
  Rmv2ModelImporter --> Rmv2File
  Rmv2ModelImporter --> VmpfFile
  Rmv2ModelImporter --> Shogun2MaterialConverter
  Rmv2ModelImporter --> AssetImportContext
  Shogun2AnimationImporter --> AnimFile
  Shogun2UnitVariantComposer --> VrntFile
  Shogun2UnitVariantComposer --> Rmv2ModelImporter
  Shogun2AnimationResolver --> DbTable
  Shogun2AnimationResolver --> AnimationTableSet
  Shogun2AnimationResolver --> FragmentFile

  class ImportedImageDecoder {
    Decode(source, fileSystem) DecodedImportedImage
  }
  class DdsFile {
    FromStream(stream) DdsFile$
    Dx10Header new
  }
  class DdsBlockDecoder {
    DecodeBaseMip(mip, format)$
    DecodeBc7 new
  }
  class ImportedTextureMaterializer
  class ImportedModelMaterializer {
    MaterializeModel(imported, context)$
  }
  Shogun2MaterialConverter ..> ImportedImageDecoder : DDS virtual paths
  ImportedImageDecoder --> DdsFile : DDS magic, imported sources
  ImportedImageDecoder --> DdsBlockDecoder : BC1, BC3, BC7
  ImportedTextureMaterializer --> ImportedImageDecoder
  ImportedModelMaterializer --> ImportedTextureMaterializer

  class Shogun2ProofScenario {
    new
    Run(installation, config, reporter)$
  }
  class StandaloneModelCapture {
    Capture(...)$
  }
  Shogun2ProofScenario --> PackFileSystem
  Shogun2ProofScenario --> Rmv2ModelImporter
  Shogun2ProofScenario --> Shogun2UnitVariantComposer
  Shogun2ProofScenario --> Shogun2AnimationResolver
  Shogun2ProofScenario --> Shogun2AnimationImporter
  Shogun2ProofScenario --> ImportedModelMaterializer
  Shogun2ProofScenario --> StandaloneModelCapture
```

Static import of one model or part (C12b):

```mermaid
sequenceDiagram
  participant S as Shogun2ProofScenario
  participant FS as PackFileSystem
  participant MI as Rmv2ModelImporter
  participant R as Rmv2File or VmpfFile
  participant MC as Shogun2MaterialConverter
  participant MM as ImportedModelMaterializer
  participant TM as ImportedTextureMaterializer
  participant ID as ImportedImageDecoder
  S->>FS: new PackFileSystem(SHOGUN2_PATH/data)
  S->>MI: ImportModel(pack path, AssetImportContext(FS))
  MI->>FS: GetFile(path).Open()
  FS-->>MI: raw or LZ4-decoded bytes
  MI->>R: Read(stream)
  alt unsupported version or signature
    R-->>MI: InvalidDataException(version)
    MI-->>S: rethrow with pack path
  else RMV2 v0-v2 or VMPF v3
    R-->>MI: LODs, meshes, vertices, texture directory
    loop every mesh of LOD 0
      MI->>MC: Convert(texture directory, context)
      MC->>FS: probe texture_basecolor, _mra, _normal, _diffuse
      MC-->>MI: PBR ImportedMaterial with DDS virtual paths
    end
    MI-->>S: ImportedModel
  end
  S->>MM: MaterializeModel(imported, loadContext)
  MM->>TM: GetTexture(VirtualPath .dds)
  TM->>ID: Decode(source)
  ID-->>TM: RGBA base mip, MRA remapped if needed
  MM-->>S: Model
```

Composite animated soldier (C12c):

```mermaid
sequenceDiagram
  participant S as Shogun2ProofScenario
  participant AR as Shogun2AnimationResolver
  participant DB as DbTable
  participant AI as Shogun2AnimationImporter
  participant VC as Shogun2UnitVariantComposer
  participant MI as Rmv2ModelImporter
  participant MM as ImportedModelMaterializer
  participant CAP as StandaloneModelCapture
  S->>AR: Resolve(ashigaru_inf_yari_ashigaru, charge slot, context)
  AR->>DB: units, unit_stats_land, battle_entities, and uniforms rows
  AR->>AR: animation_tables.txt to table, fragment slot to weighted clips
  AR-->>S: clip paths, skeleton type
  S->>AI: ImportSkeleton and ImportAnimation(yari_charge.anim)
  AI-->>S: ImportedSkeleton from bone table, ImportedAnimation with BoneName targets
  loop every soldier index
    S->>VC: Compose(soldier.unit_variant, skeleton, seed, context)
    VC->>MI: ImportModel(part per slot choice)
    MI-->>VC: skinned part
    VC-->>S: merged ImportedModel
    S->>MM: MaterializeModel(merged)
  end
  S->>CAP: Capture frames at fixed times
  CAP-->>S: PNGs, missing-target count 0
```

## Appendix: grounding

| Fact | Location |
|---|---|
| Importer seams | `src/Panopticon.Simulation/Content/Importing/IModelImporter.cs:10`, `IAnimationImporter.cs:10` |
| Format id to importer mapping, glTF only today | `src/Panopticon.Simulation/Content/Importing/ExternalFormatFactory.cs:13` |
| Import context holds a `FileSystem` | `src/Panopticon.Simulation/Content/Importing/AssetImportContext.cs:18` |
| File system base and archive precedent | `src/Panopticon.IO/FileSystem.cs:3`, `BigFileSystem.cs:5` |
| Four bone indices and weights per vertex | `src/Panopticon.Simulation/Content/Importing/ImportedVertex.cs:28`-`:42` |
| 16-bit indices | `src/Panopticon.Simulation/Content/Importing/ImportedMesh.cs:20` |
| House-colour flag on imported meshes | `src/Panopticon.Simulation/Content/Importing/ImportedMesh.cs:30` |
| PBR material with metallic-roughness, normal, occlusion bindings | `src/Panopticon.Simulation/Content/Importing/ImportedPbrMetallicRoughness.cs:21` |
| Image decode rejects DDS for imported sources | `src/Panopticon.Simulation/Content/Loaders/ImportedImageDecoder.cs:64` |
| DDS formats: BC1-BC3, RG8, RGBA8, RGBA16F; FourCC `DXT1/3/5` only, no `DX10` header | `src/Panopticon.Simulation/Data/Dds/DdsImageFormat.cs:3`, `DdsFile.cs:209`-`:226` |
| CPU BC decoder, no BC7 | `src/Panopticon.Simulation/Data/Dds/DdsBlockDecoder.cs:24`-`:26` |
| Materializer and mip regeneration | `src/Panopticon.Simulation/Content/Loaders/ImportedModelMaterializer.cs:27`, `ImportedTextureMaterializer.cs:141` |
| Capture helper | `src/Panopticon.Tools.TestHarness/StandaloneModelCapture.cs:42` |
| Proof scenario precedent | `src/Panopticon.Tools.TestHarness/BuiltInScenario.cs:18` (`Ee2NifProof`) |
| Interactive install-env test precedent | `test/Panopticon.Simulation.Tests/Content/Importing/Ee2NifImportTests.cs:17`, `:27` |
| In-repo decompressor precedent | `src/Panopticon.FileFormats.RefPack/` |
