# Deep Dive: SAGE-family W3D models (C8a, C8b, C8c)

> Expands phases C8a, C8b, and C8c of [Track C: External Models & Animations](../track-c-external-assets.md).
>
> Audience: human design for loading Battle for Middle-earth, Battle for Middle-earth II, and Rise
> of the Witch-king W3D models alongside Generals and Zero Hour through the existing W3D path.

Purpose: make the BFME-family model corpus usable as art for Panopticon units. These games share
the Generals W3D container, so the work extends the native W3D reader and its C1 adapters instead
of adding a fourth external importer. Gameplay INI import (hordes, `ChildObject`, `.inc` includes)
is out of scope; it belongs to [Track D](../track-d-gameplay-expansion.md) D3 and
[ModCollector](../plans/mod-collector.md).

Sections 2 and 3 were measured on 2026-10-14 against operator-supplied BFME, BFME2, RotWK, and Zero
Hour installs, using the repository's own `Panopticon.FileFormats.Big` and
`Panopticon.FileFormats.W3d` readers from a throwaway console app outside the repository. Section 4
was measured on 2026-12-28 by the installed corpus test.

---

## 1. Scope

C8a supports:

- a headless parse of every `.w3d` in BFME, BFME2, RotWK, and Zero Hour through the per-game path
  resolvers, with RotWK layered over BFME2;
- unknown chunks and malformed chunk sizes reported as per-file diagnostics instead of aborting the
  load;
- a checked-in golden list of the known-bad corpus files (names only, no asset bytes).

C8b supports:

- static bind-pose meshes at mesh version `0x40002` (BFME) and `0x50000` (BFME2, RotWK);
- every `0x50000` shader-material family on the native shader-material path (section 6), with
  case-insensitive family names and a diagnostic fallback for families without a shader set;
- per-face shader-material ids and the `WsClassicEnv` texture mapping;
- textures resolved through the per-game texture resolvers;
- a recorded team-color source for the BFME family;
- the `SHDMESH` family (`0x0B00`-`0x0B4B`) decoded, or kept as a named diagnostic by decision.

C8c supports:

- compressed visibility bit channels (imported since OP #569);
- a decision on channel type 15 (`UnknownBfme`), which `W3dAnimationImporter` skips today;
- corpus-wide verification of adaptive-delta and motion-channel decoding;
- animated proofs over the existing two-bone `VERTICES_2` skinning path.

C8 rejects or defers:

- BFME INI gameplay semantics; Panopticon object definitions reference the models as art only;
- `.fx` shader parity; shader materials render through the engine's shader sets, not the original
  effect files;
- EA asset streams (`.manifest`, `.relo`, `.imp`, `.w3x`); none exist in these three games.

## 2. Install and packaging

| Game | BIG magic | `.w3d` | `.dds` | `.tga` |
|---|---|---|---|---|
| BFME | `BIG4` root, `BIGF` under `apt/` | 5914 | 1713 | 1391 |
| BFME2 | `BIG4` root, `BIGF` under `apt/` | 12747 | 3760 | 2485 |
| RotWK | `BIG4` root, `BIGF` under `apt/` | 1867 (delta over BFME2) | 638 | 417 |
| Zero Hour | `BIGF` | 4429 + 7 + 2 | 3496 | 50 |

`BigArchive` already reads both magics. Game definitions `Bfme`, `Bfme2`, and `Bfme2Rotwk` exist in
`Panopticon.Mods.BuiltIn/GameDefinition.cs`, with asset strategies over the BFME path resolvers.
Only `Mods.BuiltIn` references the BFME projects; ReplaySketch, WorldBuilder, and the benchmarks
reference `Mods.Generals` only. No document records a BFME boot.

Zero Hour already boots (`GeneralsZeroHourDefinition`, H2a records zero import diagnostics). The
All `Probe` methods match install files case-insensitively through `InstallationFileProbe`, so the
shipped `Generals.exe` is found on Linux.

Environment variables for the environment locator: `BFME_PATH`, `BFME2_PATH`, `BFME2_ROTWK_PATH`
(requires `BFME2_PATH` for its base game), and `CNC_GENERALS_ZH_PATH` (requires
`CNC_GENERALS_PATH`).

An operator-made extraction of Generals and Zero Hour (per-model folders with copied textures,
plus a ray-grid occlusion report over 7728 models and an older open-geometry report) is an
inspection aid only. Importers read the `.big` archives directly.

## 3. Corpus content

| Game | Mesh / HLod | Animation | Skeleton only | Compressed anim | Mesh version |
|---|---|---|---|---|---|
| BFME | 3065 | 2662 | 177 | 2541 | `0x40002` |
| BFME2 | 5987 | 6156 | 591 | 5413 | 13,711 at `0x50000`, 10,031 at `0x40002` |
| RotWK | 784 | 925 | 156 | 314 | `0x50000` |
| Zero Hour | 2522 | 1883 | 22 | 4 | `0x40002` |

Features Generals does not use:

- shader materials: 6101 meshes in BFME2, 2479 in RotWK;
- tangent and bitangent chunks: 5980 and 2436;
- dual-bone `VERTICES_2`: 401 (BFME), 1113 (BFME2), 707 (RotWK);
- motion channels: 238,102 in BFME2;
- adaptive-delta compressed animation (flavor 1): 5 files in BFME2.

## 4. Parse results

Measured 2026-12-28 by `SageW3dCorpusTests`, one game per run. The golden list of expected failures,
by name and reason code, is `test/Panopticon.Simulation.Tests/Data/W3d/SageW3dCorpus.json`.
Unknown chunks and their handling are described in section 6.

| Game | Files | Parsed | Converted | Parse failures | Conversion failures |
|---|---|---|---|---|---|
| Generals | 4561 | 4561 | 4500 | 0 | 8 |
| Zero Hour | 4436 | 4431 | 4394 | 5 | 13 |
| BFME | 5914 | 5913 | 5730 | 1 | 10 |
| BFME2 | 12747 | 12738 | 12079 | 9 | 74 |
| RotWK | 1867 | 1866 | 1679 | 1 | 30 |

- Generals counts cover all archives in the install, not `W3D.big` alone.
- Zero Hour excludes the nested `ZH_Generals/` Generals copy.
- Before OP #565, shader-family files were counted as both converted and conversion failures. The
  Converted column is the 2026-12-28 measurement after OP #565. The earlier values were 5729 (BFME),
  12072 (BFME2), and 1676 (RotWK). Generals (4500) and Zero Hour (4394) are unchanged.

Parse failures by reason:

| Game | Reason | Files |
|---|---|---|
| Zero Hour | `corrupt-animation` | 5: `UISabotr_*` |
| BFME | `corrupt-animation` | 1: `cusheep_grza` |
| BFME2 | `corrupt-animation` | 5: `guhbtshfb_cinb`, `guhbtshfb_cinc`, `lwbanhfllbst`, `lwbanhnazgul`, `lwbanhwtchkng` |
| BFME2 | `corrupt-chunk-size` | 2: `cuwyrm_cld_skl`, `cuwyrm_cld_skn` (the overrun is in the hierarchy and mesh chunks, not animation) |
| BFME2 | `unknown-mapping-type` | 1: `gugandalfcrstl` (value 67) |
| BFME2 | `decode-error` | 1: `mbtrollpit_sknm` |
| RotWK | `not-w3d` | 1: `readonly-0-rev-2-lwbanhwitchk` (`IFX` magic) |

Corrections to earlier results:

- `SHDMESH` walls `gbmtwalld`, `gbmtwalldramp`, and `gbmtwalle` (BFME and BFME2) parse and roundtrip.
  They fail only at conversion (`shdmesh-render-object`, section 4.1). Identification as the late-W3D
  shader mesh is inferred from the chunk layout, not documented. Layout and decision: section 4.4.
- `mbtrollpit_v1` is not a corrupt animation. See section 4.3.
- `sfe_menuspells` exists only in BFME, BFME2, and RotWK.
- `npc14b` and `npc15b` are in no install.
- Roundtrip-only exclusions: `bbbags`, `psupplies04`, `wbcave_d2a`, and `wbcave_d2c` (BFME2);
  `kbpostgaten_al` and `kbpostgaten_am` (RotWK). All six parse. Before OP #565, all six were conversion failures
  (multi-shader-material, section 4.1).

### 4.1 Conversion hazards

Measured on 2026-10-18 over files that parse, against the W3D adapters as they were then. OP #565
changed the conversion code afterwards. The three OP #565 rows are now zero. The OP #569 row shows
its pre-fix counts; the imported counts follow under Compressed visibility. The whole-model totals below were
re-measured on 2026-12-28.

| Hazard | Where it fails today | Count |
|---|---|---|
| Shader-material families `Default.fx`, `DefaultW3D.fx`, `WaterShader.FX` (fixed by OP #565) | Previously `ShaderResourceManager.GetShaderMaterialResources` threw `KeyNotFoundException`, and `.FX` escaped the case-sensitive `.fx` strip. Now resolved case-insensitively, with the `Simple` fallback and a `W3D200` warning | Before OP #565: 70 meshes in 69 files (68 BFME2, 1 RotWK). Now 0 failures |
| More than one shader-material id per pass (fixed by OP #565) | Previously `W3dMaterialConverter` threw `NotSupportedException`. Per-face ids are now converted | Before OP #565: 6 files, 4 BFME2 (`bbbags`, `psupplies04`, `wbcave_d2a`, `wbcave_d2c`) and 2 RotWK (`kbpostgaten_al`, `kbpostgaten_am`). Now 0 failures |
| `WsClassicEnv` texture mapping (fixed by OP #565) | Previously `MapTextureMappingType` threw `ArgumentOutOfRangeException`. Now mapped to `WsEnvironment` (`W3dMaterialConverter.cs:695`) | Before OP #565: 3 files, `sfe_menuspells` in BFME, BFME2, and RotWK. Now 0 failures |
| Compressed visibility bit channels (fixed by OP #569) | Previously dropped by `ConvertCompressed`. Now imported as visibility channels | Before OP #569: 673 BFME, 1349 BFME2, 2 RotWK animations. Generals and Zero Hour have none |
| Channel type 15 | skipped in all three channel paths; decision in section 6 | 1878 BFME, 44,161 BFME2, 1424 RotWK channels |

Shader-material families: `NormalMapped.fx` 6003 BFME2 and 2476 RotWK meshes, `Simple.fx` 31 and 4.
Both already have shader sets. No `HOUSECOLOR`-prefixed mesh exists in any BFME-family corpus, so
the Generals team-color convention does not apply.

Whole-model and animation conversion failures, measured 2026-12-28 by the corpus test:

| Reason | Gen | ZH | BFME | BFME2 | RotWK |
|---|---|---|---|---|---|
| `missing-render-object` | 8 | 12 | 1 | 48 | 1 |
| `missing-hierarchy` | 0 | 1 | 3 | 4 | 12 |
| `bone-index-out-of-range` | 0 | 0 | 1 | 11 | 2 |
| `skin-bone-out-of-range` | 0 | 0 | 0 | 5 | 15 |
| `unsupported-detail-blend` | 0 | 0 | 1 | 2 | 0 |
| `unsupported-multi-frame-texture` | 0 | 0 | 1 | 1 | 0 |
| `unordered-keyframes` | 0 | 0 | 0 | 0 | 0 |
| `shdmesh-render-object` | 0 | 0 | 3 | 3 | 0 |
| `shader-family` | 0 | 0 | 0 | 0 | 0 |
| `multi-shader-material` | 0 | 0 | 0 | 0 | 0 |
| `ws-classic-env` | 0 | 0 | 0 | 0 | 0 |
| Total | 8 | 13 | 10 | 74 | 30 |

- The earlier 4.1 measurement did not cover whole-model composition or animation conversion. The
  failures above predate C8a.
- Shader family is detected by family name, because the lookup needs a graphics device.
- Before OP #565 the totals were 8, 13, 11, 149, and 34. The three zeroed reasons then held
  shader-family 68 BFME2 and 1 RotWK, multi-shader-material 4 BFME2 and 2 RotWK, and
  ws-classic-env 1 each in BFME, BFME2, and RotWK.
- After OP #565, 69 BFME2 meshes and 1 RotWK mesh use the `Simple` fallback with a `W3D200` warning.
- `skybox01` uses detail colour function `DetailAlt` (10), which `MapDetailColorFunc` does not map.
- `unsupported-multi-frame-texture`: `gbliteball`.
- `unordered-keyframes`: none after OP #571. `iubzrkr_lita` and `iusiegball_atka` failed before the bit 15 fix (section 4.2).
- Missing data: in six sampled files, the named render objects are absent even ignoring case
  (sampled, not all). Of eight sampled missing hierarchies, seven are in no install's archives.
  `uiter_local_skl` exists under `data/english/art/w3d/` (Zero Hour), which the W3D path resolver
  does not search.

Compressed visibility (OP #569):

- (measured) Every `.w3d` scanned: BFME has 2283 compressed visibility channels in 673 animations, BFME2 3371 in 1349, RotWK 2 in 2. Generals and Zero Hour have none, so their output is unchanged.
- (measured) The corpus test converts animations only from files without render objects, so it counts 923 BFME, 1923 BFME2, and 2 RotWK imported channels. The rest are in files with render objects. `iusiegball_atka` (BFME2) converts after OP #571; it failed before the bit 15 fix.
- (measured) Bit 31 of the time code is the value. Seven animation names carry bit data both compressed and uncompressed. Six of them match on 28 channels, frame for frame under the importer's rule (10668 frames). The seventh, `GBFARM_SKL.GBFARM_IDLA` (4 channels on pivots 4 to 7), has no uncompressed channel with the same pivot and type. Inverting the bit (flipping each datum, keeping the default) mismatches 9128 of the 10668 frames. `W3dTimeCodedBitDatum` is unchanged.
- (documented) EA's GPL Generals source (`motchan.cpp`, `TimeCodedBitChannelClass::Get_Bit`) reads bit 31 the same way (`W3D_TIMECODED_BIT_MASK` is 0x80000000 in `w3d_file.h`) and holds the value until the next time code.
- (measured) That source returns the first datum's value for frames before the first time code; the importer uses the channel default. They differ on 4 BFME2 channels (`mumumakildieaa`, `mumumakildieca`, `mumumakilvdiafa`, `mumumakilvdicfa`: one datum at frame 385, default visible). Under the source's rule those channels differ from their uncompressed BFME twins on 1540 frames (4 x 385). The twins stay visible until frame 385, so the default is used.
- (unknown) What the BFME2 engine does for frames before the first time code.

### 4.2 Already supported

| Feature | Existing support |
|---|---|
| `0x50000` mesh chunks, shader materials, tangents, `VERTICES_2`, `NORMALS_2` | Parsed by `W3dMesh`; converted by `W3dMeshConverter` and `W3dMaterialConverter` |
| Two-bone skins (397 BFME, 1095 BFME2, 633 RotWK weighted meshes, including Mumakil `MUMAKIL_MESH` and wolf rider `BROWNWOLF01`) | `ImportedVertex.SecondaryPosition` feeds `in_Position1`; `Mesh.h` skins position 1 by bone 1 |
| Adaptive-delta flavor 1 and motion channels (Delta4, Delta8, TimeCoded) | Decoded by `W3dAdaptiveDeltaCodec` and `IW3dMotionChannelData`, converted in `ConvertCompressed` |
| Multi-LOD `HLod` (38 BFME2 files) | `W3dModelImporter` imports `Lods[0]` |
| BFME2 sub-directory model paths | `PathResolvers.Bfme2W3d` (`art/w3d/<first two letters>/`) |
| Compressed visibility bit channels | Imported by `ConvertCompressed` (OP #569) |

(measured, OP #571) `SageW3dAnimationCorpusTests` checks every file with an animation chunk, with or without render objects. No clip is excluded. Checks on imported keys: at least one keyframe; non-decreasing times; times within [0, duration]; quaternion length within 1e-3 of 1; finite translation values. The one-tick tolerance was not needed (0 keyframes in any game). All checks pass in all three games.

- BFME: 2661 clips, 146,209 channels. No motion channels and no delta-coded channels.
- RotWK: 925 clips, 50,048 channels. No motion channels and no delta-coded channels.
- BFME2: 6151 clips, 337,903 channels. Motion channels checked, by delta type: TimeCoded 42,430 (2683 clips), Delta4 141,513 (3850 clips), Delta8 39,320 (2876 clips).
- BFME2 adaptive-delta flavor 1: `dudain_atka`, `dudain_atnb`, `dudain_chra`, `dudain_idla`, and `dudain_runb` convert, have Flavor AdaptiveDelta4, have adaptive-delta channels, and pass all checks.
- BFME2 clips that failed before the bit 15 fix (below) now convert: `aubomship_a`, `autransship_a`, `eubomship_a`, `mugrond_dieb`, `iubzrkr_lita`, and `iusiegball_atka`. The manifest has no `unordered-keyframes` entries.

(measured, OP #571) Raw delta-decoded quaternion length, read from the source before renormalisation. Each route is checked against a limit of 0.125 (adaptive), 0.06 (Delta4), and 0.02 (Delta8):

| Route | Keys | Over 1e-3 | Over 1e-2 | Largest error (clip, pivot, key) |
|---|---|---|---|---|
| Motion `Delta4` | 5,447,388 | 623,788 | 8461 | 0.054 (`gubanner_atnb`, 35, 83) |
| Motion `Delta8` | 542,855 | 121,655 | 9 | 0.018 (`rupsnt_3_diea`, 18, 46) |
| Adaptive delta flavor 1 | 11,308 | 1116 | 123 | 0.118 (`dudain_runb`, 9, 47) |

- (measured) Uncompressed, time-coded, and time-coded motion keys are all within 1e-3 (BFME2 time-coded motion: 80,700 keys, largest error 0).
- (measured) Mean error falls with key index: on Delta4 (BFME2) it is 0.00065 over keys 1 to 16 and 0.00015 past key 256.
- (measured) Where the error exceeds 1e-3, it is at most 1.15 times the norm of the largest quantisation steps (filter table value x scale, x 1/16 for 8-bit) used so far in the channel: 1.15 Delta4, 1.13 Delta8, 0.45 adaptive. On Delta4, 8321 of the 8461 keys over 1e-2 are within half the norm of the current and previous block steps.
- (measured) 2069 delta-coded clips have a same-name time-coded or uncompressed twin. In 1906 of them at least 98 percent of the non-`Delta8` channels agree with the twin in median. In those clips, 99.7 to 100 percent of decoded samples (Delta4 and Delta8, rotation and translation) are within one step of the twin, with a floor of 0.002 for rotation components and 0.01 source units for translation. Delta4 channels take part in the selection, so the `Delta8` figures are the independent check. 3 `Delta8` rotation and 11 `Delta8` translation channels disagree; in the one inspected (`mugblnswrd_flyb`, pivot 17) the stored first key already differs, so the authored data differs.
- (inferred) The drift is quantisation, not a decoder fault. The importer renormalises delta-decoded quaternions (adaptive flavor 1, motion Delta4 and Delta8). The codec and parser output stay raw. A zero-length decoded quaternion stays as decoded; none occurs in any game. Time-coded and uncompressed keys stay as authored.

(measured, OP #571) Flagged keys on imported channels, type 15 excluded, over every `.w3d`. The importer ignores the flag in both forms and interpolates:

| Form | Generals | Zero Hour | BFME | BFME2 | RotWK |
|---|---|---|---|---|---|
| 32-bit time-coded, keys (channels, files) | 0 | 0 | 1986 (707, 81) | 2434 (551, 66) | 204 (95, 24) |
| 16-bit motion, keys (channels, files) | 0 | 0 | 0 | 8 (8, 6) | 0 |

[OP #1338](https://projects.reid-corp.com/work_packages/1338) tracks holding flagged keys instead of interpolating them.

- (measured) The six OP #572 proof clips (`gumaarms_flla`, `mumumakil_idla`, `mumumakil_runa`, `aucrshp_s1_idla`, `kuorcrider_gbda`, `kuorcrider_idla`) have no flagged key. The section 5 example `kutsling_idla` (RotWK) has 10 flagged 32-bit keys.
- (measured) Generals and Zero Hour have no delta-coded channels, no 16-bit motion channels, and no flagged 32-bit keys, so neither fix changes their output.

(measured, OP #571) Bit 15 of the 16-bit motion time code: time-coded motion channels in 46 BFME2 files hold 86 time codes with bit 15 set. With the bit masked, every affected channel (71) has strictly increasing frames below the frame count. Before the fix, `W3dMotionChannelTimeCodedData` read bit 15 as part of the frame number. That failed `iubzrkr_lita`, `iusiegball_atka` (the former `unordered-keyframes` manifest entries), `aubomship_a`, `autransship_a`, `eubomship_a`, and `mugrond_dieb` with the ordering error. (inferred, by analogy with bit 31 of the 32-bit form) The bit marks non-interpolated movement. `W3dMotionChannelTimeCodedData` keeps the flag per key and writes the original bytes back. Fixed under OP #571.

### 4.3 Bone-range failures

34 files fail on a bone index: 14 sub-object (`bone-index-out-of-range`) and 20 skinned vertex
(`skin-bone-out-of-range`).

Measured:

- Every resolved hierarchy's pivot count equals its declared count.
- Bone indices are 0-based. Across BFME-family HLod sub-objects whose name matches a pivot name,
  29,915 match pivot `i`, 2 match pivot `i-1`, 38 match pivot `i+1`, and 50 match elsewhere.
- 33 files resolve the hierarchy their HLod names. No copy of that hierarchy within the game's file
  layering has enough pivots.
- A larger hierarchy exists only in BFME, for four BFME2 files: `iuorcprtr_skn` (`muorcprtr_skl`,
  24 pivots against 20), and `ruporter_skn`, `ruporter_sknl`, `ruporter_sknm` (`guporter_skl`, 66
  against 24). BFME2 does not load BFME data.
- BFME-family INI has a `Skeleton` field in model condition states. Panopticon does not read it.
- Six of the 34 are referenced by name in their game's INI: BFME `rusam_psngr`; BFME2
  `chss_ut_u_skn`, `mbtrollpit_v1`, `ruporter_skn`, `rusam_psngr`; RotWK `chss_uk_u_skn`. Five of
  the six have a `Skeleton` field that names the same hierarchy as the HLod.
- `mbtrollpit_v1` begins with top-level chunk `0x0123` (276 bytes). It holds sub-chunks `0x0101`,
  `0x0102` (2 pivots), and `0x0103`, the layout of a `0x0100` hierarchy. The chunk is skipped, the
  model falls back to the 1-bone default skeleton, and its sub-object needs bone 1.
- Gate skins `kbangw*` reference bone 2 of the 2-pivot `KBANGWGN_OPSKL`.

Inferred:

- Chunk `0x0123` is a hierarchy with a damaged id. It is not special-cased.
- The other 33 files are inconsistent shipped data.

Unknown:

- How the original engine treats an out-of-range bone index.

### 4.4 `SHDMESH` walls

Measured 2026-12-28 with a throwaway reader over `gbmtwalld`, `gbmtwalldramp`, and `gbmtwalle`. The
files are byte-identical between BFME and BFME2. RotWK's own archives hold no copy.

Each file holds a `0x0100` hierarchy, ordinary `0x0000` meshes, one top-level `0x0B00` chunk (the
main wall body), and an HLod naming all of them. In `gbmtwalld`, the HLod names `RBMTWALLDPTOP`,
`RBMTWALLDADD`, and `RBMTWALLD`; `RBMTWALLD` is the `0x0B00` one.

| Chunk | Size (bytes) | Content |
|---|---|---|
| `0x0B01` | name length + 1 | `<container>.<mesh>` |
| `0x0B02` | 80 | u32 0, u32 `0x8000` (meaning unknown), u32 triangle count, u32 vertex count, u32 1, five zero u32, bounding box min and max (float3 each), sphere centre (float3), sphere radius |
| `0x0B03` | variable | exporter user text |
| `0x0B20` | container | geometry and material |
| `0x0B21` | 56 | u32 triangle count, u32 vertex count, two zero u32, then the same box and sphere |
| `0x0B40` | container | material |
| `0x0B41` | 4 | u32 4 (shader class, inferred) |
| `0x0B42` | container | two chunks: `0x16490430` (16 bytes, name `UnNamed`) and `0x16490450` (69 bytes) holding records of `u8 id, u8 size, data`: 0 diffuse texture `GBMT01.tga`, 1 bump texture `GBMT01_bump.tga`, 2 and 3 float3 colours, 4 two floats (meaning of records 2 to 4 inferred: diffuse colour, specular colour, bump parameters) |
| `0x0B43` | vertices x 12 | positions |
| `0x0B44` | vertices x 12 | unit normals |
| `0x0B47` | vertices x 8 | UV coordinates |
| `0x0B49` | vertices x 12 | tangent (inferred) |
| `0x0B4A` | vertices x 12 | bitangent (inferred) |
| `0x0B4B` | vertices x 12 | third basis vector, median dot product with the normal 1.0 (inferred: tangent cross bitangent) |
| `0x0B45` | triangles x 6 | three u16 vertex indices per triangle |

Chunks `0x0B21` to `0x0B45` are children of `0x0B20`. Chunks `0x0B41` and `0x0B42` are children of
`0x0B40`.

Counts (triangles / vertices): `gbmtwalld` 54 / 77, `gbmtwalldramp` 10 / 20, `gbmtwalle` 63 / 89.
Triangle winding is counter-clockwise about the vertex normal in 123 of 127 triangles.

`gbmtwalleramp` has no `0x0B00` chunk. It is the ramp of wall E, built from ordinary meshes (body
plus `P1` and `P2`), with the same `GBMT01.tga` texture. It does not replace any of the three files.

References (names only): in BFME, BFME2, and RotWK, only `data\ini\object\obsolete\obsolete.ini` names
the models, through the objects `MTWallD`, `MTWallE`, and `MTWallDRamp` (display name
`OBJECT:Obsolete`). No map names those objects or models (155 BFME, 120 BFME2, and 109 RotWK map
entries, decompressed). The same scan does find `GondorTrebuchet` in BFME2 maps. Whether the engine
loads `obsolete.ini` is unknown.

Decision: not imported. The `shdmesh-render-object` manifest entries (3 BFME, 3 BFME2) are permanent,
because only obsolete objects reference the models and no map places them. The layout above is
sufficient for an `ImportedMesh` import if a use appears.

## 5. Proof assets

All paths are inside each game's `W3D.big`.

| Game | Role | INI object | Model | Animation examples |
|---|---|---|---|---|
| BFME | infantry | `GondorFighter` | `art\w3d\gumaarms_skn.w3d` (skeleton `gumaarms_skl`) | `gumaarms_flla`, `gumaarms_flya` (55 total) |
| BFME | monster | `MordorMumakil` | `art\w3d\mumumakil_skn.w3d` | `mumumakil_idla`, `mumumakil_runa` (38) |
| BFME | siege | `GondorTrebuchet` | `art\w3d\gusiegtreb_skn.w3d` | `gusiegtreb_idla`, `gusiegtreb_blda` (9) |
| BFME2 | infantry | `GondorFighter` | `art\w3d\gu\gumaarms_skn.w3d` | `art\w3d\gu\gumaarms_flla` (54) |
| BFME2 | ship | `EvilMenCorsairShip` | `art\w3d\au\aucorship.w3d`, `aucrshp_s1_skn.w3d` | `aucrshp_s1_idla` (11) |
| RotWK | cavalry | `AngmarWolfRider` | `art\w3d\ku\kuorcrider_skn.w3d` (skeleton `kuorcrider_skl`) | `kuorcrider_gbda` (31) |
| RotWK | siege | `AngmarTrollSling` | `art\w3d\ku\kutsling_skn.w3d` | `kutsling_idla` (14) |

The BFME2 corsair ship is also the reference hull for [Track E](../track-e-naval-warfare.md).

### Proof results (C8b)

Scenario `SageW3dProof` (`src/Panopticon.Tools.TestHarness/SageW3dProofScenario.cs`). Each model is
captured alone, front and three-quarter, in bind pose; model-alone captures apply no scale change.
The Generals Ranger (`AIRNGR_SKN`) appears only in the two scale comparisons per game, where
BFME-family models are multiplied by `BfmeFamilyScale.ToGeneralsUnits` 0.6834 about the skeleton
origin (see [Scale beside other games](#scale-beside-other-games-c8d)). `aucorship` and `wbcave_d2a`
also get a lit-side three-quarter view. Shader-material models are listed separately below.

| Game | Model | Height (source units) | Ratio to Ranger | Scaled height (source units) | Scaled ratio to Ranger |
|---|---|---|---|---|---|
| BFME | `gumaarms_skn` | 21.68 | 1.48 | 14.8170 | 1.0143 |
| BFME | `mumumakil_skn` | 129.40 | 8.86 | 88.4319 | 6.0534 |
| BFME | `gusiegtreb_skn` | 23.27 | 1.59 | 15.9022 | 1.0886 |
| BFME2 | `gumaarms_skn` | 21.68 | 1.48 | 14.8170 | 1.0143 |
| BFME2 | `aucorship` | 117.77 | 8.06 | 80.4870 | 5.5096 |
| BFME2 | `aucrshp_s1_skn` | 92.55 | 6.34 | 63.2496 | 4.3296 |
| RotWK | `kuorcrider_skn` | 38.02 | 2.60 | 25.9803 | 1.7784 |
| RotWK | `kutsling_skn` | 39.77 | 2.72 | 27.1818 | 1.8607 |

Heights exclude additive effect meshes. Both ratios are listed: the ratio is the height divided by
the Ranger height of 14.6085 source units, and the scaled ratio is the scaled height, the height
times the 0.6834 factor, divided by the same Ranger height. With effect meshes included: BFME
`gusiegtreb_skn` 39.75 (2.72), scaled 27.1681 (1.8597), with the `FIREPLANE` effect mesh, and RotWK
`kutsling_skn` 42.67 (2.92), scaled 29.1638 (1.9964), with the `FORGED_BLADE` effect mesh.

Supplementary shader-material models, captured alone, never placed, and not in the scale
comparison. The scaled columns show what the 0.6834 factor would give:

| Game | Model | Height (source units) | Ratio to Ranger | Scaled height (source units) | Scaled ratio to Ranger | Shader path |
|---|---|---|---|---|---|---|
| BFME2 | `gumaarms_sknl` | 21.56 | 1.48 | 14.7342 | 1.0086 | Simple fallback |
| BFME2 | `wbcave_d2a` | 20.19 | 1.38 | 13.7951 | 0.9443 | Per-face ids, two materials: `WBStone_D1` and `WBCave_D1` |
| RotWK | `kupetrary_skn` | 39.71 | 2.72 | 27.1377 | 1.8577 | NormalMapped |

BFME has no shader-material model. The near-black patches on `wbcave_d2a` are inferred to come from
the capture rig having no ambient light (software render). `wbcave_d2a` is a partial piece, not a
whole cave.

- (measured) Under the default settings (coverage-preserving alpha test with 4x MSAA), the sail on
  `aucrshp_s1_skn` lets the clear colour through. `CoverageMipBuilder` multiplies each mip level's
  alpha by one factor, which can be below 1, so fully opaque texels drop to about 75 percent. Legacy
  alpha cutoff or 1x MSAA removes it on the sail. Tracked in the known limitations below.
- (measured) The wolf rider floats above the wolf in bind pose only. Frame 0 of `kuorcrider_idla`
  moves the rider pelvis from Z 27.78 to 14.81 source units, onto the wolf.
- (measured) `aucrshp_s1_skn` is a thin sail, so its front view is edge-on. The Mumakil trunk
  (-6.18), the ship hull (-12.47), and the sail (-33.13) extend below the ground origin as authored.

### Scale beside other games (C8d)

Measured under [OP #1353](https://projects.reid-corp.com/work_packages/1353). Where a BFME-family
model stands beside another game's models, the placement scales it uniformly about the skeleton
origin by one factor shared by BFME, BFME2, and Rise of the Witch-king:
`BfmeFamilyScale.ToGeneralsUnits` = 0.6834 (inferred), in
`src/Panopticon.Simulation/Content/Importing/W3d/BfmeFamilyScale.cs`. The derivation is one rule,
the same rule as for Rise of Nations: the Generals Ranger head pivot height over the Gondor soldier
head pivot height in bind pose, `AIRNGR HEAD` 12.0307 over `BAT_HEAD` 17.6039 source units =
0.6834. The BFME and BFME2 skeletons are identical, and RotWK resolves the same file. Cross-checks,
each within 3 percent of the head ratio: overall bind heights 14.6085 / 21.6812 = 0.6738, and INI
GeometryHeight 13.0 / 19.2 = 0.6771 (`GondorFighter` in
`data/ini/object/goodfaction/units/gondor/gondorinfantry.ini`, `AmericaInfantryRanger` in
`data/ini/object/factionunit.ini`). `GondorFighter` has no Scale field, so the importer is right,
and the games' authors made people larger, about 1.46x. Relative sizes inside each game stay as
shipped; there is no per-model factor.

Scope. The factor applies only where a BFME-family model stands beside another game's models, as a
uniform scale about the skeleton origin applied by the proof's placement
(`SageW3dProofScenario.PlaceScaleComparison`), and the Ranger is never scaled. It does not apply at
import (`W3dModelImporter` and `W3dLengths` unchanged), not in model-alone captures, and not in
native BFME-family sessions, whose terrain, speeds, and collision share the larger units.

Production paths (OP #1353 decision 4): none mixes BFME-family W3D models with Generals models
today. `ContentSelectionResolver` requires a title's models to be hosted by that title or one of
its expansions, so a Generals-hosted session cannot select BFME, BFME2, or RotWK models;
`LauncherStartup` refuses any other title without a registered loader; the only independent model
provider is Empire Earth II (`Ee2ModelProvider`, NIF, with its own install-time model scale); and
the ReplaySketch external-model path (`ExternalFormatFactory`) has no W3D entry. A future
BFME-family model provider must apply the factor at install, the way `Ee2ModelProvider` applies its
model scale.

Captures. The per-game `<game>-scale-front.png` keeps every proof model and the Ranger, now
scaled. One new close capture per game, `<game>-scale-close-front.png`, holds only `gumaarms_skn`
and the Ranger. (measured) In the close captures `gumaarms_skn` is 145 px and `AIRNGR_SKN` 142 px
tall, feet on the ground line; pixel checks per game: BFME 12, BFME2 18, RotWK 11, none failed.
(measured) In the all-models capture the check tolerance is the usual 3 percent with an 8 px
floor, or 15 percent of the extent where larger, because the edge-on `aucrshp_s1_skn` sail
rasterizes as intermittent dashes whose topmost dash lands up to 19 px of its 149-row extent
inside the projected extent (4 px unscaled); the close captures keep the usual tolerance with gaps
of at most 1 px. This is the same sail as the
[OP #1334](https://projects.reid-corp.com/work_packages/1334) see-through limitation above.

Evidence: `/mnt/pit2/Network Storage/temp/` holds `c8d-20261229-212636-<game>-scale-front.png`,
`c8d-20261229-212636-<game>-scale-close-front.png`, and `c8d-20261229-212636-report.txt`.
(measured) Two runs in separate processes are byte-identical, and the 24 model-alone captures and
all animated captures are byte-identical to a base run at main `adc4f9b17`, and therefore to the
C8b stamp `20261228-131442` and the C8c stamp `20261228-145330`. The BFME2 and RotWK close
captures are byte-identical (same soldier file from the BFME2 archive); RotWK's own archives lack
`gumaarms_skn`.

### Renderer fixes (OP #565)

Two fixes were made under [OP #565](https://projects.reid-corp.com/work_packages/565). They replace
the earlier statement that C8b does not change the renderer.

- (measured) `Simple.frag` flips V before the texture transform, as `NormalMapped` does. Before this
  fix, Simple meshes rendered mirrored in V, measured on the shield of `gumaarms_sknl`,
  `cah_skycard`, and `skydomedrkcloud`.
- (measured) `ShaderMaterialShaderResources` loads `NormalMap` under the data role, so a linear host
  no longer decodes normal maps as sRGB. Before this fix, sRGB decoding produced abrupt black bands
  on `kupetrary_skn`.
- (measured by code search and corpus scan) Only `W3dMaterialConverter` emits the `Simple` and `NormalMapped` families.
  Generals, Zero Hour, and BFME have no shader materials, so both fixes reach only BFME2 and RotWK
  shader-material models. Normal-mapped model files: BFME2 2261, RotWK 621.

### Capture evidence (C8b)

- Valid: `c8b-20261228-131442-*` (27 PNGs and a report) in `/mnt/pit2/Network Storage/temp/`, from
  two byte-identical runs.
- Superseded, kept in place: `c8b-20261228-120047-*`, where the proof installer's loader skipped sRGB
  decoding of colour textures; and `c8b-20261228-124020-*`, where Simple meshes were mirrored in V
  and normal maps were decoded as sRGB. In that run, 7 captures of `gumaarms_sknl`, `kupetrary_skn`,
  and `wbcave_d2a` differ from the valid run, and the other 20 are byte-identical to it.

### Known limitations (C8b)

- [OP #1333](https://projects.reid-corp.com/work_packages/1333), tangent and bitangent order.
  (measured) The normal maps and the file's tangents use swapped axes. (inferred) The sign, which
  assumes rivets stick out. (unknown) What the original game's shader does.
- [OP #1334](https://projects.reid-corp.com/work_packages/1334), see-through alpha-tested surfaces at
  4x MSAA with the coverage-preserving alpha test. (measured) The sail on `aucrshp_s1_skn`, the
  `aucorship` rails, and the trebuchet crew on BFME `gusiegtreb_skn`. The trebuchet crew is gone at
  1x MSAA; the other see-through pixels there are the additive fire. The Generals alpha-tested palm
  `PTPalm01` shows the same, but that measurement was taken before the colour-space fix. The same
  sail sets the all-models scale check tolerance in the C8d subsection
  [Scale beside other games](#scale-beside-other-games-c8d).
- [OP #1335](https://projects.reid-corp.com/work_packages/1335), dark hull. (measured) `AUBOAT`'s
  vertex-material ambient is 0,0,0. In the three-quarter view, 57.6 percent of subject pixels are
  near black (max channel below 8), and 10.8 percent with ambient set to 1. (inferred) That is why
  its unlit faces render nearly black under the single-light capture rig. (unknown) How the original
  game treats material ambient.
- [OP #1336](https://projects.reid-corp.com/work_packages/1336), cutout mips for very large textures.
  (measured) `CoverageMipBuilder.cs:51-54` throws for a 6750x1875 sky texture. The proof installer
  would preload that texture under the cutout role, while the engine requests that role only for
  alpha-tested materials. (unknown) The size at which the throw starts.

### Proof results (C8c)

(measured, OP #572) After the static captures, the `SageW3dProof` scenario captures six clips. Each channel is bound to a model bone by pivot name, and a channel whose pivot has no bone of that name fails the run. Frame i is one fresh animation instance advanced once to i / 30 s. Each clip runs twice, each pass in a fresh `Game`.

| Game | Model | Clip | Frames | Channels | Visibility channels | Two-bone vertices | Seam (source units) |
|---|---|---|---|---|---|---|---|
| BFME | `gumaarms_skn` | `gumaarms_flla` | 17 | 33 | 0 | 0 | 0.0000 |
| BFME | `mumumakil_skn` | `mumumakil_idla` | 91 | 71 | 4 | 254 (`MUMAKIL_MESH`) | 0.0000 |
| BFME | `mumumakil_skn` | `mumumakil_runa` | 25 | 83 | 4 | 254 (`MUMAKIL_MESH`) | 0.0001 |
| BFME2 | `aucrshp_s1_skn` | `aucrshp_s1_idla` | 91 | 4 | 0 | 0 | 0.0012 |
| RotWK | `kuorcrider_skn` | `kuorcrider_gbda` | 41 | 68 | 0 | 241 (`BROWNWOLF01`), 144 (`OBJDEFAULT`) | 0.1286 |
| RotWK | `kuorcrider_skn` | `kuorcrider_idla` | 108 | 66 | 0 | 241 (`BROWNWOLF01`), 144 (`OBJDEFAULT`) | 0.4265 |

- (measured) Missing bone targets: zero in all six clips. Seam is the largest posed-vertex distance between frame 0 and the last frame. Pivot 0 does not move in any clip, so none has root motion through pivot 0. Clips play as authored.
- (measured) The BFME clips are time-coded, the RotWK clips are uncompressed, and only `aucrshp_s1_idla` uses delta-coded motion channels (Delta4).
- (measured) The two passes match byte for byte, as do two full runs in separate processes. The 27 static captures are byte-identical to the C8b run `20261228-131442`.
- (measured) In the captures of both RotWK clips the rider sits on the wolf. The bind pose floats the rider (see above).
- (measured) `gumaarms_flla` and `kuorcrider_gbda` are the looping `PASSENGER` state clips (unit grabbed and held), not ground movement cycles. The shipped `INI.big` declares `AnimationState = PASSENGER` for them: in BFME for `GUMAArms_FLLA` (named `Grabbed` in one block and `FLLA` in the others), and in RotWK for `KUOrcRider_GBDA` (`Grabbed`). (inferred) This explains the flailing soldier and the wolf's front paws hanging below its hind paws. In `kuorcrider_idla` the paws are level.
- (measured) No skinned mesh's bind-pose box left the camera frustum on any frame, so no camera fit was widened for OP #1324. This is the proof's own box test, not the engine cull path.
- (measured) `aucrshp_s1_skn` shows spar tips detached from the sail cloth. A software rasterisation of the raw mesh and `aucorshipw.dds`, without the engine, shows the same, so they are in the asset. (unknown) Whether the original game shows them. The see-through cloth is [OP #1334](https://projects.reid-corp.com/work_packages/1334), also present in the C8b bind-pose capture.
- (measured) Independent visual review: eight of the nine clip views were judged ok or ok with remarks. The sail view was judged a defect because of the detached tips above. The reviewer saw no texture swimming, popping or jumps, and could not verify foot planting without a ground plane.

Evidence is in `/mnt/pit2/Network Storage/temp/`: `c8c-20261228-145330-<game>-<model>-<clip>[-side].gif`, the first, middle, and last stills with the same prefix, the proof report, and all frames under `frames/c8c-20261228-145330/`.

## 6. Decisions

- Native W3D variant, not a C1 importer. The existing reader parses 99.9% of the corpus and the
  W3D path is already one C1 implementation, so a second W3D importer would duplicate `W3dFile`.
  Animation-semantics changes live in `W3dAnimationImporter`.
- Fail soft per file at parse time. Unknown chunks are skipped with a `W3dParseDiagnostic`; top-level
  unknown chunks are kept as raw `W3dUnknownChunk` values so roundtrip stays byte-exact. A file that
  still fails to parse produces one logged diagnostic and a null asset, matching the C1
  missing-asset rule. Conversion failures keep the C1 contextual-exception contract and are
  classified by the corpus test. Generals output stays byte-identical. Generals has no parse
  failures, and its 8 conversion failures are missing render objects.
- Shader materials stay on the native shader-material path (decision revised 2026-10-18 from C3
  PBR). `NormalMapped` and `Simple` already render 99% of BFME2 and RotWK shader-material meshes
  with diffuse, normal map, and tangents, so a C3 mapping would duplicate them. Families without a
  shader set fall back to `Simple` with a diagnostic. C8b no longer depends on C3.
- Two-bone skins need no runtime work. The two-influence path with secondary positions predates
  C4d, so C8c no longer depends on C4d.
- Comparison scale for the BFME family. One inferred factor, `BfmeFamilyScale.ToGeneralsUnits`
  0.6834, scales BFME-family models in the proof's scale comparisons beside other games' models;
  import and native BFME-family sessions stay unscaled. Derivation, scope, and production-path
  finding: [Scale beside other games](#scale-beside-other-games-c8d).

### Team colour

Investigated under OP #567. Each claim is labelled measured, inferred, or unknown.

- (measured) `data\ini\housecolor.ini` in BFME, BFME2, and RotWK maps textures by name in
  `HouseColor` blocks. The blocks use the keys `BaseTexture` and `HouseTexture` and no other keys:
  205, 403, and 511 entries.
- (measured) Proof-model textures with an entry: in all three games, `GUMAArmsshield`,
  `GUManAtArms`, `GUSeigTreb`, and `MUMumakilHouda`. BFME2 and RotWK also have `AUCorShip`. RotWK
  also has `KUOrcWar`, `KUDireWolf2`, `KUHillTroll`, and `KUTSling`. There is no entry for
  `MuMumakil`, `AUCorShipW`, or `EXLnzFlar2`.
- (measured) House-colour texture files. RotWK's `art\compiledtextures\hc\*.tga` files, and BFME2's
  `hc_aucorship.tga` and `hc_aucorshipw.tga`, are RGBA with grayscale luminance and a sparse mask in
  alpha. `hc_aucorshipw.tga` exists although the INI has no `AUCorShipW` entry. Older files are a
  `.jpg` (grayscale detail) and a `.png` (white RGB, alpha mask) pair named by the INI `.tga` stem.
  BFME keeps them in `art\textures\` and BFME2 in `art\compiledtextures\hc\`. The pairs are
  byte-identical between BFME and BFME2.
- (measured) Diffuse alpha is not the team mask. The RotWK proof textures are opaque. In BFME, the
  DXT5 alpha follows luminance (correlation about 0.89 to 0.95), not the house-colour mask.
- (measured) `data\ini\multiplayer.ini` `MultiplayerColor` blocks give `RGBColor` and
  `RGBNightColor`, for example `ColorBlue` R:70 G:91 B:156. `gamedata.ini` sets
  `EnableHouseColor = Yes`.
- (inferred) `housecolor.ini` therefore identifies the mask texture for each diffuse texture, and
  `multiplayer.ini` is the colour source.
- (unknown) How the colour, the house-colour luminance and alpha, and the diffuse texture are
  blended. Game data does not settle it. It needs an in-game screenshot: a Soldier of Gondor
  (`GondorFighter`, BFME2) in a close front view showing the shield face, in one known player colour
  and again in a second one (blue and red) with the same pose.
- Decision: C8b applies no team colour. Implementing it is separate work.

### Channel type 15

Investigated under OP #570 with a throwaway reader over every `.w3d` in the installs. Counts match section 4.1: 1878 BFME, 44,161 BFME2 (14,839 of them in motion channels), and 1424 RotWK. No difference. Generals and Zero Hour have none.

| | BFME | BFME2 | RotWK |
|---|---|---|---|
| Channels | 1878 | 44,161 | 1424 |
| Constant 1 | 1737 | 40,831 | 1378 |
| Values within [0, 1.01] | 1832 | 41,665 | 1423 |
| Negative values, all within [-1.01, 1.01] | 46 | 1026 | 1 |
| Values outside [-1.01, 1.01] | 0 | 1470 | 0 |
| Partial values (a key between 0.05 and 0.95) | 87 | 765 | 44 |
| Partial values on a rigid sub-object pivot (clips) | 78 (18) | 485 (77) | 37 (7) |

- (measured) Vector length is 1 in every channel. Type 15 appears in uncompressed, time-coded, and motion channels.
- (measured) Partial values ramp between 0 and 1, for example `aucorship_a`, `aubomship_a`, `gbcasttreb_d3`, `sfe_evilvw`, and `sfe_menubkgrnd`: ships, building damage states, and menu scenes.
- (measured) In compressed clips, sampled with stepped keys against the visibility bit channel on the same pivot: a frame with a negative value is never visible. BFME agrees exactly over 11,697 frames (visible where the value is above 0). On BFME2 channels with negative values, 9 of 80,246 frames differ; on BFME2 fade channels, 588 of 62,046 differ. RotWK has 2 such channels (201 frames), and its fade channel is visible for 119 frames at value 0.
- (measured) Every type 15 channel on a rigid sub-object pivot that reaches 0 or below has a visibility bit channel on the same pivot, in all three games.
- (measured) Most bit 31 flags in compressed channels are on type 15 keys: 207,627 BFME, 2,036,670 BFME2, and 85,931 RotWK, against 1986, 2434, and 204 on imported channels.
- (measured) Values outside [-1.01, 1.01] are BFME2 only, in 69 clips (for example `chhw_sm_u_atka`, `muwchkng_atna`), mostly powers of 100 along bone chains (100, 10,000, up to 1e14), and -1e12.
- (measured) Root motion: every type 15 value on pivot 0 is 1, in all three games and every channel form (74 BFME, 1571 BFME2 including the 446 motion channels, 47 RotWK). Type 15 therefore holds no root motion in the shipped data.
- (measured) Of the OP #572 proof clips, only `aucrshp_s1_idla` has type 15 channels (7), all constant 1.
- (inferred) Type 15 is the 3ds Max visibility float track of a pivot: an opacity, where 0 or below hides. The powers of 100 look like a percent value multiplied down the bone chain by the exporter.
- (documented) EA's GPL Generals `w3d_file.h` defines no channel type 15.
- (unknown) How the BFME engines apply partial values: per mesh, inherited by child pivots, or blended with material alpha.

Decision: C8 keeps skipping type 15. The on/off state is imported from the visibility bit channels (OP #569), so the skip loses partial fades only. Decoding them needs a per-pivot alpha in the runtime and shaders, an engine change outside C8c. [OP #1339](https://projects.reid-corp.com/work_packages/1339) tracks partial fades. C8c proofs accept the skip.

## 7. Phase split

| Phase | Deliverable | Proof |
|---|---|---|
| C8a | Case-insensitive launcher probes, skipped unknown chunks with diagnostics, fail-soft importers, golden corpus manifest and installed corpus test | Every archive yields exactly the manifest's parse and conversion failures; Generals and Zero Hour output unchanged |
| C8b | Shader-material family resolution, per-face shader-material ids, `WsClassicEnv`, per-game texture loading, team-color decision, `SHDMESH` decision | Static bind-pose captures of each section 5 model alone, plus one scale comparison per game with a Generals Ranger; section 4.1 mesh hazards removed from the manifest |
| C8c | Compressed visibility bit channels, channel 15 decision, adaptive-delta and motion-channel verification | Gondor soldier, Mumakil, and wolf rider cycles bind with no missing targets and capture deterministically |
| C8d | Comparison scale for BFME-family models beside other games (OP #1353), see [Scale beside other games](#scale-beside-other-games-c8d) | All-models and close scale comparisons per game beside the Generals Ranger pass; model-alone and animated captures byte-identical to C8b and C8c |

Cards: [`WI-C8a-01`](https://projects.reid-corp.com/work_packages/561) to
[`WI-C8c-04`](https://projects.reid-corp.com/work_packages/572); C8d follow-up: [OP #1353](https://projects.reid-corp.com/work_packages/1353); the sequence is in
[`implementation/README.md`](../implementation/README.md#track-c--c8a-c8c--bfme-family-w3d).

## 8. Risks

- The RotWK-over-BFME2 layering is exercised by the corpus test. The BFME texture resolvers were
  exercised on a real install by the C8b proof (OP #566).
- (measured, OP #571) Pivot 0 motion channels: 446 BFME2 clips (of 6151 checked) carry at least one motion channel on pivot 0. All 446 are channel type 15 (`UnknownBfme`), which `W3dAnimationImporter` skips. None is a translation or rotation channel.
- (measured, OP #571) Root motion: no checked clip has a pivot 0 translation channel (BFME 2661 clips, BFME2 6151, RotWK 925), and no pivot 0 rotation changes, so pivot 0 carries no root motion and there are no example clips.
- (measured) Bit 31 of a compressed bit channel time code is the value; see section 4.1.
- `W3dChunkHeader.Parse` computes `HasSubChunks` after masking the size, so it is always false.
  Raw unknown chunks keep the original size word instead of relying on it.

## 9. Architecture diagrams

Types marked new are added by C8 cards; the rest exist today.

```mermaid
classDiagram
  class W3dFile {
    Chunks
    RenderableObjects
    HLod
    Diagnostics new
    FromStream(stream, filePath)
  }
  class W3dParseContext {
    PushChunk(chunkType, endPosition)
    AddDiagnostic(diagnostic) new
  }
  class W3dContainerChunk {
    ParseChunks(reader, endPosition, callback)
    SkipUnknownChunk(reader, context, chunkType) new
  }
  class W3dUnknownChunk {
    new
    RawChunkType
    RawSizeWord
    Data
  }
  class W3dParseDiagnostic {
    new
    Code
    ChunkPath
    Offset
    Message
  }
  W3dFile --> W3dParseContext
  W3dFile --> W3dContainerChunk
  W3dFile --> W3dUnknownChunk
  W3dParseContext --> W3dParseDiagnostic

  class IModelImporter
  class IAnimationImporter
  class W3dModelImporter {
    ImportModel(name, context)
    FindAndParseFile(name, context) fail-soft
  }
  class W3dAnimationImporter {
    ImportAnimation(key, context) fail-soft
    ConvertCompressed(animation) adds bit channels
  }
  class W3dMeshConverter
  class W3dMaterialConverter {
    ResolveShaderFamily(typeName) new
    GetShaderMaterialRuns(mesh, pass) new
  }
  class ShaderResourceManager {
    GetShaderMaterialResources(name)
  }
  class PathResolvers {
    W3d
    Bfme2W3d
    BfmeTexture
    Bfme2Texture
  }
  IModelImporter <|.. W3dModelImporter
  IAnimationImporter <|.. W3dAnimationImporter
  W3dModelImporter --> PathResolvers
  W3dModelImporter --> W3dFile
  W3dAnimationImporter --> W3dFile
  W3dModelImporter --> W3dMeshConverter
  W3dMeshConverter --> W3dMaterialConverter
  W3dMaterialConverter ..> ShaderResourceManager : family names match keys

  class SageW3dCorpusManifest {
    new
    ParseFailures
    ConversionFailures
    RoundtripExclusions
  }
  class SageW3dCorpusTests {
    new
  }
  class SageW3dProofScenario {
    new
  }
  class SageTextureInstaller {
    new
    Install(game, sourceFileSystem, strategy, resolver, language, names)
  }
  class OnDemandAssetLoadStrategy {
    CreateW3d(w3dResolver, textureResolver)
    CreateTextureLoader()
  }
  SageW3dCorpusTests --> SageW3dCorpusManifest
  SageW3dCorpusTests --> W3dModelImporter
  SageW3dCorpusTests --> W3dAnimationImporter
  SageW3dProofScenario --> SageTextureInstaller
  SageW3dProofScenario --> W3dModelImporter
  SageTextureInstaller --> OnDemandAssetLoadStrategy
```

C8a corpus test, one game per run:

```mermaid
sequenceDiagram
  participant T as SageW3dCorpusTests
  participant GI as GameInstallation
  participant FS as CompositeFileSystem
  participant F as W3dFile
  participant MI as W3dModelImporter
  participant AI as W3dAnimationImporter
  participant M as SageW3dCorpusManifest
  T->>GI: InstalledFilesTestData.GetInstallation(game)
  GI->>FS: CreateFileSystem() with base game layered below
  T->>FS: enumerate .w3d owned by this game root
  loop every file
    T->>F: FromStream(entry)
    F-->>T: chunks and Diagnostics, or InvalidDataException
    alt mesh, box, or HLod file
      T->>MI: Convert(file, context)
    else animation file
      T->>AI: Convert(file)
    end
    MI-->>T: ImportedModel or contextual exception
  end
  T->>M: compare failure set by name and reason code
  M-->>T: exact match or diff of unexpected and missing names
```

C8b and C8c proof, models from a BFME-family install rendered by a Generals `Game`:

```mermaid
sequenceDiagram
  participant S as SageW3dProofScenario
  participant G as Game
  participant B as CompositeFileSystem
  participant MI as W3dModelImporter
  participant MC as W3dMaterialConverter
  participant TI as SageTextureInstaller
  participant MM as ImportedModelMaterializer
  participant AI as W3dAnimationImporter
  participant CAP as StandaloneModelCapture
  S->>G: new Game(Generals installation)
  S->>B: installation.CreateFileSystem() for the BFME-family install
  S->>MI: ImportModel(name, AssetImportContext(B))
  MI->>MC: shader family, per-face runs, mappings
  MC-->>MI: ImportedMaterial with family NormalMapped or Simple
  MI-->>S: ImportedModel
  S->>TI: texture names from material properties
  TI->>B: per-game texture resolver paths
  TI->>G: AssetStore.Textures.Add
  S->>MM: MaterializeModel(imported, context)
  MM-->>S: Model
  opt C8c animated capture
    S->>AI: ImportAnimation(skeleton.clip, context)
    AI-->>S: ImportedAnimation with transform and visibility channels
    S->>S: bind channels to bones by pivot name, fail on a missing bone
    S->>CAP: capture each frame, fresh animation instance advanced to the frame time
  end
  S->>CAP: Capture each model alone, then two scale comparisons per game with Generals Ranger, BFME-family models scaled 0.6834
```

## Appendix: current-code grounding

| Fact | Location |
|---|---|
| Unknown chunk skip with `W3D001` diagnostic; top-level unknown kept raw | `src/Panopticon.FileFormats.W3d/W3dChunk.cs:104`, `W3dFile.cs:119` |
| `HasSubChunks` computed after masking | `src/Panopticon.FileFormats.W3d/W3dChunkHeader.cs:15` |
| Fail-soft parse, one diagnostic and null asset | `src/Panopticon.Simulation/Content/Importing/W3d/W3dFileReader.cs:20`, called by `W3dModelImporter.cs:230` (`FindAndParseFile`) and `W3dAnimationImporter.cs:49` |
| Installed corpus test against golden manifest | `test/Panopticon.Simulation.Tests/Data/W3d/SageW3dCorpusTests.cs`, `SageW3dCorpusManifest.cs`, `SageW3dCorpus.json` |
| Per-face shader-material ids: one id, or one per triangle, split into runs | `src/Panopticon.Simulation/Content/Importing/W3d/W3dMaterialConverter.cs:55-56` (single-pass dispatch), `:88-91` (count check), `:160` (`GetShaderMaterialRuns`) |
| Case-insensitive family names and `.fx` strip | `W3dMaterialConverter.cs:65-80` (`ResolveShaderFamily`; `OrdinalIgnoreCase` at `:67` and `:73`) |
| Simple fallback with `W3D200` warning | `W3dMaterialConverter.cs:44` (code), `:117` (warning), `:188` (`CreateSimpleFallbackProperties`) |
| `WsClassicEnv` mapped to `WsEnvironment` | `W3dMaterialConverter.cs:680` (`MapTextureMappingType`), `:695` (`WsClassicEnv` case) |
| Shader-material sets `NormalMapped`, `Simple` only | `src/Panopticon.Simulation/Graphics/Shaders/ShaderResourceManager.cs:87-91` |
| `Simple` flips V before the texture transform (OP #565) | `src/Panopticon.Simulation/Assets/Shaders/Simple.frag:26-27` |
| `NormalMap` loaded under the data role (OP #565) | `src/Panopticon.Simulation/Graphics/Shaders/ShaderMaterialShaderResources.cs:274-277` |
| Proof installer roles: plain, opaque, cutout, data | `src/Panopticon.Tools.TestHarness/SageTextureInstaller.cs:31-38` (`RequestedRoles`) |
| Cutout mip throw for large textures (OP #1336) | `src/Veldrid.ImageSharp/CoverageMipBuilder.cs:51-54` |
| Compressed visibility bit channels imported | `W3dAnimationImporter.cs:275` (`ConvertTimeCodedBitChannel`) |
| Secondary position skinning | `W3dMeshConverter.cs:94`, `src/Panopticon.Simulation/Assets/Shaders/Mesh.h:100` |
| Case-insensitive install probes | `src/Panopticon.Simulation/Data/InstallationFileProbe.cs` |
| Proof scenario and texture install pattern | `src/Panopticon.Tools.TestHarness/Ee2NifProofScenario.cs:427`, `Ee2TexcacheTextureInstaller.cs` |
| C8b proof scenario and texture installer | `src/Panopticon.Tools.TestHarness/SageW3dProofScenario.cs:343` (`Run`), `:1107` (`PlaceScaleComparison`), `src/Panopticon.Tools.TestHarness/SageTextureInstaller.cs:104` (`Install`) |
| BFME-family comparison scale factor (C8d) | `src/Panopticon.Simulation/Content/Importing/W3d/BfmeFamilyScale.cs:19` (`ToGeneralsUnits`) |
