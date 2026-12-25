# Deep Dive: Rise of Legends models (C11a, C11b, C11c)

> Expands phases C11a, C11b, and C11c of [Track C: External Models & Animations](../track-c-external-assets.md).
>
> Audience: human design for reading Rise of Nations: Rise of Legends `.big` archives and importing
> `.bh3` models and `.bha` animations through the C1-C3 contracts.

Purpose: add a fantasy and steampunk external format family. Rise of Legends is not Gamebryo: no
file carries a NIF header. It uses Big Huge Games' RTS2 engine with its own chunked model format,
descended from Rise of Nations. The C4a NIF reader does not apply; the C1 seam, skin and clip data
model, DDS decoding, and test harness do.

Facts below were measured on 2026-10-14 against operator-supplied game files with temporary Python
parsers outside the repository.

---

## 1. Scope

C11a supports:

- an installed game directory located by its `BIGS/` folder;
- `.big` WAR-BUILDER archives (header u32 `11`, u8 `1`, UTF-16 `WAR-BUILDER`, entry count),
  per-entry zlib payloads, exposed as a read-only, case-insensitive `FileSystem`;
- explicit failures for the nine config archives with the variant header, none of which hold
  models.

C11b supports:

- the chunk container (u32 size including the 8-byte header, u16 id, u16 child count);
- `.bh3` static meshes: positions (2), normals (3), tangents (8), UVs (4) with their own count, u16
  indices (5), bone tree (6, 7, 111) with per-bone vertex ranges, bounds and attach points (13-18);
- rigid per-bone skinning from the bone vertex ranges;
- DDS textures (stored with a `.tga` extension) and `data/unit_materials.xml` mapped onto C3
  metallic-roughness: `diffusemap` and `normalmap`; team colour is baked into base colour at import
  (section 4.2).

C11c supports:

- blended skins from chunks 51 and 50 (per-vertex u32 reference and float weight), after their
  semantics are confirmed;
- `.bha` per-bone key tracks (chunk 8 nodes, chunk 7 keys, chunk 130 flags) resampled to C1 TRS
  channels;
- `data/unit_graphics.xml` LODs, skeleton attachments (`EXISTREF`), and
  `data/unit_skeletons.xml` stance animations with weighted clip lists.

C11 rejects or defers:

- undecoded chunk ids (70, 90, 110, 113, 114): skipped with a diagnostic listing the id and file;
- `.pfb` prefabs, SpeedTree `.spt`, `.fx` effect parity, and timed `<EVENT>` entries;
- extraction from installer repacks (section 2).

## 2. Install and packaging

Game data ships as 92 `BIGS/*.big` archives (616 MB). Each entry is a UTF-16 path, u64 zero, u32
offset, u32 size, u32 zero, u32 time, and a UTF-16 extension; each payload is a u32 compressed
length plus a zlib stream. 83 of 92 archives parse with this layout. Installed verification with
the committed reader measured 77 readable, 15 unsupported, and 0 failed (section 4.1).

The operator's copy is an installer repack (Inno Setup 5.5.0 over AES-encrypted FreeArc archives
with SREP preprocessing). It extracts on Linux with patched third-party tools, but that pipeline
is too fragile to depend on, and a repack is not a retail source. C11 reads an installed game
directory only.

| Extension | Count | Content |
|---|---|---|
| `.bh3` | 783 | meshes and skeletons |
| `.bha` | 1927 | bone-track animations |
| `.tga` | 3771 | DDS payloads: 3073 DXT5, 324 DXT1, 374 ARGB32, no mipmaps |
| `.pfb` | 1321 | prefabs in the same chunk container |
| `.xml` | 3359 | unit bindings, 1483 tagged `bxml` |

All 783 `.bh3` and 1927 `.bha` files parse cleanly as chunk trees.

## 3. Unit binding

1. `data/unitrules.xml`: each `<UNIT>` has a name, stats, and `<GRAPH>` type.
2. `data/unit_graphics.xml` (355 units): `<MODEL file="..._LOD_0.BH3">`, nested `<LOD level>`,
   `<SKELETON name>` with `EXISTREF` attachments, `<MATERIAL name="x.fx">`.
3. `data/unit_skeletons.xml` (436 skeletons): `<STANCEANIM anim="Idle|Walk|...">` with weighted
   `<ANIM file="...bha">` entries.
4. `data/unit_materials.xml`: material name, base material (for example `UnitDot3teamcolor.fx`),
   and texture roles.
5. `data/ammo.xml` (text copy in `multiplayer_data.big`): AMMO rows keyed by name; an attachment
   `EXISTREF` `ref_name` selects the row, which carries the attachment model and its `Simple0`
   texture or material.

## 4. Proof units

| Unit | Model (archive) | Stats | Clips and textures |
|---|---|---|---|
| `ASSASSIN` (Vinci) | `art/units/vinci/assassin_lod_0.bh3` (`vinci_units.big`) | 1442 verts, 1393 tris, 83 bones, weighted | `Imp_Musk_*.bha`; `assassin_{diffuse,dot3,tc}_512.tga` |
| `ZEKE` (Vinci vehicle) | `art/units/vinci/zeke_lod_0.bh3` | 463 verts, 248 tris, 33 bones | scout and siege forms share the mesh |
| `JAGUARKNIGHT` (Cuotl) | `art/units/cuotl/jaguarknight_lod_0.bh3` (`cuotl_units.big`) | 1267 verts, 748 tris, 38 bones, weighted | stance clips from `unit_skeletons.xml` |

Backup: `AIR_DESTROYER` (`air_destroyer_lod_0.bh3`) with a propeller-spin clip.

### 4.1 Installed verification (C11a)

The committed WAR-BUILDER reader was run against the installed game on 2026-12-24
(`WarBuilderArchiveInstalledTests`, `WarBuilderRiseOfLegendsProofUnitTests`; set
`RISE_OF_LEGENDS_PATH`). Measured census and deviations from the sections above:

| Measure | Deep dive | Installed |
|---|---|---|
| Archives readable / unsupported / failed | 83 / 9 / - | 77 / 15 / 0 |
| Physical entries | - | 20199 |
| Unique paths | - | 10077 |
| Unique `.bh3` / `.bha` / `.tga` / `.pfb` / `.xml` | 783 / 1927 / 3771 / 1321 / 3359 | 783 / 1927 / 3771 / 1321 / 1903 |
| Unique XML path/tag pairs (`bxml`) | - | 3385 (1483) |
| Loose `art/` files (`.bh3` / `.bha` / `.tga`) | - | 114 (21 / 0 / 9) |

The installed tree has 1903 unique `.xml` paths and 3385 unique XML path/tag pairs, of which 1483
are `bxml`; the counting basis of the deep dive's 3359 is unknown.

Unsupported archives:

| Archives | Size (bytes) | Reason |
|---|---|---|
| `BIGS/gametextablemgr.big`, `BIGS/ui_render_manager.big`, `BIGS/game_constants.big` | 57589, 1248, 1630 | header flags 1 |
| `BIGS/patch8/gametextablemgr.big`, `BIGS/patch8/ui_render_manager.big`, `BIGS/patch8/game_constants.big` | 61756, 1248, 1628 | header flags 1 |
| `BIGS/patches/patch1/game_constants.big`, `BIGS/patches/patch7/game_constants.big` | 1626, 1628 | header flags 1 |
| `BIGS/soundinfo.big` | 111505 | header flags 2 |
| `BIGS/game_eye_candy_dish.big` | 4421917 | header flags 21 |
| `BIGS/patches/patch4/strings.big` | 5422896 | magic `PLAYTEST-10` |
| `BIGS/patches/patch5/multiplayer_data.big`, `patch5/strings.big`, `patch6/multiplayer_data.big`, `patch6/strings.big` | 1383861, 6377636, 1383862, 6357162 | magic `DESKTOP-MATT` |

The install root has no executable, so `bigmanifest.xml` (23141 bytes) is the only version source.
`bigmanifest.bxml` (29532 bytes) additionally carries `.\PATCHES\PATCH7\`, `PATCH8\`, and `PATCH9\`
strings; the XML lacks them, and no patch9 directory exists on disk.

| Patch | Version | Build | Rules | Assets | Milestone |
|---|---|---|---|---|---|
| RC7 | 0.6.4.20 | 1 | 0 | 0 | 13 |
| PATCH1 | 0.6.4.20 | 1 | 1 | 0 | 13 |
| PATCH2 | 0.6.5.17 | 1 | 0 | 0 | 13 |
| PATCH3 | 0.6.5.17 | 1 | 0 | 0 | 13 |
| PATCH4 | 0.6.6.14 | 1 | 0 | 0 | 13 |
| PATCH5 | 0.6.6.14 | 1 | 0 | 1 | 13 |
| PATCH6 | 0.6.6.14 | 1 | 0 | 2 | 13 |

Proof assets resolve from the real install; each payload's first u32 equals its length. Sizes in
bytes; `vinci_units.big` is 45994066 bytes, `cuotl_units.big` is 20176326, `data.big` 905279,
`multiplayer_data.big` 1444461, `mod_data.big` 688196; `BIGS/` totals 615952801.

| Relative path | Archive | Size |
|---|---|---|
| `art/units/vinci/assassin_lod_0..3.bh3` | vinci_units.big | 88644, 125252, 160576, 195715 |
| `art/units/vinci/zeke_lod_0..1.bh3` (LOD 2 and 3 reuse lod_1) | vinci_units.big | 28221, 51465 |
| `art/units/cuotl/jaguarknight_lod_0..3.bh3` | cuotl_units.big | 71606, 137037, 165432, 213110 |
| `art/units/vinci/assassin_{diffuse,dot3,TC}_512.tga` | vinci_units.big | 262272 each, 512x512 DXT5 |
| `art/units/vinci/zeke_{diffuse,dot3,team}_256.tga` | vinci_units.big | 65664 each, 256x256 DXT5 |
| `art/units/cuotl/jaguar_{diffuse,dot3,team}_256.tga` | cuotl_units.big | 65664 each, 256x256 DXT5 |

Stance clips from `unit_skeletons.xml`; each resolved clip's first u32 equals its length:

| Skeleton | Stances | ANIM refs | Distinct | Resolved | Total bytes | Idle/Walk refs |
|---|---|---|---|---|---|---|
| Assassin | 23 | 41 | 29 | 28 | 1569131 | 3 / 2 |
| Zeke | 16 | 27 | 25 | 25 | 1620866 | 4 / 1 |
| JaguarKnight | 16 | 34 | 20 | 20 | 1664695 | 3 / 1 |

Known gaps:

- XML precedence: `data/unit_graphics.xml`, `data/unit_skeletons.xml`, and `data/unit_materials.xml`
  resolve to the binary `bxml` copies in `data.big` (504516 / 1676348 / 155072 bytes). The tests
  parse the text copies from `multiplayer_data.big` (715943 / 2666775 / 169268 bytes), which are
  byte-identical across base and patches.
- Patch precedence: the reader's earlier-sorted-wins order returns the base `mod_data.big`
  `unitrules.xml` (589284 bytes), not the patch8 copy (589283); base and patch copies differ.
  Proof meshes, textures, and clips are single-copy, so they are unaffected.
- `art/units/vinci/imp_musk_shot_1.bha` (Assassin stance Shot) is missing from every archive.
- `assassin_{diffuse,dot3,TC}_1024.tga` (Assassin_hi.fx, LOD 3) are absent from every archive.
- No `unitrules.xml` `<UNIT>` carries `<GRAPH>ASSASSIN</GRAPH>`; the ASSASSIN graphics unit has no
  unit rule. `ZEKE` and `JAGUARKNIGHT` exist.

### 4.2 Installed verification (C11b)

The committed importer was run against the same installed game on 2026-12-24 (section 4.1
environment). Layout: the root holds [1000 exporter info (version 10 or 11), 1 mesh, 6 bone tree,
optional 70, optional 90, 13 bounds]. Positions, normals, and tangents are float3 per skin entry
(count P); UVs are per render vertex (count U <= P); u16 indices address render vertices. Chunk 51
is the per-skin-entry render vertex reference and chunk 50 the weight (weights sum to 1, up to 11
influences per render vertex); unskinned meshes have P = U. A bone record (id 7, or the variant
111, which adds a sized block) carries vertex start and count over skin entries, a name, a
quaternion xyzw (the bind rotation applies its inverse), a translation, a scale, and u32 flags;
flags bit 0x200 adds 8 bytes. UVs import as (u, 1 - v). Positions, normals, and bone translations
cross the source-to-engine boundary as (x, y, z) to (x, -y, z), bind rotations as (x, y, z, w) to
(-x, y, -z, w) after the inverse, and every triangle swaps its second and third index, because
reflection flips winding; UVs and scales are untouched.

Stored BH3 data is Z-up with units facing +X and joints named "R" at +Y; read as right-handed, as
the engine does, that is the anatomical left: measured on the raw source data, the Assassin
right-hand pivot sits at y = +55.2 and the Jaguar Knight's at +45.8, 277 of 277 archived rigs with
both hand bones hold R at greater Y than L in the raw data (275 of them import; kahanwalker_lod_0
and kahan_peasant_lod_0 fail on non-finite positions), and units face +X (toes; walk clips of the
Assassin and Jaguar Knight). The Generals Ranger has its right hand and rifle at -Y, and the
Ranger, used as the engine reference, is imported without reflection, so a pass-through import
rendered every Legends model mirrored. The reflection establishes anatomical correctness in this
engine; parity with the original game's renderer is unverified. Heights and scale are unchanged.

Team colour is baked into base colour at import with the game's compiled `unitdot3teamcolor` pixel
shader: out = lerp(diffuse, teamColorMap.r x teamColor, teamColorMap.a).

Import census:

| Content | Total | Result |
|---|---|---|
| Archived `.bh3` | 783 | 413 imported, 366 imported with diagnostics, 2 unsupported, 2 failed |
| Loose `art/` `.bh3` | 21 | all imported with diagnostics |
| `.tga` | 3771 | 324 DXT1, 3073 DXT5, 374 uncompressed 32-bit |

The unsupported meshes are `dirigible_cargo_01` and `dirigible_cargo_02` (two mesh pairs); the
failures are `kahanwalker_lod_0` and `kahan_peasant_lod_0` with non-finite positions.

Measured proof units; the section 4 vert figures are skin entries:

| Unit | Skin entries | Render vertices | Triangles | Bones | XML scale | Height (engine units) |
|---|---|---|---|---|---|---|
| ASSASSIN | 1442 | 1253 | 1393 | 83 | 1.8 | 4.217 |
| ZEKE | 463 | 457 | 248 | 33 | 1.9 | 8.181 |
| JAGUARKNIGHT | 1267 | 1019 | 748 | 38 | 2.4 | 6.261 |

The Generals Ranger measures 4.453 engine units tall; the height ratios are 0.95, 1.84, and 1.41.

Limitations:

- `LegendsToEngineScale` 0.012571 is a provisional calibration (Ranger ground-to-head over the
  Assassin head pivot), not a metre conversion.
- The Assassin team mask (`assassin_TC_512` alpha) is entirely zero, so it renders no team colour.
- The 1024 textures are absent and base 512 assets are used; no unit rule references the ASSASSIN
  graphics unit (section 4.1).
- XML comes from the text copies in `multiplayer_data.big`, not the effective patched set
  (OP #1282).
- Skinning blends up to four influences per render vertex (section 4.3); bind positions still come
  from the dominant influence entry.
- The team map's specular channels and the normal-map green convention are not verified or mapped.
- PBR renders markedly darker than the fixed-function Ranger; a diagnostic showed the normal map is
  not the cause and the renderer lighting is unchanged.

### 4.3 Installed verification (C11c)

The committed BHA importer and converter were run against the same installed game (section 4.1
environment). Clip census:

| Clips | Imported | Unsupported (`multi_root_track_tree`) | Unsupported (`timeline_sum_mismatch`) |
|---|---|---|---|
| 1927 | 1833 | 65 | 29 |

`timeline_sum_mismatch` marks a non-root track whose key sum outlasts the root track; those clips
are not proven malformed.

Key timing: a stored key duration is the interval to the next key; key 0 sits at t=0, and the clip
length is the root track's duration sum. Corpus evidence: 90507 of 90542 tracks (1927 clips) end in
a zero-duration key, and the other 35 (duration 1/30 s) hold the last key to the end; static
two-key tracks are stored as [length, 0]. The earlier cumulative-end reading produced a visible
walk-loop pop. The 1/30 s grid is observed, not proven as a unit rule. The RoN converter keeps its
own cumulative-end reading; it has not been checked against this evidence.

Format key `ROL_BHA`: `<UNIT>#stance=<name>&seed=<n>&lod=<n>` (seed and lod optional, default 0).
Skinning blends up to four influences per render vertex.

Attachments: a stance Exist event carries a ref, which selects the LOD's `EXISTREF` entry by name;
its `ref_name` selects an AMMO row in `data/ammo.xml` (section 3), and the row supplies the model
and its `Simple0` texture or material. No offset, rotation, or scale is stored in the XML. The
musket BH3 also carries undecoded chunk 70 (4 bytes), skipped with a diagnostic.

Placement rule, inferred: the attachment world transform is the rotation of the node's stored BH3
quaternion through the Y-reflection boundary (section 4.2) x the posed node transform, with zero
offset; the attachment imports at bind scale 1,
so the unit factor applies once (the musket long axis measures about 3.06 engine units). Exist
windows are read as milliseconds (inferred); only a window from 0 to at least the clip length is
drawn, and any other window is diagnosed `attachment_window_unresolved` and not drawn. Retarget
re-derives a track whose source parent bone differs from the target parent bone, keeping the
source hand-relative pose: Assassin `grip0 $$$` sits under `Bip01 R Hand` on the model, while in
the clip source `imp_musk_lod_0` it sits under the root, so a direct copy would place the musket
about 150 source units from the hand.

Proof: the TestHarness built-in scenario `RiseOfLegendsBhaProof` (env `RISE_OF_LEGENDS_PATH` and
`CNC_GENERALS_PATH`, seed 1, 12 fps):

| Unit | LOD | Stance | Clip | Tracks/bones | Duration | Frames |
|---|---|---|---|---|---|---|
| ASSASSIN | 0 | Idle | `Imp_Musk_idle_1` | 23/83 | 4.367 s | 52 |
| ASSASSIN | 0 | Walk | `Imp_Musk_walk_1` | 23/83 | 0.700 s | 8 |
| JAGUARKNIGHT | 2 and 3 | Idle | `jaguarknight_idle1` | 50/50 | 2.700 s | 32 |
| JAGUARKNIGHT | 2 and 3 | Walk | `jaguarknight_walk` | 50/50 | 1.100 s | 13 |

No clip in the table reports a missing target; two runs produced identical hashes (406 entries).
Independent visual review of v3: the idles and the Assassin walk body motion pass. The Jaguar walk
on both LODs is a concern: a brief forepaw pitch at frames 04 to 05 and 11 to 00; loop closure was
measured at 0 translation delta, so it is in the clip data. No new skinning defect after the
reflection. The musket follows the right arm through both loops. Placement is a concern: a small
gap between butt and hand, and in the walk it overlaps the face in close and side views,
penetration unconfirmed. Natural grip fails: open fingers, no closed grip or clear shoulder
support. Measured, log only: per frame the closest distance from the 53 right hand and finger
vertices to the musket surface is 0.069 to 0.073 engine units in idle and 0.072 to 0.082 in walk.
This does not show whether the musket looks held. The Assassin scale still does not establish
grounding: its soles and the reference figure's soles both sit above the ground line. The musket
built into the source musketeer mesh is carried the same way on the same clips; measured against
it, the rule differs by a rotation of 11.18 degrees and by a vertex distance of mean 0.27 and max
0.49 engine units, with 64 of 68 musket vertices coinciding exactly under one rigid transform
(registration). The difference is not applied: the grip rule stays inferred pending evidence.
Handedness: the Y reflection (section 4.2) covers the bind pose, animation keys, retargeting, and
attachments, and establishes anatomical correctness in this engine; renderer parity is unverified.
Evidence files: `c11c-rol-bha-v3-*.gif` (Assassin clips add close, side, farside, and
back views), `c11c-rol-bha-v3-scale-*.png`, `frames/c11c-rol-bha-v3/`, and the reference
`c11c-musket-authored-vs-rule-v1.png` (authored mesh musket green, rule placement red, on the
source skeleton), which predates the reflection and shows source-space data.

Limitations:

- Assassin Walk seed 3 (`imp_musk_walk_2`) fails `target_missing` (`BONE05`).
- Models blending more than four distinct bones on a render vertex (67 of the 781 parsed archived
  models; 779 of 783 import in total) import as a static bind pose only: the whole model goes
  through the dominant-influence rigid path, one bone per vertex with weight 1, under the
  `skin_influence_static_only` diagnostic, with no four-slot truncation, no partial blending, and
  no fallback. The Jaguar LOD 1 model is one of them (12 over-limit render vertices, maximum 6
  bones). Clip import and animation binding for such a model are refused unsupported
  (`skin_influence_limit`); the guard covers clip playback, not direct bone manipulation by game
  code.
- `art/units/vinci/imp_musk_shot_1.bha` is absent from every archive (section 4.1); no substitute
  is imported.
- Only Ammo attachments on the Exist events are drawn; projectile and effect attachments are not.
- 60 Assassin bones carry no track and keep the bind pose.
- The catalog needs the text XML from `multiplayer_data.big` injected, because the merged file
  system serves the binary XML copies (section 4.1; OP #1282).
- Foot planting and sliding are not verified (no floor marker).

## 5. References

- github.com/ptasev/Rise-of-Nations: C# BH3/BHA reader for Rise of Nations (chunks 0-7, `float4`
  positions, rigid skinning), 010 Editor templates, and a Blender add-on. No license is published,
  so it is a factual reference only and no code is copied. It does not cover the Rise of Legends
  chunks.
- No public specification exists for the WAR-BUILDER `.big` container or the later chunks.
- No Rise of Legends asset is committed.

## 6. Phase split

| Phase | Deliverable | Proof |
|---|---|---|
| C11a | Game-directory locator, `WarBuilderBigFileSystem` | 83 archives enumerate; the proof models resolve with recorded sizes |
| C11b | Chunk reader, BH3 static mesh, rigid skin, DDS materials on C3 PBR | Assassin, Zeke, and Jaguar Knight render textured with team color beside a Generals Ranger |
| C11c | Blended weights, BHA clips, stance and LOD binding, attachments | Assassin and Jaguar Knight idle and walk stances bind with no missing targets and capture deterministically |

## 7. Risks

- Chunk 51 and 50 semantics are confirmed: multi-influence positions coincide within 0.06 source
  units for the bind pose (section 4.2), and blending is verified under animation (section 4.3).
- The `.bha` key time unit and encoding question is resolved by the corpus reading: a key duration
  is the interval to the next key with key 0 at t=0 (section 4.3); the 1/30 s grid is observed, not
  proven as a unit rule.
- Coordinates are 3ds Max Z-up with a per-unit XML `scale`. Source rigs are mirrored relative to
  the engine (joints named R at +Y); the model importer reflects Y once at the source-to-engine
  boundary (section 4.2), and the animation and attachment importers reuse the same
  boundary for keys.

## 8. Architecture diagrams

`†` Placeholder. Class and sequence diagrams grounded in the C1 importer seam, the C3 materializer,
and the new BIG and chunk readers are required before the first C11 source-edit card is marked
`Ready`.
