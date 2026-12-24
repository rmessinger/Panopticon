# Deep Dive: Rise of Nations models (C14a, C14b, C14c)

> Expands phases C14a, C14b, and C14c of [Track C: External Models & Animations](../track-c-external-assets.md).
>
> Audience: human design for reading Rise of Nations loose `.bh3` models, `.bha` clips, and `.tga` textures through the C1-C3 contracts.

Purpose: add the Rise of Nations family (Big Huge Games) next to the [C11](c11-rise-of-legends-models.md) Rise of Legends family. Both use the Big Huge Games chunk container and the BH3/BHA lineage. Rise of Legends uses `.big` archives and different chunks. This document owns the Rise of Nations facts. Shared reader ownership is in section 5.

Facts come from an operator-supplied Steam Extended Edition install, measured on 2026-12-22 with temporary parsers outside the repository. No game payload is committed. Probe scripts and outputs are in `/tmp/opencode/c14/probes/`.

Evidence labels:

| Label | Meaning |
|---|---|
| Measured | Count or value produced by a probe over the install |
| Checked | Re-read in a design pass from the install or the pinned reference |
| Reference | Stated by the pinned reference repository. Not measured here |
| Inferred | Conclusion from measured data. Not proven |
| Unknown | Not established. The design states its provisional behaviour |

The reference layouts are not the game's specification. A layout the reference does not read is not thereby absent from the game (section 2.2).

---

## 1. Scope

C14a supports:

- an installed game root located through the `RON_PATH` environment variable (section 4.1);
- loose-file access through `DiskFileSystem`, with no archive reader;
- unit binding from `Data/unit_graphics.xml` and `Data/anim_graphics.xml`, with explicit path normalisation and collision checks.

C14b supports:

- `.bh3` static meshes (chunks 0 to 7, Rise of Nations dialect), imported as rigid, bone-local vertices with a skeleton bind pose;
- `.tga` textures through the existing `Panopticon.Data.Tga.TgaFile` decoder, with decoded alpha preserved (section 2.6);
- the empirical `RonToEngineScale` calibration times the XML scale on the root bind pose (section 3).

C14c supports:

- `.bha` clips (chunks 0, 7, 8) mapped to C1 channels, only after topology validation against the bound BH3 (section 2.5);
- clip binding from `CHAR_*` unit animation names through the `ANIM` table.

C14 classifies, and does not silently accept, the following. Each has a status and a diagnostic (section 7):

- `.big` archives and `.pfb` prefabs: none exist in the install;
- BH3 files with two mesh and bone pairs (3 files): `Unsupported`;
- BHA files with more than one chunk 8 root (17 files) and chunk 10 roots (3 files): `Unsupported`;
- `<SKELETONS>` models: parsed by the XML reader only, not loaded;
- team colour: no mechanism identified (section 2.6);
- terrain models, `.bhs` conquest scripts, `.mot`, `shaders/`, and seasonal `art/snow/` variants: outside C14.

---

## 2. Corpus and formats

### 2.1 Install and corpus

| Item | Value | Label |
|---|---|---|
| Version marker | `Data/current_version.xml`: `00.2024.06.2000` | Checked |
| Expansion registry key | `aboutbox.xml` names the expansion key, so expansion content may be present | Measured |
| Files | 12401 | Measured |
| `.bh3` | 1847: 1524 under `art/` (1521 single-root, 3 two-pair), 323 outside `art/` | Measured |
| `.bha` | 2062, all under `art/` | Measured |
| `.tga` | 2991: 1807 under `art/`, the rest terrain, tilesets, and credits | Measured |
| `.big`, `.pfb` | 0 and 0 | Measured |
| `.bhs` | 365 under `conquest/`, referenced from `Data/conquestrules.xml` | Measured |
| `.mot` | 31 | Measured |

Whether the expansion key changes asset sets is Unknown. The probe did not separate base-game and expansion files.

Probe methods:

- File counts use `find` with case-insensitive extension matching.
- BH3 and BHA parsers are strict recursive chunk walkers. They require child extents to fill the parent and the root to cover the file. Coverage is structural; it does not establish meaning.
- BHA time statistics sample every fourth file. Structural parsing covers all files.
- TGA alpha statistics fully decode the sampled files.

Checked in the design pass: file counts; BH3 bone total 34501 and BHA track total 63568 (both equal to the chunk counts in section 2.3 and 2.5); the multi-root BHA and BH3 files; horse archer XML lines and disk names; the topology probe of section 2.5 (`/tmp/opencode/c14/probes/p06_topology.py`); and the reference layouts at the pinned commit.

Relation to C11: the Rise of Legends `.big` corpus is not reused. C11 facts do not transfer without measurement.

### 2.2 Headers and version status

Chunk container (Reference, Checked): u32 size including the 8-byte header, u16 chunk id, u16 child count, all little endian.

| Format | Root | Version field | Status |
|---|---|---|---|
| BH3 | Chunk 0 with 2 children (1844 files) or 4 children (3 files) | None in the reference layout. Strict coverage accounts for every byte in 1847 of 1847 files | Unknown whether a version exists. The reference reads no version field, which is not evidence that the game writes none |
| BHA | Chunk 0 with 1 child (2042 files), 2 (19), or 3 (1) | None in the reference layout. Root size equals file size in 2062 of 2062 | Same as BH3 |
| TGA | Standard TGA header | TGA 2.0 footer in 2708 of 2991 | Standard |

The design treats BH3 and BHA as unversioned for parsing. A coverage mismatch fails the file with its path, and the result is a classified failure, not a guess.

### 2.3 BH3 chunks and meshes

Counts from the independent chunk scanner, reconciled with the strict parser (Measured):

| Chunk | Reference meaning | Count | Derivation |
|---|---|---|---|
| 0 | Root | 1847 | One per file |
| 1 | Mesh container | 1850 | 1844 single-pair files, plus 3 two-pair files (2 × 3 = 6) |
| 2 | Positions, Vector4 | 1850 | One per mesh |
| 3 | u32 count, tightly packed float3 normals, then a 4-byte-per-vertex pad block | 1850 | One per mesh |
| 4 | Texture coordinates | 1850 | One per mesh |
| 5 | u16 indices | 1850 | One per mesh |
| 6 | Bone node | 34501 | Sum of bone counts (Checked) |
| 7 | Bone data | 34501 | One per chunk 6 |
| Other | None | 0 | Measured |

Mesh children are exactly (2, 3, 4, 5) in all 1847 files.

Two-pair files: `art/citizen6_fem_Na.BH3`, `art/granary_3kz.BH3`, and `art/merchantfleet.BH3` carry child ids (1, 6, 1, 6). The two meshes are byte-different with different position counts (for example 251 and 237). The reference reads only the first pair. Whether the second pair is an LOD, a second part, or a damaged state is Unknown. The design does not import the first pair as if the file were single-part. These files are `Unsupported` with reason `multi_part_root` (section 7).

### 2.4 BH3 vertices, bones, and skin

Vertices (Measured):

- Positions carry four floats. The w component equals 1.0 bit-exact for every vertex of every file. The importer stores xyz. A file with w not equal to 1.0 is classified `Failed` with reason `position_w_not_one`. No corpus file triggers it.
- Normals chunk layout (Checked against the reader contract and strict coverage): a u32 count, then one tightly packed float3 array at 12 bytes per vertex, then one pad block of 4 bytes per vertex. Strict coverage fixes the chunk at 4 + 16n bytes. The pad is a single trailing block, not an interleaved field after each normal; the reader reads the float3 array and skips the block.
- The pad block is nonzero in 1787 of 1847 files and all zero in 60. The probe sample shows MSVC debug-heap fill values (0xcdcdcdcd, 0xdddddddd, 0xfdfdfdfd) and initialized floats (2.0, -1.0, 0.0, 1.0).
- Inferred: the exporter wrote uninitialized memory there. This is not proven, because debug-looking values do not establish that the bytes carry no meaning. The reader skips the pad.
- The largest single-pair mesh has 1243 vertices (`art/CTW_army_USA_attack.BH3`). All fit u16 indices.

Bone record (Reference, Checked): i32 vertex start, i32 vertex count, cstring name (i32 length including the NUL, then bytes), quaternion as x, y, z, w, vec3 translation, and an f32 that repeats quaternion x. The repeated value matches bitwise in 1847 of 1847 files (Measured).

Bone counts: 2 to 85. Most common: 2 (291 files), 6 (183), 7 (163), 29 (182), 85 (7, elephants).

Proof models (Measured):

| File | Bytes | Vertices | Triangles | Bones |
|---|---|---|---|---|
| `art/horsearcher.BH3` | 17643 | 319 | 327 | 41 |
| `art/hoplite.bh3` | 10665 | 181 | 209 | 29 |
| `art/Euro_MTank.BH3` | 16785 | 359 | 255 | 12 (4 carry vertices) |
| `art/ADVFighter.BH3` | 8100 | 161 | 196 | 6 |

Duplicate bone names: 276 files. `delbowright` occurs twice in `horsearcher.BH3` (Measured). Names are labels only. They do not identify bones (section 7).

Vertex space (Reference, Inferred for C14):

- The reference converter transforms each vertex by its own bone's world matrix when building glTF (`Bh3GltfConverter`, vertex builder). The stored positions are therefore bone-local.
- C14 keeps the stored positions unchanged. The bind pose lives on the skeleton (`ImportedBone` bind transform). Each vertex is rigidly bound to its bone with `ImportedVertex` `BoneIndex0` and weight 1.0.
- `InverseBindMatrix` is identity, following the `ImportedBone` comment that identity is used for formats without a stored inverse bind (the W3D precedent). The rest-pose mapping is a code-path fact: the capture's skin path computes `position * (InverseBindMatrix * bone world)`, so with identity each bone-local position maps through its bone's world bind matrix and the rest pose reproduces the stored bone-local geometry. This establishes the mapping only. Whether the bind pose is the intended one under animation, and how C14c clips behave on it, remains Unknown until the proof capture (section 8, #8).

Rigid and blended evidence:

- Rigid (Measured): for the 1844 single-pair files, each bone's vertex range is contiguous, the ranges cover all vertices, the counts sum to the position count, and every index is below the position count.
- Blended (Measured absence): the BH3 layout has no per-vertex bone index or weight field. The only child ids are 2, 3, 4, and 5. The Rise of Legends blended chunks (C11c, chunks 50 and 51) do not occur here.

Winding (Measured, outward-pointing fraction under the probe's right-handed test, criterion in `p01_bh3_survey.py`):

| Model | Outward | Fraction |
|---|---|---|
| horsearcher | 133 of 327 | 0.407 |
| hoplite | 87 of 209 | 0.416 |
| Euro_MTank | 68 of 255 | 0.267 |
| ADVFighter | 18 of 196 | 0.092 |

Most triangles point inward under the right-handed reading. This is consistent with the reference claim of left-handed BH3 (section 3). It is not proof.

### 2.5 BHA clips

Encoding (Reference, Checked):

- Chunk 0 (root) has children. The reference reads only its first child.
- Chunk 8 is a bone track. Its first child is chunk 7 (keys), and its remaining children are chunk 8 tracks in depth-first order.
- Chunk 7 holds i32 `keyCount`, then `keyCount` records of 36 bytes: f32 time, quaternion x, y, z, w, vec3 translation, and an f32 that repeats quaternion x.

Measured:

- The repeated x matches in 2062 of 2062 files.
- Chunk 7 and chunk 8 counts both total 63568, equal to the track total.
- Track counts range from 2 to 94. Common values: 29 (240 files), 85 (49 files).

Multiple roots (Measured, Checked against the reference reader):

| Pattern | Files | Examples | Classification in C14 |
|---|---|---|---|
| One chunk 8 root | 2042 | Most files | Eligible |
| Two chunk 8 roots | 16 | `art/dutch_caravan_run.BHa`, `art/firelance_default.BHa` | `Unsupported`, reason `multi_root_track_tree` |
| Three chunk 8 roots | 1 | `art/Smortar_sploded.BHa` | `Unsupported`, reason `multi_root_track_tree` |
| Chunk 8 followed by chunk 10 | 3 | `art/diplomat2_bribe.bha`, `art/nuke_sub_attack.bha`, `art/scout_sloop_death.bha` | `Unsupported`, reason `chunk10_root` |

The reference reads the first root and ignores the rest, and its comment says extra roots are sometimes present by mistake (Reference). C14 does not read the first root alone and report success, because the other roots' meaning is Unknown. The clip is classified `Unsupported`, with the root list in the diagnostic.

Chunk 10: u32 count followed by count × 24 bytes (46, 61, and 101 records in the three files; Measured). Meaning Unknown.

Key times (Measured, Inferred):

- Measured: 0 negative and 0 zero-valued raw times across all 2062 files. This is an observation. It does not exclude absolute key times in other files, and it is not used as proof of absence.
- Measured: 17051 sampled root-track durations, from every fourth file. All lie within 5e-4 of a multiple of 1/30 s. The same test on a 1/20 s grid matches 1731 values (10%). On a 1/15 s grid it matches 5487 values (32%).
- Inferred: the times are per-key durations in seconds. A 1/30 s grid is consistent with the sampled data. Duration is the reading the C14 census applies. Any file whose root sum does not equal its longest track sum is classified `Failed` with reason `timeline_sum_mismatch`.
- The 1/30 s grid also equals the reference's minimum duration in `BhaFile.Patch()`, so the grid match alone does not separate duration from absolute time. The structure below supports the duration reading. It does not prove it.
- Static tracks hold exactly two keys, `[T - 1/30, 1/30]`. For example `mediumtank_default` has `[3.3667, 0.0333]`. This matches the reference's dummy-key construction in `Patch()` (Reference). Read as absolute times, the second key would precede the first.
- Root key sum equals the largest track sum in all 2062 files (Measured). Under the duration reading, the root carries the global timeline.
- Single-clip observation: `art/horsearcher_attack1.BHa` has a root sum of 1.7 s. Its CHAR_ATTACK1 release event at 1232 ms (XML line 15316) falls inside that span. A pure absolute-time reading would end the clip at its last key (0.4095 s), before the event. This is one clip. It supports the duration reading and is not proof.
- The reference converter accumulates key times into absolute times (Reference). That is the reference's reading, not verified against the game.

Extra key records: 10 files carry 269 extra 36-byte records beyond the stored `keyCount` (Measured). In all 269, the record's time equals the first key's time. Six are byte-identical to the first key. The reference ignores records past the count. C14 imports the stored count and reports the extra records with `ImportedWithDiagnostics`, reason `records_past_key_count`.

Named clips (Measured unless marked):

| Clip | Tracks | Keys | Root key sum (s) | Notes |
|---|---|---|---|---|
| `art/horsearcher_default.BHa` | 41 | 330 | 2.0667 | 33 root keys (probe notes) |
| `art/horsearcher_walk.BHa` | 41 | 736 | 2.0000 | 26 root keys (probe notes) |
| `art/horsearcher_run.BHa` | 41 | 744 | 1.4667 | |
| `art/horsearcher_idle1.BHa` | 41 | 1838 | 5.4000 | |
| `art/horsearcher_attack1.BHa` | 41 | 836 | 1.7000 | Release event at 1232 ms |
| `art/hoplite_default.bha` | 29 | 322 | 2.2000 | 14 root keys (probe notes) |
| `art/mediumtank_default.bha` | 12 | 24 | 3.4000 | Two keys per track |
| `art/tankdestroyer_default.BHa` | 18 | 47 | 2.0667 | |
| `art/ADVFighter_default.BHa` | 6 | 12 | 0.5333 | |
| `art/Smortar_sploded.BHa` | 82 | 281 | 1.7000 | Three chunk 8 roots, classified `Unsupported` |

Topology (Measured, `p06_topology.py`, derived counts only): the BHA track tree and the BH3 bone tree are compared by preorder child-count sequence.

| Check | Result | Label |
|---|---|---|
| Proof pairs, 8 (horsearcher ×4, hoplite, Euro_MTank, ADVFighter, tankdestroyer) | Track count equals bone count, and preorder child-count sequences are equal in 8 of 8 | Measured |
| Corpus, single-root BHA against candidate BH3 files | Same bone count and matching topology against some same-prefix candidate: 1658 | Measured, candidate-level only |
| Corpus, same bone count, topology differs from all same-prefix candidates | 73 | Measured, candidate-level only |
| Corpus, no same-prefix candidate with the same bone count | 314 | Measured |
| Corpus, multiple chunk 8 roots | 17 | Measured |

The candidate pool matches by file-name prefix and bone count. A matching topology is evidence, not an identity proof. A clip may belong to a model not in the candidate pool. Names are not compared.

Consequences for C14c:

- Matching track count alone is insufficient. Each track binds to a bone only after the preorder child-count sequence of the track tree equals the bone tree of the bound BH3.
- Any mismatch is classified `Failed` with reason `topology_mismatch`, including the first differing preorder index and both counts. The clip is not partially bound.
- "Missing targets: 0" is reported only from a clip whose topology validated. A census never reports zero missing for an unvalidated clip.
- The reference zips the two trees depth-first (`ZipMatchingTreesDepthFirst`, Reference). Whether the reference validates child counts was not verified in this pass, because the extension source was not fetched. The C14 check does not rely on it.

### 2.6 TGA textures and alpha

Decoder: the existing `Panopticon.Data.Tga.TgaFile` (`src/Panopticon.Simulation/Data/Tga/TgaFile.cs`, checked). It reads uncompressed truecolor and black-and-white, and RLE truecolor. It rejects colour maps. `ConvertPixelsToRgba8(tgaFile)` returns RGBA and preserves the 32-bit alpha channel unless `alphaToOpaque` is set. C14b calls it with the default, so alpha is kept. Its row inversion is unconditional (data is bottom-up), and it ignores the descriptor bit. Every RoN file is bottom-left (Measured), so that is correct for this corpus. C14b checks the descriptor bit and classifies a top-left file `Unsupported`, reason `tga_origin_top_left`, rather than inverting it.

UV orientation (Checked): the reader keeps the stored BH3 texture coordinates; the importer converts each to `(u, 1 - v)` (`ToEngineUv`). The reference tool note writes v as `1.0 - v to match 3ds Max` (Reference). The decoder emits top-down rows and the PBR shader flips v once per sample (`SelectUV` in `PbrMetallicRoughness.frag`), so the imported value carries the single complement, as the SHOGUN 2 importer does; without it every texture samples upside down.

One gap: the 8-bit grayscale path of `ConvertPixelsToRgba8` writes alpha 255. The single 8-bit file (`art/RoNlogo_gear_ring_bump.tga`, which has 8 alpha bits) is UI, not a unit texture. C14 does not import it.

Header variants (Measured):

| Image type | Depth | Alpha bits | Files |
|---|---|---|---|
| RLE truecolor | 32 | 8 | 2113 |
| Uncompressed truecolor | 32 | 8 | 794 |
| Uncompressed truecolor | 24 | 0 | 82 (UI, credits, water, backgrounds; no unit textures) |
| Grayscale | 8 | 8 | 1 (UI, see above) |
| RLE truecolor | 24 | 0 | 1 |

Palettized files: 0. All 2991 files are genuine TGA, with no DDS or PNG payloads.

Unit texture alpha (Measured, from full decodes of the sampled files):

| Texture | Size | Alpha 0 | Alpha 255 | Distinct alpha | Mean RGB at alpha 0 |
|---|---|---|---|---|---|
| `art/horsearcher.tga` | 128 × 128, RLE | 0.0098 | 0.8132 | 201 | (206, 214, 224) |
| `art/horsearcher_asia.tga` | 128 × 128, RLE | 0.0118 | 0.8442 | 189 | (179, 181, 184) |
| `art/hoplite.tga` | 64 × 64, RLE | 0.0667 | 0.7366 | 188 | (33, 47, 57) |
| `art/archer.tga` | 64 × 64, RLE | 0.0168 | 0.6748 | 167 | (0, 0, 0) |
| `art/Euro_MTank.tga` | 256 × 256, RLE | 0.0040 | 0.9474 | 184 | (7, 16, 14) |

Across unit textures, transparent-pixel RGB varies (white, black, blue), and no uniform signature was found. Intermediate alpha values are common. Their meaning (team mask, edge antialiasing, or other) is Unknown.

Alpha policy (C14b, provisional):

- The decoded RGBA is stored unchanged in the texture binding. Alpha is not destroyed, quantised, or thresholded at import.
- The material's `ImportedAlphaMode` is set from the named constant `RonProvisionalAlphaMode = ImportedAlphaMode.Opaque`. The `AlphaCutoff` value is not used and is not asserted. The render output does not depend on the stored alpha under this mode, and the proof capture records that.
- A texture with any alpha below 255 emits the diagnostic `alpha_policy_provisional` with the texture path and the count of such texels.
- Alpha 0 texels therefore display their stored RGB in the proof capture. This is a known visible artifact of the provisional policy. It is accepted only to avoid asserting a cutoff the evidence does not support.
- The final render alpha policy is chosen from proof evidence, not from this document. The choice is one constant plus a material change, and it must be recorded in the proof.

Localized cutout investigation (Checked, 2026-12-24; deferred, not shipped):

- Scope, per the operator's constraint: a localized alpha-tested material only if defensible; otherwise the mode stays `Opaque` and the candidate, counts, and residual are reported. No blanket cutout and no team-colour speculation.
- Predicate (Measured): edge-connected patches with exactly 4 boundary edges/vertices (components can have 2, 4, or 10 faces), four UV corners sampling alpha zero, and sag/diagonal at most 0.08 with coincident transfer matched 156 of 860 pairs into 467 patches covering 970 faces; clear texture-padding regions appear as false positives. A further 411 pairs with alpha-zero hits lie outside the candidate and may overlap it, and 7062 alpha-zero-touching faces lie outside the candidate. The predicate was rejected and the cutout deferred; `Opaque` remains the shipped mode and alpha meaning stays Unknown.
- Material experiment (diagnostic only): a near-zero sampled-alpha cutoff of 1/1024 on the whole mesh removed the dark shield corners but damaged the lower garment, the neck, and the horse ear region; the two-sided variant filled neither neck gap. Samples are filtered values, not texels: an isolated source alpha of 1/255 exceeds the cutoff, while filtering can create small sampled values. The label is "near-zero sampled alpha", never an exact texel claim.
- Vision review of the source and the renders: identified atlas features match on all three units; the shipped mode is neutral `Opaque` and the shield artifact remains; the background gap follows the backdrop and normal versus two-sided renders are visually identical there; the source bind geometry suggests open meshes. No fix is inferred from any of this.
- Evidence: `/mnt/pit2/Network Storage/temp/ron-c14b-20261224T121635-alphaexp-{baseline,mask,doublesided}-shieldedge-hoplite.png` with the matching `-alphaexp-{baseline,mask,doublesided}-neck-` variants for hoplite and horse archer on blue and white backgrounds.

Team colour evidence (Measured unless marked):

- `Data/alternatecolors.xml` has nine team entries in each of the UNIT, TEXT, and BUILD sections.
- `Data/internal_strings.xml` line 1496 holds the string `teamcolors`. Line 1497 holds the path `.\art\conquest_team_colors.tga` (probe notes).
- `riseofnations.exe` contains the class name `ConquestTeamColors`. `patriots.exe` does not.
- `art/conquest_team_colors.tga` is 180 × 60 with alpha in {0, 255} only, and uniform white transparent RGB. This fits a UI mask. Its link to unit textures is unproven.
- None of the 13 files under `shaders/` mention team colour. `art/snow/` holds 345 whole-file seasonal variants.

Team colour mechanism: Unknown. C14 applies no tint. `ImportedMesh.HasHouseColor` is `false` for all RoN meshes, which is a provisional statement that no house-colour treatment is applied, not a claim that none exists.

### 2.7 BHA census (C14c, Measured)

A census of the full install by `BhaFile.Read` (`Panopticon.FileFormats.BigHugeGames`) enumerated 2062 `.bha` files, case-insensitive and recursive, in ordinal path order. Each file has one outcome. Anomalies: 0.

| Outcome | Files | Reason |
|---|---|---|
| `Imported` | 2032 | None |
| `ImportedWithDiagnostics` | 10 | `records_past_key_count`, 269 extra records |
| `Unsupported` | 20 | `multi_root_track_tree` 17, `chunk10_root` 3 |
| `Failed` | 0 | None |

- The first-root key sum equals the longest track sum in 2062 of 2062 files (2080 of 2080 trees). Maximum delta 8.87e-7 s against a 1e-6 s criterion.
- The 1/30 s grid (5e-4 s tolerance) holds for 67759 of 67759 first-root keys and 1410686 of 1410686 track keys. For first-root keys, the 1/20 s grid holds for 10.18% and the 1/15 s grid for 33.53%.
- Inferred: the times are per-key durations (section 2.5). The sum and grid checks agree with that reading and do not prove it. The grid alone does not separate duration from absolute time.
- The census does not check topology and claims no missing-target count.
- The 20 `Unsupported` files stay unimported. Their extra roots and chunk 10 records have Unknown meaning (section 8, row 4).

### 2.8 C14c proof and hoplite neck evidence

Proof: two headless `RonBhaProof` runs on 2026-12-24 from the same source. Each run captured 3 of 3 clips, with 0 missing animation targets (validated on all 3 clips), 0 mismatched bones, 0 missing textures, 0 empty frames, 0 static clips, 0 repeat-render mismatches, and 0 GIF failures. Their `hashes.txt` files are identical. The alpha policy is provisional `Opaque` (section 2.6) in every capture.

| Clip | Frames | Clip length (s) | Min coverage | Distinct frames | Bound targets |
|---|---|---|---|---|---|
| `hoplite-idle` (CHAR_IDLE1) | 58 | 4.8 | 59.03% | 57 of 58 | 116 channels, 29 bones |
| `hoplite-walk` (CHAR_WALK) | 12 | 1.0333 | 60.30% | 12 of 12 | 116 channels, 29 bones |
| `horsearcher-walk` (CHAR_SLOG) | 24 | 2.0 | 63.56% | 24 of 24 | 164 channels, 41 bones |

Frame counts follow the proof's sampling, `clamp(round(duration * 12), 2, 240)`, which depends on the inferred duration (section 2.7).

Runtime against source. An independent derivation from the pinned reference (Reference) was compared with engine dumps of the hoplite bind pose and CHAR_WALK frames 004 to 007, at the proof's sample times. The comparison ran in a probe outside the repository (`/tmp/opencode/c14/probes/c14c-neck-source/`). Values are engine units. Source units equal engine units divided by the bind root scale 0.11891460.

| Set | Max bone translation diff | Max vertex diff (181 vertices) |
|---|---|---|
| Bind | 4.960e-7 | 7.248e-7 |
| Walk 004 | 2.611e-6 | 2.929e-6 |
| Walk 005 | 2.511e-6 | 2.778e-6 |
| Walk 006 | 3.034e-6 | 3.126e-6 |
| Walk 007 | 1.295e-6 | 1.679e-6 |

The runtime's stored-times-relative-times-yaw check matches the dumped world matrices within 4.3e-7 engine units in all five sets. The largest vertex difference is 3.13e-6 engine units, or 2.6e-5 source units.

This supports the existing source and reference-model limitation (sections 3 and 8, row 8). It is not evidence that the original game renders this geometry, and it says nothing about geometry the source file does not contain.

Neck geometry (from the pose dumps):

- Bone 7, `Bip01 Neck`, carries 3 vertices (indices 14 to 16), each bound to bone 7 with weight 1.0.
- In every dumped pose, the three vertices share one deformed position (pre-yaw, engine units):

| Pose | Vertices 14, 15, 16 |
|---|---|
| Bind | (-0.00508, 0.02927, 3.67522) |
| Walk 004 | (-0.19203, 0.27497, 3.51654) |
| Walk 005 | (-0.19729, 0.33432, 3.59321) |
| Walk 006 | (-0.17667, 0.28088, 3.64164) |
| Walk 007 | (-0.18826, 0.18366, 3.62774) |

- The importer adds no vertices. The coincidence appears in the reference-derived positions, which match the runtime within 3.13e-6 engine units, so it comes from the source data.
- Neck to head is the bind-chosen partner seam, 14 pairs, bind gap 1.555 to 5.073 source units.

Rendered evidence (`neck-visual/metrics.txt`, run `ron-c14c-20261224T150821665`, and an independent crop-level visual review of the raw PNGs):

- Visual review, bind pose and walk frames 004 to 007, both backgrounds: the rear-neck notch shows clear background in the bind pose and in every sampled walk pose. The head and torso still meet in projection. The notch takes the clear colour of the active background (blue or off-white) and remains in the two-sided variants.
- Visual review, two-sided against single-sided: frame 005 has 28 neck-region RGB pixels that change, 18 of which stop matching the clear colour. The bind pose, 004, 006, and 007 show no RGB change in the crop.
- Metrics, two-sided against single-sided, all bind and walk frames on both backgrounds: coverage changes by at most 0.01 percentage points, and enclosed-background pixels by at most 13. Pixel differences per pair are 49077 to 60722 of 1048576. The variant therefore changes more than shading: a small amount of coverage changes in the neck region at 005, and the metric changes are small everywhere else.
- Reading: in the reviewed poses the two-sided variant fills at most a few neck-region pixels, and only at 005. Backface geometry is not the main cause of the notch at the viewed pixels. The gap persists under the two-sided variant, so this rules out a backface-only explanation for the reviewed poses. It does not show that the source mesh is closed or complete at the neck.
- Source and runtime: the bind and walk dumps match the reference-derived positions (section above). The three neck vertices coincide in every pose, so the notch's geometric input is present in the source positions, not added by the importer. That is consistent with the rendered gap. It does not establish that the original game renders the same geometry or the same gap.

Uncertainty and limits:

- Whether the original game's mesh is open at the neck is Unknown. The proof's evidence is a model-side reproduction, not a comparison with the original game's rendering.
- The derivation and vertex comparison run in a probe outside the repository, so these figures cannot be regenerated from the repository alone.
- Full-sequence visual review (independent, all 94 proof frames): no ground plane is drawn, hoof contact is uncertain, and real-time cadence is uncertain. The idle loop from frame 057 to 000 shows fast forearm movement while the source endpoints nearly match.
- Timing: sampling is the fixed 12 fps grid over the inferred clip duration (section 2.7). Whether the sampled cadence matches the game's real-time cadence is Unknown. GIF delays are 80 or 90 ms.
- The proof draws no ground plane or grid (`StandaloneCaptureOptions` sets only the background and camera fit). Hoof contact against a ground is not assessed by any automated check.
- The neck gap is measured under the provisional `Opaque` policy. Its relation to alpha is Unknown; the cutout investigation (section 2.6) is deferred.
- Warm-up and repeat-render handling is stated per run in `validation_guide.md`, not here.

---

## 3. Handedness, units, and scale

Reference claim (Reference): `Bh3GltfConverter.ConvertBone` says BH3 is left-handed with X left, Y back, Z up, and glTF is right-handed with Y up. The converter applies a -90 degree X rotation to the root bone's translation and rotation, reverses triangle winding on output, and writes the inverse of each stored quaternion.

Measured evidence consistent with the claim: Z coordinates span negative and positive values in most models; winding is mostly inward under the right-handed reading (section 2.4); quaternions are unit length (probe).

Inference: the claim is consistent with the data and is not proven.

Quaternion convention (Unknown): the probe compared plain and inverse readings on the horse archer. All 319 vertices fall inside the XML sphere under both. The test cannot discriminate, because the bind quaternions are near identity.

Coordinate correction (Checked code path and run observation; not a visual acceptance):

- The reference's -90 degree X pitch is its BH3 Z-up to glTF Y-up conversion, a property of the glTF target. It is not a requirement of BH3 itself.
- Panopticon is Z-up like the BH3 source: the capture camera uses Z as up (`StandaloneModelCapture` passes `Vector3.UnitZ` as the camera up) and the ground transform levels subjects on Z. A -90 degree root pitch therefore tips every subject rendered in Panopticon.
- The first proof capture applied the reference pitch and tipped all subjects; the capture failed and is retained as failure evidence. The importer keeps the stored root orientation: `RonModelImporter.RootAxisPitchRadians` is 0 radians, so the source Z-up pose passes through unchanged. No C14 stage applies the -90 degree pitch.
- This replaces the earlier decision that carried the reference rotation into C14b as a constant awaiting the proof. The correction rests on the engine code path and the retained failed capture. The pitch-0 captures passed the appearance review recorded below; that review does not settle the winding and quaternion constants.

Decisions for C14b (implementation constants, not evidence):

- Root axis pitch: 0 radians, named constant. The -90 degree value belongs to the reference's glTF conversion and is used nowhere in C14.
- Winding reversal: applied, reference default, one named constant. Provisional; no posed-clip capture has tested it.
- Quaternion convention: inverted, reference default, one named constant. Provisional; the probe above cannot discriminate and no posed clip has been captured.

Scale calibration (empirical, provisional):

- `RonUnitBinding` reads the UNIT `scale` attribute. `RonModelImporter` receives it as `unitScale` (1.0 when no unit is bound) and combines it once with the common calibration constant `RonToEngineScale = 0.103404`.
- The combined factor applies on the root bone only: its bind scale and its bind translation are each scaled exactly once, and child bones inherit the factor through the hierarchy. Stored vertex positions are unchanged; the scale is a skeleton transform, not a change to source values.
- Derivation (Measured, empirical bracket): gear-independent sole-to-head bone origins after the XML scale give the hoplite 35.643748 source units against the native Ranger ground-to-head landmark of 3.685690 engine units, a quotient of 0.103404. The whole-crown rendered ratio 41.272135 / 4.452673 suggests 0.107886. Neither model has a separable plume and the rigs differ, so the landmarks bracket the factor. The range is empirical and is not physical metres.
- The relative XML scales stay in force; the calibration is one common multiplier on top. The unbound default imports at XML scale 1.0 and carries the calibration factor alone.
- C14c is unproven on scale: source translation keys and offsets, including root-motion scaling, must stay consistent with the calibration. Nothing implements that; this is a design constraint, not code.
- Tests cover 1.0, 1.15 (hoplite), and 0.9 (Euro_MTank). Each test asserts that the stored positions are bit-identical before and after, that the root bind matrix carries the combined factor, and that the proof capture's bounding box scales by that factor within tolerance.
- Whether the calibrated output matches the game's own rendering is Unknown. The current evidence is the pairwise Ranger review below.

Appearance and scale review (Checked, 2026-12-24 calibrated captures):

- Reviewed evidence: `/mnt/pit2/Network Storage/temp/ron-c14b-20261224T115122-side-{hoplite,mediumtank,horsearcher}-ranger.png` and the solo `ron-c14b-20261224T115122-{hoplite,mediumtank,horsearcher}.png`, each pair on one baseline with a level long-distance perspective camera and both subjects at the same depth. The latest prefix `ron-c14b-20261224T120221` shares the exact render and adds neck-background and UV-overlay variants. These supersede the first run's illegible comparison.
- Verdicts, limited to what was reviewed: hoplite and medium tank visible appearance pass; horse archer overall appearance and pose pass, with fine anatomy uncertain. All three pairwise Ranger comparisons pass qualitatively at the calibrated scale, and the reviewer reads the calibrated sizes as plausible. Exact height ratios were not visually verified, and the captures do not establish canonical fidelity.
- UV mapping reads as expected: atlas emblems, hatches, and the horse archer caparison land where their textures intend (visual only).
- Measured post-calibration rendered heights (engine units): hoplite 4.268, medium tank 3.898, horse archer 5.693, against the Ranger's 4.453.
- Neck gaps show against contrasting backgrounds (`ron-c14b-20261224T120221-neck-{hoplite,horsearcher}-{blue,white}.png`), so they are coverage gaps; whether the cause is geometry or culling is uncertain until verified.
- Rejected pre-calibration baseline (historical, prefix `ron-c14b-20261224T110602`): raw source scale rendered Ranger 4.453, hoplite 41.272, medium tank 37.698, horse archer 55.054 engine units, ratios 9.269, 8.466, and 12.364 against the Ranger. The operator rejected that scale; only the crown pair feeds the calibration bracket above.

Units: no metre conversion is established. Source units are kept. Reference horse archer bounds are about 20 by 48 by 28 units (local BH3 bounds, Measured). Their relation to metres is Unknown; real-world scale is an operator decision.

---

## 4. XML resolution

### 4.1 Installation locator

`EnvironmentInstallationLocator.FindInstallations` (`src/Panopticon.Simulation/Data/InstallationLocator.cs:70`) builds the variable name from the game identifier: `game.Identifier.ToUpperInvariant() + "_PATH"`. The identifier for Rise of Nations is `ron`, which gives `RON_PATH` with no change to the locator. The Steam and registry locators are unaffected.

Proposed wiring (C14a): a `RonDefinition` with `Identifier = "ron"`, a probe that requires `Data/current_version.xml` and `art/`, and no base game. The definition follows the `GeneralsDefinition.Probe` pattern. The identifier is lowercase like the existing `cnc_generals`. C14a checks that no other definition already uses `ron`.

Example: `RON_PATH="/mnt/pit2/Network Storage/Transfer/Rise of Nations"`.

### 4.2 Path resolution (`DiskFileSystem`)

`DiskFileSystem.GetFile` (`src/Panopticon.IO/DiskFileSystem.cs:39`) works in two steps (checked):

1. It normalises separators and checks the exact path with `FileInfo.Exists`. On Linux this succeeds only when the casing matches.
2. On a miss, `GetFileCaseInsensitive` walks the path one segment at a time, matching each segment with `OrdinalIgnoreCase` against the directory listing.

Consequences:

- Case-insensitive lookup is provided, but only by step 2. It is not an index. It returns the first match in enumeration order, so duplicate names that differ only in case are not detected by `GetFile`.
- Step 2 does not skip a `.` segment. A `.\art\...` XML path with mismatched casing misses in step 2. The importer therefore strips the leading `.\` (or `./`) and converts backslashes to forward slashes before calling `GetFile`. This is a code reading, not a probe result. C14a adds a unit test for it.
- The returned `FileSystemEntry.FilePath` carries the disk's casing, from `FileInfo.FullName`.
- Collisions are detected by the catalog, not by `GetFile`. `RonUnitCatalog` lists each referenced directory with `GetFilesInDirectory` and fails with reason `case_collision` if two entries match one normalised name case-insensitively. The probe measured 0 such collisions for `.bh3`, `.bha`, and `.tga` in `art/`. Terrain was not checked.

### 4.3 Resolution chain

1. `Data/unit_graphics.xml` `<UNIT name="...">` gives `model`, `texture`, `skeleton`, `scale`, `<ANIM name="CHAR_*" file="...">` children, `<BOUNDINGVOLUMES>`, and event elements.
2. `Data/anim_graphics.xml` `<ANIM name="..." file=".\art\....bha">` maps the symbolic name to a path.
3. Each path is normalised (section 4.2) and resolved through `DiskFileSystem`.
4. `skeleton="..."` names an entry in the `<SKELETONS>` block of `unit_graphics.xml`. The entry gives a texture and a model. It is parsed and recorded, not loaded.

The texture virtual path given to C1 is the normalised forward-slash path (for example `art/horsearcher.tga`). `ImportedImageSource.CreateVirtualPath` rejects backslashes (checked).

### 4.4 Horse archer CHAR mapping

Measured in `Data/unit_graphics.xml` `HORSEARCHER-DEFAULT-AGE0`, lines 15291 to 15324:

| CHAR key | Symbolic ANIM | `anim_graphics.xml` file | Disk file | Clip root sum (s) |
|---|---|---|---|---|
| `CHAR_DEFAULT` | HorseArcher Default | `.\art\horsearcher_default.bha` | `horsearcher_default.BHa` | 2.0667 |
| `CHAR_IDLE1` | HorseArcher Idle1 | `.\art\horsearcher_idle1.bha` | `horsearcher_idle1.BHa` | 5.4000 |
| `CHAR_SLOG` | HorseArcher Walk | `.\art\horsearcher_walk.bha` | `horsearcher_walk.BHa` | 2.0000 |
| `CHAR_WALK` | HorseArcher Run | `.\art\horsearcher_run.bha` | `horsearcher_run.BHa` | 1.4667 |
| `CHAR_JOG` | HorseArcher Run | `.\art\horsearcher_run.bha` | `horsearcher_run.BHa` | 1.4667 |
| `CHAR_ATTACK1` | HorseArcher Attack1 | `.\art\horsearcher_attack1.bha` | `horsearcher_attack1.BHa` | 1.7000 |

`CHAR_SLOG` resolves to the Walk clip, and `CHAR_WALK` resolves to the Run clip. This is what the XML says. That SLOG means slow walk is Inferred from the name. The walk clip is longer than the run clip, which fits a slower gait but does not prove the mapping.

The other horse archer `ANIM` rows (ATTACK2, ATTACK3, ATTACKWALK, `DEATH_*`, IDLE2, IDLE3) resolve to files that exist (probe trace, Measured).

Variant units (names checked in the design pass; file resolution checked for all names in the table):

| UNIT key | Line | Model | Texture | Resolution |
|---|---|---|---|---|
| HORSEARCHER-ARAB-AGE0 | 15325 | `horsearcher_arab.bh3` (disk `.BH3`) | `horsearcher_arab.tga` | Model case differs |
| HORSEARCHER-ASIAN-AGE0 | 15359 | `horsearcher_asian.bh3` (disk `.BH3`) | `horsearcher_asia.tga` | Model and texture stems differ |
| HORSEARCHER-AMERICAN-AGE0 | 15393 | `horsearcher_amer.bh3` (disk `Horsearcher_Amer.BH3`) | `horsearcher_amer.tga` (disk `horsearcher_Amer.tga`) | Case differs |
| HORSEARCHER-NA-AGE0 | 15427 | `horsearcher_NA.bh3` (disk `horsearcher_na.BH3`) | `horsearcher_NA.tga` (disk `Horsearcher_NA.tga`) | Case differs |
| HORSEARCHER-INDIA-AGE0 | 15461 | `horsearcher_india.bh3` (disk `.BH3`) | `horsearcher_india.tga` (disk `.tga`) | Case differs |

The 19 model, texture, and clip names checked in the design pass (this table, section 4.5, and the horse archer and hoplite clips) resolve on disk: 8 by exact name and 11 only case-insensitively (Measured, `ls` check against `art/`).

Bounding and events (Measured):

- `<BOUNDINGVOLUMES><SPHERE x="0" y="0" z="40" rad="60"/>` for the horse archer. All 319 vertices fall inside under both quaternion readings.
- Hoplite's sphere has radius 40 at (0, 0, 30). 163 of 181 vertices fall inside under the plain reading and 162 under the inverse. The XML volume is approximate.
- Event elements carry start times in milliseconds. C14 parses them and does not play them.

### 4.5 Hoplite and medium tank

Hoplite (Measured): `HOPLITE-DEFAULT-AGE0` at line 4870. Model `.\art\hoplite.bh3` (disk `hoplite.bh3`), texture `.\art\hoplite.tga`, skeleton `Biped`, scale 1.15. Clips `hoplite_default.bha`, `hoplite_idle1.bha`, and `hoplite_walk.bha` exist. `hoplite_default.bha` has 29 tracks (Measured); the other two were checked for existence only.

Medium tank (Measured): `MEDIUMTANK-DEFAULT-AGE0` at line 19247. Model `.\art\Euro_Mtank.bh3` resolves to `Euro_MTank.BH3`, and texture `.\art\Euro_Mtank.tga` resolves to `Euro_MTank.tga`. Scale 0.9. No skeleton attribute. Clip `mediumtank_default.bha` has 12 tracks, equal to the 12 bones. `CHURCHILLDES-DEFAULT-AGE0` reuses the model with `Euro_MTank_desert.tga`.

### 4.6 Skeleton models and restriction

`skeleton="Knight"` resolves to `<SKELETON name="Knight">` at line 42798 (texture `skeleton_horse.tga`, model `skeleton_horse.bh3`, 34 bones, probe). The horse archer has 41 bones, and its clips have 41 tracks. The clips match the unit model, not the skeleton model. Biped skeleton: 27 bones, against hoplite's 29.

The role of skeleton models is Unknown. C14 loads none. Clips bind only to the unit model's bones.

`<RESTRICTION name="HORSEARCHER" node="4" minangle="-150" maxangle="150"/>` at line 42766 names node 4. Whether `node` is a bone index is Unknown. C14 does not apply it.

---

## 5. Shared reader and ownership

Decision: one neutral project, `src/Panopticon.FileFormats.BigHugeGames`, holds the shared Big Huge Games readers. It has no Simulation dependency. Existing precedents are `Panopticon.FileFormats.RefPack` and `Panopticon.FileFormats.Granny`.

Ownership (OpenProject numbers from the Track C rows and the brief; not re-checked in OpenProject in this pass):

| Shared part | First owner | Later owner extends |
|---|---|---|
| Chunk container and BH3 reader (chunks 0 to 7) | C11b #1196 or C14b #1259, whichever lands first | The other extends with its dialect |
| BHA reader baseline (chunks 0, 7, 8) | C11c #1197 or C14c #1260, whichever lands first | The other extends with its dialect |

C14b implements the chunk container and the BH3 reader only. C14b does not implement the BHA reader. C14c depends on the BHA baseline and implements it if C11c has not landed.

Dialect checks:

| Check | Rise of Nations | Rise of Legends (C11) |
|---|---|---|
| BH3 mesh children | exactly (2, 3, 4, 5); other children `Unsupported` or skipped per section 7 | C11 lists chunk 8 (tangents) and chunks 13 to 18 (bounds, attachments) |
| BH3 root pairs | one pair; two pairs `Unsupported` | Not measured for RoL |
| BHA chunk 130 | absent | flags (C11c) |
| BHA chunk 10 root | `Unsupported` | Not measured for RoL |
| Blended skin | absent | chunks 50, 51 (C11c) |

Game-specific parts stay separate: the RoN binding uses `RonUnitCatalog` and `unit_graphics.xml`; RoN textures are TGA through `TgaFile`; RoN files are loose and read through `DiskFileSystem`. RoL uses its own binding, DDS-in-`.tga` textures, and `WarBuilderBigFileSystem`.

Format ids are family scoped: `RON_BH3` and `RON_BHA` here; `ROL_BH3` and `ROL_BHA` in C11.

---

## 6. Phases

| Phase | Ticket | Deliverable | Depends on |
|---|---|---|---|
| C14a | [#1258](https://projects.reid-corp.com/work_packages/1258) | `RonDefinition` (identifier `ron`, `RON_PATH`) and probe, `RonUnitCatalog` for `unit_graphics.xml` and `anim_graphics.xml`, path normalisation (section 4.2), collision detection, `<SKELETONS>` parse only. Factory signature change (section 6.1) with its call sites | C1 |
| C14b | [#1259](https://projects.reid-corp.com/work_packages/1259) | `RON_BH3` reader and importer in `Panopticon.FileFormats.BigHugeGames` (chunk container, BH3 chunks 0 to 7, the outcome taxonomy of section 7). Rigid import with bone-local positions and bind pose. `TgaFile` reuse. Provisional alpha policy. Texture binding. Empirical `RonToEngineScale` calibration times the XML scale on the root bind | C14a, C3 |
| C14c | [#1260](https://projects.reid-corp.com/work_packages/1260) | BHA baseline (chunks 0, 7, 8; shared with C11c #1197), topology validation against the bound BH3, key-to-channel mapping, `CHAR_*` binding | C14b, C2, C4c |

Track C rows match these dependencies.

Census acceptance: each census lists every file under one outcome: `Imported`, `ImportedWithDiagnostics`, `Unsupported`, or `Failed`, each with path and reason. A census passes when every file has exactly one outcome and every `Unsupported` and `Failed` entry has a reason. A census never reports fabricated zero counts. For example, "missing targets 0" appears only for a clip whose topology validated.

### 6.1 Factory signature

The current factories take GLTF-specific arguments (`src/Panopticon.Simulation/Content/Importing/ExternalFormatFactory.cs:45`, `:60`):

- `TryCreateModelImporter(string formatId, GltfImportOptions options, GltfImportDiagnostics? diagnostics, out IModelImporter? importer)`;
- `TryCreateAnimationImporter(string formatId, GltfImportOptions options, GltfImportDiagnostics? diagnostics, out IAnimationImporter? importer)`.

The RON importers take neither argument. They need a neutral diagnostics sink. No neutral sink exists today; `GltfImportDiagnostics` and `GrannyImportDiagnostics` are family-specific. The existing signatures therefore cannot accept RON calls without passing unrelated values.

Proposed change (C14a): introduce one internal options type that carries family-specific inputs.

```csharp
internal sealed record ExternalImporterOptions(
    GltfImportOptions Gltf,
    GltfImportDiagnostics? GltfDiagnostics,
    ExternalImportDiagnostics? Diagnostics);
```

`ExternalImportDiagnostics` is a new neutral sink (a list of classified entries with path and reason). The factory methods become:

- `TryCreateModelImporter(string formatId, ExternalImporterOptions options, out IModelImporter? importer)`;
- `TryCreateAnimationImporter(string formatId, ExternalImporterOptions options, out IAnimationImporter? importer)`.

The GLTF branch passes `options.Gltf` and `options.GltfDiagnostics`. The RON branch passes `options.Diagnostics`. The signatures change, so every call site changes in the same card. Call sites in the repository (checked by grep):

- `src/Panopticon.Tools.TestHarness/ExternalModels/ExternalModelHost.cs:203` and `:229`;
- `src/Panopticon.Benchmarks.Simulation/Experiments/ModelImportExperimentImplementations.cs:43` (the `CreateGltf` helper), `:45`, and `:48`;
- `test/Panopticon.Simulation.Tests/Content/Importing/ExternalAssetInspectionTests.cs:341` to `:366` (five calls, including the `"W3D"` negative cases).

These four files change in C14a. No behaviour changes for GLTF. The existing GLTF tests must pass unchanged in assertions.

---

## 7. Malformed, unknown, and classified outcomes

Outcome taxonomy (used by the census and by the importers):

| Outcome | Meaning | Imported? |
|---|---|---|
| `Imported` | Parsed, all required semantics used, no diagnostics | Yes |
| `ImportedWithDiagnostics` | Parsed and used, with bounded data ignored and reported | Yes |
| `Unsupported` | Recognised file whose required semantics C14 does not implement. Contextual reason and path | No |
| `Failed` | Malformed, inconsistent, or unvalidated. Reason and path | No |

Rules:

| Condition | Outcome and reason |
|---|---|
| Chunk coverage mismatch, or a child extent beyond its parent | `Failed`, `coverage_mismatch`, path and chunk id |
| Unknown chunk id, bounded, not a required semantic (BH3 or BHA) | Skipped, with a diagnostic naming the id, path, and size. Result `ImportedWithDiagnostics` (per #1259) |
| Unknown chunk id, required for the semantic | `Unsupported`, `required_chunk_unknown`, with the id and path |
| BH3 second mesh and bone pair | `Unsupported`, `multi_part_root`, with the path. Not imported as a partial model |
| BHA more than one chunk 8 root | `Unsupported`, `multi_root_track_tree`, with root count and track counts |
| BHA chunk 10 root | `Unsupported`, `chunk10_root`, with count and record size |
| BHA records past `keyCount` | `ImportedWithDiagnostics`, `records_past_key_count`, with count |
| BH3 `w` not equal to 1.0 | `Failed`, `position_w_not_one` |
| BHA root sum not equal to the longest track sum | `Failed`, `timeline_sum_mismatch` |
| BHA track count or preorder topology differs from the bound BH3 | `Failed`, `topology_mismatch`, with both counts and the first differing index. No partial binding |
| Clip references a bone index with no bone in the bound BH3 | `Failed`, `target_missing`. Counted as a failure, not as zero missing |
| XML path missing on disk | `Failed` for the affected asset, `asset_missing`, with unit key and path. The rest of the unit still imports if the model is present |
| Texture missing | `ImportedWithDiagnostics`, `texture_missing`, with unit key and path. Imported untextured |
| Case-insensitive collision in a referenced directory | `Failed`, `case_collision`, with both paths |
| TGA with top-left origin, colour map, or palettized data | `Unsupported`, reason per case |
| Zero-vertex bone | Kept as a node. It has no vertices and is reported only when the bone is referenced |
| Duplicate bone names | Not an error. Binding uses the preorder index in the BH3 tree, never the name. Display labels get an index suffix |
| Extra unit `scale` values in the proof set | Applied (section 3). Recorded in the proof, not as a diagnostic |

Duplicate bone names: `delbowright` occurs twice in `horsearcher.BH3`. A name lookup would bind one clip track to an arbitrary bone. The binding key is the preorder index, validated by the topology check. Names identify nothing.

Index and hierarchy: a track binds to a bone only when both preorder child-count sequences are equal. The check is structural. Equal topology does not prove that track `i` drives bone `i` semantically. The proof capture compares the animated pose with the expected motion, and that comparison is the semantic evidence.

Reference matching: the reference uses depth-first zipping (`ZipMatchingTreesDepthFirst`, Reference). That is an inference about its intent, not verified against all data. C14 validates explicitly and does not rely on the zip.

---

## 8. Unknowns

| # | Question | Provisional behaviour in C14 | Settled by |
|---|---|---|---|
| 1 | Whether BH3 or BHA has a version field the reference does not read | Unversioned parsing. Coverage mismatch fails | Strict coverage on new files; any unknown format evidence |
| 2 | Meaning of the normal pad bytes when not debug fill | Skipped | Probe of values by vertex class |
| 3 | Meaning of the second BH3 mesh pair | `Unsupported` | Proof with a file that needs it |
| 4 | Meaning of BHA chunk 10 and extra chunk 8 roots | `Unsupported` | Proof with a file that needs them |
| 5 | Use of texture alpha (team mask, antialiasing, other) | Stored, provisional `Opaque` material mode (section 2.6) | Localized-cutout predicate rejected, cutout deferred (section 2.6); any team-colour card |
| 6 | Quaternion convention (plain or inverse) | Reference convention; one constant | Proof capture of a posed clip |
| 7 | Triangle winding direction | Reference reversal; one constant (section 3) | Proof capture |
| 8 | Bind-pose semantics beyond the rest-pose mapping: animation binds, C14c behaviour | Rest-pose mapping is a code-path fact with identity inverse bind (section 2.4); the rest stays Unknown | Posed-clip capture; the static rest pose passed appearance review (section 3) |
| 9 | Meaning of XML `scale` in game rendering | `RonToEngineScale` times the XML scale on the root bind (section 3) | Pairwise Ranger comparisons passed qualitatively at the calibrated scale (section 3); the factor is empirical, not physical metres |
| 10 | Skeleton model role | Not loaded | Investigation after C14c |
| 11 | Node index in `RESTRICTION` | Not applied | Gameplay card |
| 12 | Whether expansion content changes asset sets | Not separated | Census of a base-only install |
| 13 | Whether any BHA key times are absolute | No evidence either way beyond the structural observations in section 2.5 | Any file failing the timeline check (`Failed`) |

---

## 9. Architecture diagrams

Types marked new are added by C14 cards. The rest exist today, checked against source in this pass.

Factory and locator: the factory takes `ExternalImporterOptions` (new, section 6.1). The locator is the existing `EnvironmentInstallationLocator`, which resolves `RON_PATH` through identifier `ron`.

```mermaid
classDiagram
  class EnvironmentInstallationLocator {
    FindInstallations(game)
  }
  class RonDefinition {
    new
    Identifier ron
    Probe(root)$
  }
  class FileSystem {
    GetFile(filePath) FileSystemEntry
    GetFilesInDirectory(directoryPath, searchPattern, searchOption)
  }
  class DiskFileSystem {
    GetFile(filePath) FileSystemEntry
    GetFileCaseInsensitive(normalizedPath)
  }
  class AssetImportContext {
    FileSystem
    Language
  }
  class ExternalImporterOptions {
    new
    Gltf
    GltfDiagnostics
    Diagnostics
  }
  class ExternalFormatFactory {
    TryCreateModelImporter(formatId, options, importer)$
    TryCreateAnimationImporter(formatId, options, importer)$
  }
  class IModelImporter {
    Id
    ImportModel(name, context) ImportedModel
    ImportSkeleton(name, context) ImportedSkeleton
  }
  class IAnimationImporter {
    Id
    ImportAnimation(name, context) ImportedAnimation
  }
  class RonUnitCatalog {
    new
    Resolve(unitKey, context) RonUnitBinding
  }
  class RonUnitBinding {
    ModelPath
    TexturePath
    Scale
    ChrToClip
  }
  class RonPathNormalizer {
    Normalize(xmlPath) string$
  }
  class RonImportOutcome {
    Status
    Reason
    Path
  }
  class Bh3File {
    new
    Read(stream, dialect) Bh3File$
    Parts
    Bones
  }
  class BhaFile {
    new
    Read(stream, dialect) BhaFile$
    Roots
  }
  class RonTopologyValidator {
    Validate(track tree, bone tree) RonImportOutcome$
  }
  class TgaFile {
    FromStream(stream)$
    ConvertPixelsToRgba8(tgaFile, alphaToOpaque)$
  }
  class RonModelImporter {
    new
    Id RON_BH3
    ImportModel(name, context)
    ImportSkeleton(name, context)
  }
  class RonAnimationImporter {
    new
    Id RON_BHA
    ImportAnimation(name, context)
  }
  class ImportedModel {
    Name
    Skeleton
    SkeletonOrigin
    SubObjects
  }
  class ImportedSubObject {
    FullName
    ParentBoneIndex
    RenderObject
  }
  class ImportedMesh {
    HasHouseColor
    Indices ushort
    MeshParts
    Materials
  }
  class ImportedVertex {
    BoneIndex0
    BoneWeight0
  }
  class ImportedMaterial {
    CreatePbrMetallicRoughness(payload, properties)$
  }
  class ImportedPbrMetallicRoughness {
    AlphaMode
    AlphaCutoff
    BaseColorTexture
  }
  class ImportedTextureBinding {
    ImageSource
    UvSet
    Sampler
    Role
  }
  class ImportedImageSource {
    CreateVirtualPath(virtualPath)$
  }
  class ImportedSkeleton {
    Name
    Bones
  }
  class ImportedBone {
    ParentIndex
    BindLocalMatrix
    BindScale
    InverseBindMatrix
  }
  class ImportedAnimation {
    Duration
    Channels
  }

  EnvironmentInstallationLocator ..> RonDefinition : identifier ron
  RonDefinition ..> DiskFileSystem : probe and root
  FileSystem <|-- DiskFileSystem
  AssetImportContext --> FileSystem
  ExternalFormatFactory --> ExternalImporterOptions
  IModelImporter <|.. RonModelImporter
  IAnimationImporter <|.. RonAnimationImporter
  ExternalFormatFactory ..> RonModelImporter : RON_BH3
  ExternalFormatFactory ..> RonAnimationImporter : RON_BHA
  RonModelImporter --> RonUnitCatalog
  RonModelImporter --> Bh3File
  RonModelImporter --> TgaFile
  RonModelImporter --> ImportedModel
  RonAnimationImporter --> BhaFile
  RonAnimationImporter --> RonTopologyValidator
  RonUnitCatalog --> RonPathNormalizer
  RonUnitCatalog --> FileSystem
  ImportedModel --> ImportedSkeleton
  ImportedModel --> ImportedSubObject
  ImportedSubObject --> ImportedMesh
  ImportedMesh --> ImportedVertex
  ImportedMesh --> ImportedMaterial
  ImportedMaterial --> ImportedPbrMetallicRoughness
  ImportedPbrMetallicRoughness --> ImportedTextureBinding
  ImportedTextureBinding --> ImportedImageSource
  ImportedSkeleton --> ImportedBone
  RonAnimationImporter --> ImportedAnimation
```

Static model import (C14b). Texture binding goes through the normalised virtual path. The materializer resolves it through the same file system. Proof scenario precedent: `BuiltInScenario.Ee2NifProof` (`src/Panopticon.Tools.TestHarness/BuiltInScenario.cs:19`). Its name for this family is proposed only.

```mermaid
sequenceDiagram
  participant S as RonProofScenario (proposed)
  participant F as ExternalFormatFactory
  participant U as RonUnitCatalog
  participant MI as RonModelImporter
  participant FS as DiskFileSystem
  participant B as Bh3File
  participant T as TgaFile
  participant C as StandaloneModelCapture
  S->>F: TryCreateModelImporter("RON_BH3", options)
  F-->>S: RonModelImporter
  S->>U: Resolve("HORSEARCHER-DEFAULT-AGE0")
  U->>FS: GetFile(normalized model path)
  FS-->>U: FileSystemEntry (disk casing)
  U-->>S: RonUnitBinding (model, texture, scale 1.0)
  S->>MI: ImportModel("art/horsearcher.bh3", context, unitScale)
  MI->>FS: GetFile(path).Open()
  FS-->>MI: stream
  MI->>B: Read(stream, RonDialect)
  alt coverage mismatch
    B-->>MI: Failed(coverage_mismatch, path)
    MI-->>S: RonImportOutcome Failed
  else two mesh pairs
    B-->>MI: Unsupported(multi_part_root, path)
    MI-->>S: RonImportOutcome Unsupported
  else single pair
    B-->>MI: positions, normals, UVs, indices, bones
    MI->>MI: rigid vertices, bind pose, root scale
    MI->>T: decode texture (via normalized virtual path)
    T-->>MI: RGBA, alpha preserved
    MI-->>S: ImportedModel, provisional Opaque material
  end
  S->>C: Capture(model, fixed camera)
  C-->>S: PNG (proof evidence)
```

Clip import with topology validation (C14c). Binding never runs before validation. Proof scenario as above.

```mermaid
sequenceDiagram
  participant S as RonProofScenario (proposed)
  participant AI as RonAnimationImporter
  participant BA as BhaFile
  participant TV as RonTopologyValidator
  participant M as ImportedModel
  S->>AI: ImportAnimation("art/horsearcher_attack1.bha", context)
  AI->>BA: Read(stream, RonDialect)
  alt more than one chunk 8 root or chunk 10 root
    BA-->>AI: Unsupported(multi_root_track_tree or chunk10_root)
    AI-->>S: RonImportOutcome Unsupported
  else one chunk 8 root
    BA-->>AI: track tree, key records, root sum
    AI->>AI: check timeline sum equals longest track sum
    alt timeline mismatch
      AI-->>S: Failed(timeline_sum_mismatch)
    else timeline matches
      AI->>TV: Validate(track preorder child counts, bound bone preorder child counts)
      alt topology differs or count differs
        TV-->>AI: Failed(topology_mismatch, first index)
        AI-->>S: RonImportOutcome Failed
      else topology equal
        TV-->>AI: Validated
        AI->>M: channel per track, bone index = preorder index
        AI-->>S: ImportedAnimation with direct-index targets, missing targets 0 (validated only)
      end
    end
  end
```

Proposed only, not part of C14: the Shogun2 scenario in C12 would follow the same pattern.

---

## 10. Sources

Reference, pinned: `https://github.com/ptasev/Rise-of-Nations/tree/a3b6b89ee6ea4dfc3f1d0d019882be2b62e4170e`

- `src/RoNLibrary/IO/BinaryReaderExtensions.cs`: chunk header, cstring, quaternion order (Checked).
- `src/RoNLibrary/Formats/Bh3/Bh3File.cs`: BH3 chunk layout, root and mesh pair handling, bone record (Checked).
- `src/RoNLibrary/Formats/Bh3/Bh3Bone.cs`: bone fields (Checked).
- `src/RoNLibrary/Formats/Bha/BhaFile.cs`: BHA chunk layout, single root read, `Patch()` grid and dummy keys (Checked).
- `src/RoNLibrary/Formats/Gltf/Bh3GltfConverter.cs`: handedness comment, root transform, winding reversal, per-bone world transform of vertices, duplicate-name renaming, depth-first binding, key accumulation (Checked).
- `src/010templates/BH3.bt` and `BHa.bt`: comments on UV flip and key offsets. Not re-read in this pass. Cited as notes only.

The reference has no published license. It is used as a factual reference only. No code is copied. The reader is an independent implementation from the layouts above.

Repository (line numbers checked in this pass):

- `src/Panopticon.Simulation/Content/Importing/IModelImporter.cs:10`, `IAnimationImporter.cs:27`: importer seams.
- `src/Panopticon.Simulation/Content/Importing/ExternalFormatFactory.cs:45`, `:60`: factory methods (GLTF-specific arguments).
- `src/Panopticon.Simulation/Content/Importing/ExternalAssetInspection.cs:15`: `GltfFormatId = "GLTF"`.
- `src/Panopticon.Simulation/Content/Importing/AssetImportContext.cs:16`: import context holds `FileSystem`.
- `src/Panopticon.Simulation/Content/Importing/ImportedVertex.cs:44`: vertex constructor with bone indices and weights.
- `src/Panopticon.Simulation/Content/Importing/ImportedMesh.cs:20`, `:30`: `ushort` indices and `HasHouseColor`.
- `src/Panopticon.Simulation/Content/Importing/ImportedPbrMetallicRoughness.cs:9`, `:21`, `:51`: `ImportedAlphaMode`, payload, constructor.
- `src/Panopticon.Simulation/Content/Importing/ImportedMaterial.cs:121`: `CreatePbrMetallicRoughness`.
- `src/Panopticon.Simulation/Content/Importing/ImportedTextureBinding.cs:8`, `:30`: texture roles and binding constructor.
- `src/Panopticon.Simulation/Content/Importing/ImportedImageSource.cs:48`: `CreateVirtualPath`, rejects backslashes.
- `src/Panopticon.Simulation/Content/Importing/ImportedBone.cs:38`-`:58`: bone constructors, bind scale, bind local matrix, inverse bind comment.
- `src/Panopticon.Simulation/Content/Loaders/ImportedImageDecoder.cs:91`-`:99`: TGA route through `TgaFile`.
- `src/Panopticon.Simulation/Data/Tga/TgaFile.cs:19`, `:155`: TGA reader and RGBA conversion, alpha preserved by default.
- `src/Panopticon.Simulation/Data/InstallationLocator.cs:70`: `<IDENTIFIER>_PATH`.
- `src/Panopticon.IO/DiskFileSystem.cs:39`-`:76`: exact lookup, then segment-wise case-insensitive fallback.
- `src/Panopticon.Tools.TestHarness/BuiltInScenario.cs:19`: proof scenario precedent. `StandaloneModelCapture.cs:44`: capture precedent.
- `test/Panopticon.Simulation.Tests/Content/Importing/Ee2NifImportTests.cs`: interactive install test precedent.

Install-derived values are labelled in sections 2 to 4. No game payload, texture, or model is quoted or committed. Probe scripts are in `/tmp/opencode/c14/probes/`.
