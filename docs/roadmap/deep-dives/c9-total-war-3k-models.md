# Deep Dive: Total War: THREE KINGDOMS models (C9a, C9b, C9c, C9d)

> Expands phases C9a through C9d of [Track C: External Models & Animations](../track-c-external-assets.md).
>
> Audience: human design for reading Total War: THREE KINGDOMS packs and importing composite
> soldier models, skeletons, and battle animations through the C1-C3 contracts.

Purpose: add a fourth external format family whose units are many-soldier, composite-mesh
formations, the closest commercial reference for [Track M](../track-m-mass-battle.md) mass battles.
Rendering thousands of soldiers (merged variants, imposters, instanced skinning) is
[B5](../track-b-scale.md) scope; C9 only imports what B5 would consume.

Facts below were measured on 2026-10-14 against an operator-supplied install with temporary Python
parsers outside the repository.

---

## 1. Scope

C9a supports:

- `PFH5` packs under `data/`, release type `0x1`, boot type `0x40` (per-entry timestamp), and
  shader type `0x41`;
- uncompressed entries only, exposed as a read-only, case-insensitive `FileSystem` across packs;
- `database.pack` DB tables for the unit-binding subset in section 6, with schemas ported from the
  RPFM `schema_3k.ron` subset.

C9b supports:

- `RMV2` version 7 and 8 static parts: LOD headers, mesh headers, vertex formats 0, 3, and 4;
- `.wsmodel` XML wrappers and `.xml.material` files mapped onto C3 metallic-roughness:
  `base_colour`, `normal`, `material_map`, and `mask`;
- DX10 and legacy DDS textures in BC1, BC3, BC3 sRGB, and BC7.

C9c supports:

- skeleton `.anim` files (`male01`, `horse01_3k`) as runtime bone hierarchies, with frame 0 as the bind pose;
- version 7 clips (any finite positive fps; the census holds 10, 20, 30, and 60 fps clips) with static and animated track remaps, float3 translations, and int16x4 quaternions, emitted as C1 translation and rotation channels bound to exact bone names (no scale channels);
- animation table and fragment readers (JSON `.txt` under `animations/database/battle/`), and a slot resolver that maps slots such as `CHARGE` to clip variants. The clip importer does not call the resolver at this commit.

C9d supports:

- `.variantmeshdefinition` composition: slots, `VARIANT_MESH_REFERENCE` includes, and
  `attach_point` weapons on `weapon_1`-`weapon_6`, with a seeded per-soldier variant pick;
- the unit-binding chain `main_units` to `unit_variants` to `variants` to `mens` and
  `battle_animations_table`;
- cavalry as a rider and mount pair with separate skeletons and synchronized clips.

C9 rejects or defers:

- compressed or encrypted pack entries (none observed): explicit failure with pack and path;
- clip versions other than 7, `.anm.meta` events, faction tint LUT tables, dismemberment `stump_*`
  slots, and hero equipment from `ceos_to_equipment_variants`;
- imposters (`low_poly_filename`), merged-variant baking, and LOD selection policy: B5.

## 2. Packs

Header: `PFH5` (`50 46 48 35`), then type and flags, pack-reference count and size, file count,
index size, and timestamp. Each index entry is u32 size, an optional u32 timestamp (flag `0x40`),
a u8 compression flag, and a NUL-terminated backslash path. Data follows the index back to back.
No pack sets the encrypted-index or encrypted-data flags (`0x80`, `0x10`), and every parsed entry
has compression flag 0.

| Pack | Files | Content |
|---|---|---|
| `data.pack` (6.15 GB) | 44,200 | 4,351 `.anim` under `animations\`, tables, fragments, 2 skeletons |
| `fast.pack` | 9,749 | 2,131 RMV2, 1,283 `.wsmodel`, 221 VMDs, 7 skeletons |
| `variants.pack` | 16,357 | 1,244 RMV2, 2,530 `.wsmodel`, 4,570 `.material`, 1,266 VMDs |
| `variants_dds.pack` (4.4 GB) | 5,473 | DDS for variant meshes |
| `models.pack`, `models2.pack` | 2,912, 7,027 | buildings and props |
| `database.pack` | 1,503 | `db\<table>_tables\data__` |

## 3. RMV2 models

- Header: `RMV2`, version, LOD count (0-6, usually 4), and a 128-byte skeleton name (empty for
  static props).
- LOD header (28 bytes in versions 7 and 8): mesh count, vertex and index data sizes, offset,
  visibility distance, authored LOD index, quality level. A nonzero high half of the LOD count
  field occurs in 314 vegetation files and is rejected.
- Mesh header: material type 65 (`weighted`) or 68 (`default`), counts, bounds, shader name,
  vertex format at `+0x50`, texture directory, attachment points, bone count, and pivot as f32x3
  at mesh header `+0x274` (byte 628).

| Vertex format | Version 7 stride | Version 8 stride | Influences | Use |
|---|---:|---:|---:|---|
| 0 | 32 B | 32 B | 0 | static |
| 3 | 28 B | 32 B | 2 | weighted |
| 4 | 32 B | 36 B | 4 | most character parts |

Positions are half4 xyz, scaled by w when w is nonzero, then offset by the mesh pivot. Normal,
tangent, and bitangent bytes are ordered z,y,x in format 0 and x,y,z in formats 3 and 4. Weighted
formats store bitangent before tangent. Source space is left-handed, +Y up, +Z forward, in metres.
Four influences fit the C4d runtime limit.

Skin storage (measured): format 3 stores two u8 bone indices and one effective weight, with the
second weight equal to its complement. Format 4 stores four u8 indices and four u8 weights,
normalized by their measured sums of 252 to 255. In version 8 the trailing `uk_1` field is not
skin data.

## 4. Materials and textures

Materials name a shader (for example `weighted2_character.xml.shader`) and the texture slots
`s_xml_base_colour`, `s_xml_normal`, `s_xml_surface_map` (`*_material_map.dds`), `s_xml_mask`,
dirt, and dither. `dirt_metalness` and `dirt_roughness` parameters confirm a metal/rough model.

| Map | Encoding |
|---|---|
| base colour | DX10 BC1 sRGB (DXGI 72) |
| normal | DXT5, X in alpha, Y in green, R = 255 |
| material map | BC3 (77) or BC7 (98); R = metalness, G = roughness, B = 0, A unidentified and not bound |
| mask | BC3 sRGB (78) |

The mask is recorded but not applied. Alpha-test cutoff 0.5 for shaders whose file name contains
`_alpha` is an assumption. `.xml.matgroup` wrappers are read in C9d (section 7a); DXGI 75
(BC2 sRGB) base-colour textures are not decoded.

## 5. Skeletons and animation

Skeletons: `male01.anim` (121 bones, 8330 bytes) and `horse01_3k.anim` (54 bones, 3596 bytes) are
version 7 files at 20 fps in `fast.pack`. Each holds two identical bind frames at 0.1 s. Male01
bones are (name, parent) pairs from `animroot` and `root` through `weapon_1` to `weapon_6` and the
spine. Skeletons ship with `.bone_inv_trans_mats`, which C9c does not read (see inverse binds below).

Version 7 layout (measured, all fields little-endian):

1. u32 version, u32 kind, f32 frames per second, u16-length-prefixed printable ASCII skeleton name, u32 extra-name count with its u16-length-prefixed names, f32 duration.
2. u32 bone count, then per bone a u16-length-prefixed name and an i32 parent index.
3. One i32 translation remap per bone, then one i32 rotation remap per bone.
4. u32 static translation count, u32 static rotation count, the static float3 translation block, then the static int16x4 rotation block.
5. u32 animated translation count, u32 animated rotation count, u32 frame count.
6. Frame-major animated data: for each frame, the animated translation tracks, then the animated rotation tracks.

Remaps: `-1` is absent; `0` to `9999` is an animated track index; `10000` and above is a static
index equal to the value minus 10000. Static values are clip-local, not bind pose. Exact end of
file is required; trailing bytes fail.

Import (`ThreeKingdomsAnimationImporter`, format id `ANIM_3K`): the clip header names its skeleton. The reference skeleton is `animations/skeletons/<name>.anim`, or the name itself when it ends in `.anim`, and its frame 0 is the bind. The clip's bone count, names, and parents must equal the reference's exactly; the first mismatch throws with the clip path. The clip's own frame 0 is never used as a bind. Each bone with a translation or rotation track emits channels bound to its exact name. Values are offsets: per frame, offset = clip local * inverse(bind local), with an absent component taken from the bind. Static tracks emit one key at time zero, and animated tracks emit one key per frame at frame / fps. Rotations are flipped into the hemisphere of the previous frame. Scale channels are not emitted. A blank name, a name without `.anim`, or a missing clip returns null. A zero-bone clip returns an empty animation with the clip duration and loads no skeleton. A missing reference skeleton throws.

Census of 4677 `.anim` files in the installed packs: 4663 are version 7 and parse to exact EOF;
14 are version 5 and are rejected. Version 7 fps counts: 10 fps 84, 20 fps 3579, 30 fps 352,
60 fps 648. This census replaces the earlier 597-file sample.

Proof battle clip `inf_1h095dun_default_01.anim`: 24390 bytes, 121 bones, 20 fps, 31 frames, 1.5 s,
exact EOF.

Rotations are plain signed int16 x, y, z, w scaled by 1/32767 and normalized when accessed. This
is not an inverse. A referenced all-zero quaternion fails with clip, bone, and frame context. An
unreferenced stored zero stays readable, which census parity needs. Duplicate bone names are
preserved by the format reader and rejected only when a named C1 skeleton is built.

Inverse binds are recomputed from skeleton frame 0. A read-only oracle comparison against the
shipped inverse-bind matrices measured maximum errors of 1.64e-4 for male01 and 1.25e-4 for
horse01_3k. Product code does not read those matrices.

Axis conversion is the C9b mapping M(x,y,z) = (z,-x,y). Rotation converts as
qEngine = (-q.Z, q.X, -q.Y, q.W), with no inverse and no negated translation. Bind locals are
row-vector rotation followed by translation; world transforms are local times parent world.

Timing: normal clips satisfy final key time (frameCount-1)/fps equal to duration. Skeletons and
`male01_bindpose_02` are measured exceptions. Idle proof first and final poses are near-closed,
not byte-identical. `charge_03` translates its animroot 3.51853 m along source +Z, so it is not a
stationary closed loop.

Animation tables are JSON version 2 and fragments are JSON version 1, both UTF-8 without a BOM; a BOM or invalid UTF-8 throws. Compiled `.bin` forms are not read. A table holds ordered Fragment and Table references and carries `Export`, which expansion ignores (Export=false entries are expanded). A fragment maps each slot to clip variants, keyed `#N`, each with an animation path and two metadata strings, and carries slot-level `Config` fields, including `SelectionWeight`, `BlendInTime`, `Disable`, and `Ignore`.

Slot resolution (`ThreeKingdomsAnimationResolver`, not called by the clip importer): table references expand recursively in document order, and cycles or missing tables or fragments throw. A later fragment that defines a slot replaces the whole earlier definition, and the last defining fragment wins (inferred). The winner is unavailable when it is disabled, has no variants, or has a `SelectionWeight` of zero or less. The result carries a stable reason, and there is no fallback to an earlier definition. Gating by a positive `SelectionWeight` is inferred. `SelectionWeight` is slot-level, and no per-variant weights exist. `PickVariant` draws uniformly from the winner's variants (inferred), using `Shogun2UnitVariantResolver.SelectionHash` with the seed, unit key, role `anim:<slot>`, and soldier index. `Ignore` is exposed on the config and does not suppress the slot; its engine semantics are unknown. Missing metadata is not a missing clip: only each variant's animation file is checked.

Proof clip paths: horse01_3k `hr1_1h095_attack_02` is
`animations/battle/mount/horse01/hr01_1h095/attack/hr1_1h095_attack_02.anim`. The same-named path
under `character/male01/rider` is a male01 rider clip, not the mount proof. Infantry proof idle,
attack, and `charge_03` resolve through `infantry_2h250` fragments; `charge_03` is CHARGE entry 3.

Animated proof (C9c, run 20261226T124658): the `ThreeKingdomsAnimatedProof` stage plays the installed male01 partial body (`unit_medium_iron_partial_1_2.wsmodel`) and the horse body (`horse_body_bay_dark_socks_01.wsmodel`) through `ThreeKingdomsModelImporter` and `ImportedModelMaterializer`. The clips are the infantry idle `inf_2h250_idle_active_01`, the infantry attack `inf_2h250_atk_stb_high_03`, and the horse attack `hr1_1h095_attack_02`, imported by `ThreeKingdomsAnimationImporter` and played through `ModelInstance.CreateAnimationInstance` (C2). The run writes seven GIFs at 20 fps: male idle from the side and front (49 frames), male attack from the side and front (41 frames), a male attack with a Generals Ranger scale comparison (41 frames), and horse attack from the side and front (25 frames). Visual review accepted all seven GIFs. The review covered the imported partial bodies only. No weapon, rider, C9d composition, or charge clip is included.

Determinism: two independent runs, 20261226T124327 and 20261226T124658, each rendered 271 frames. Across the two runs, 271 frame pairs are byte-identical. Within each run, every frame's second render matches its first, giving 542 within-run pairs. Repeat equality is a determinism check, not a visual check.

Body coverage: the male body is the two LOD 0 meshes of the source RMV2, a chest mesh and a tunic mesh, with 4359 vertices and 6639 triangles in total. The importer carries every source vertex and index into the imported mesh. Positions are converted by the axis mapping, triangle winding is reversed, and index values are otherwise unchanged. Replaying that conversion reproduces every position and index with zero mismatches. No importable mesh is skipped and no mesh is empty. The rendered male body shows no head, hands, or feet. The chest mesh does reference hand bones (320 weighted vertex slots on `hand_left` and `hand_right`), so missing hand geometry is not explained by missing bone weights. The head and foot bones carry no weights in either mesh. The horse body is a single LOD 0 mesh of 2234 vertices and 3766 triangles, imported under the same rules.

Playback: every GIF is one-shot. The horse attack differs between frame 0 and frame 24 on 44 of its 54 bones, and the animroot translation moves from (0, 0, 0) to (0, 0, 0.3788) in source space, so the clip is not a closed loop. The male first and last frames are not verified to match either, so no GIF loops. No keys or root motion are altered.

Scale and placement: the Ranger comparison keeps the projected male body at least 38.4 px from the Ranger in all 41 frames, against a 16 px threshold. The gap is a layout choice, and neither scale nor orientation changes. Side and front are camera positions relative to model axes. The model facing is not verified. Grounding places the minimum Z of the imported bounds on the ground plane, and no foot contact is claimed. The scale is the static proof calibration.

## 6. Unit binding

The installed `database.pack` tables decoded completely with these schema versions and row counts:

| Table path | Version | Rows |
|---|---:|---:|
| `db\main_units_tables\data__` | 42 | 489 |
| `db\unit_variants_tables\data__` | 11 | 789 |
| `db\variants_tables\data__` | 6 | 2,050 |
| `db\mens_tables\data__` | 1 | 752 |
| `db\composed_entities_tables\data__` | 5 | 771 |

The schema subset is adapted from RPFM `schema_3k.ron`, pinned at commit
`342e5aba0b09c0175b0c7c54ae302df97d7a86bf`; the full MIT notice is in
[`RPFM-NOTICE.md`](../../../src/Panopticon.FileFormats.Pack/RPFM-NOTICE.md).

The unit-name join `main_units.unit == unit_variants.name` is empirical and is not a declared
foreign key. The observed proof chain continues through
`unit_variants.composed_entity -> composed_entities.key`,
`composed_entities.man -> mens.key`, and `mens.animation` to an animation-table name.
`unit_variants.man_variant` and a non-null `mount_variant` resolve through
`variants.variant_name`; `variants.variant_filename` supplies the variant-mesh definition name.

The `main_units.land_unit` reference is present, but `land_units` stats are not implemented.
`battle_skeletons` joins are not implemented. Hero equipment joins remain deferred.

## 7. Proof units

The installed `3k_main_unit_wood_spear_warriors` proof resolves `unit_variants.man_variant`
`3k_main_unit_wood_spear_warriors` to variant filename `unit_wood_spear_warriors`, found at
`variantmeshes\variantmeshdefinitions\unit_wood_spear_warriors.variantmeshdefinition`.
`composed_entities.man` resolves to the same-named `mens.key`; `mens.animation` is
`cavalry_2h250`.

The file `animations\database\battle\tables\cavalry_2h250.txt` exists and parses as UTF-8 JSON
without a byte-order mark, format version 2. Its `Properties` contain `SkeletonName` `male01`,
`MountTableName` `horse_2h250`, `UnMountTableName` `infantry_2h250`, and `TableName`
`cavalry_2h250`. `InstalledWoodSpearProofChainResolvesAnimationTable` checks these values and the table path. This verifies the data binding only, not playback or rendering. Clip binding to a bone hierarchy is tested separately by `ThreeKingdomsAnimationBindingInstalledTests`, which samples on the CPU. The animated capture of the infantry and horse clips is described in section 5.

The following proof-unit table retains future track requirements. Skeleton and clip references do
not indicate that those assets currently load, bind, play, or render.

| Unit | Mesh | Skeleton | Clips |
|---|---|---|---|
| `3k_main_unit_wood_spear_warriors` | `variantmeshdefinitions\unit_wood_spear_warriors.variantmeshdefinition`, part `components\helmets\hat_felt\hat_felt_02` | `animations\skeletons\male01.anim` | `inf_2h250_idle_active_01`, `inf_2h250_atk_stb_high_03`, `inf_2h250_charge_03` |
| `3k_main_unit_fire_mounted_lancer_militia` (C9d cavalry proof) | rider `variantmeshdefinitions\unit_fire_mounted_lancer_militia.variantmeshdefinition`; mount `set_unit_mount\set_mount_horse_unit_mixed_no_white.variantmeshdefinition` (composes 2 hair sub-objects) | `male01.anim` (rider) and `horse01_3k.anim` (mount) | rider `RIDER_CHARGE` resolves to `cav_2h250_charge_01.anim`; mount `CHARGE` resolves to `hr1_base_charge_01.anim` |
| `hero_earth_liu_bei` | deferred hero proof | `male01.anim` | `cavalry_1h095_hero` table |

The cavalry unit is chosen by the rule in section 7a. Its `man_variant` row is `3k_main_unit_fire_mounted_lancer_militia`, read from the installed tables.

## 7a. C9d as built

Code: `ThreeKingdomsVariantMeshDefinitionFile` and `ThreeKingdomsMaterialGroupFile` in
`Panopticon.FileFormats.Pack`; `ThreeKingdomsVariantSelector`, `ThreeKingdomsVariantComposer`, and
`ThreeKingdomsModelImporter` in `Panopticon.Simulation`; `ThreeKingdomsSquadProof` and
`ThreeKingdomsCavalryProof` in the TestHarness.

### Variant mesh definitions

The reader parses `.variantmeshdefinition` XML into slots, choices, and `VARIANT_MESH_REFERENCE`
entries. The installed census is 1,487 definitions under `variantmeshes`. Mask attributes are
recorded and not interpreted. Unrecognized attributes and `META_DATA` produce diagnostics.

### Selection

`ThreeKingdomsVariantSelector.Select(fileSystem, rootDefinition, unitKey, seed, soldierIndex)` is a
pure function of its arguments. Each slot draws from its own generator, seeded by
`Shogun2UnitVariantResolver.SelectionHash` over the seed, unit key, slot identity, and soldier index.
The choice is uniform over the slot's entries. Uniform choice is inferred: the data has no weight
attribute. A missing selected model or reference, a reference cycle, or malformed structure throws
`InvalidDataException` naming the source file and slot. Uninterpreted attributes are diagnosed, not
thrown.

### Composer and attachment

`ThreeKingdomsVariantComposer.Compose` imports each selected part through `ThreeKingdomsModelImporter`
and assembles one `ImportedModel`. Skinned parts share one skeleton. Each later skinned part must
match its bone names and parent indices. A rigid part with an attach point binds to the bone of that
name. The spear binds to `weapon_1` by name, never by index or position. A rigid part without an attach
point stays at its authored coordinates on bone 0, and that placement is diagnosed as unverified. A
skinned part with an attach point fails. A part whose meshes were all omitted composes with an empty
sub-object list, and the composition still succeeds (synthetic test).

### Matgroup wrappers

`.xml.matgroup` files (root `groups`) are read by `ThreeKingdomsMaterialGroupFile`. Each group keeps its
flags, mask, and target path in file order. The selection rule is inferred from flag names, not from
game code. For each mesh, the bone-count flag must match the vertex format: `four_bones` for format 4,
`two_bones` for format 3, and no bone flag for format 0. Groups carrying `dead` are excluded. Exactly one
distinct target must remain, and it must be mounted. The mask list is not used.

A mesh whose outcome is not a selected target is omitted, and no other group's target is substituted.
Diagnostics: `matgroup_file_missing`, `matgroup_no_candidate`, `matgroup_ambiguous`, and
`matgroup_target_missing`. Animated matgroups, for example `horse_hair_base_animated_alpha_on.xml.matgroup`,
go through the same rule. The importer does not select a shader variant, so animated-rotation behaviour
is not reproduced.

Measured by the installed tests (run date 2026-12-26):

| Scope | Files | Groups | Resolved | Missing |
|---|---:|---:|---:|---:|
| Matgroups whose file name contains `hair`, under the horse tree | 38 | 124 | 92 | 32 |
| Matgroups referenced by the six `horse_hair_alpha_*.wsmodel` files | 18 | 60 | 60 | 0 |
| All matgroups under the horse tree | 74 | 268 | 164 | 104 |

Sampled missing targets in the all-horse scope are `_d2` (dlc02) names. The 32 missing hair targets were
not inspected. The proof horse's mane resolves through `horse_hair_alpha_black_01.wsmodel`, LOD 0 part 0,
to `horse_hair_alpha_black_01_alpha_on.xml.matgroup`. The `four_bones` group is selected.

### Idle slot

The squad proof picks its idle slot by this order: exact `IDLE`, then `STAND_IDLE_1` (inferred
default-stance clip), then the first ordinal candidate. The clip variant is chosen by the seeded
`PickVariant`. Run 20261226T155513355 selected `STAND_IDLE_1` (fragment `inf_2h250_default`). CHARGE
uses the exact `CHARGE` slot. Squad checks: the CHARGE spear tip must not point backward (+X). The idle
tip must lie above the butt, and the idle shaft must not pass below the lower sole bound. Hand-to-shaft
tolerance is 0.12 m. These checks produced no failures in run 20261226T155513355.

### Cavalry pair

Unit choice: `unit_variants` rows whose name starts with `3k_main_`, contains `lancer`, carry no faction,
have a non-null `mount_variant`, have no standard_bearer, captain, officer, or veteran suffix, and whose
mens animation is `cavalry_2h250`. Exactly one row passes, and the installed test
`ThreeKingdomsCavalryUnitSelectionInstalledTests` pins it. The row is `3k_main_unit_fire_mounted_lancer_militia`,
with `man_variant` `3k_main_unit_fire_mounted_lancer_militia` (variant `unit_fire_mounted_lancer_militia`),
`mount_variant` `3k_main_unit_set_mount_horse_unit_mixed_no_white`, and animation table `cavalry_2h250`
with mount table `horse_2h250`. The unit is resolved through `ThreeKingdomsUnitResolver`.

Both models compose through `ThreeKingdomsVariantComposer` with seed 1 and soldier index 0. Clips resolve
through the slot resolver: rider `RIDER_CHARGE` gives `cav_2h250_charge_01.anim` (0.8000 s, 380 channels),
and horse `CHARGE` gives `hr1_base_charge_01.anim` (0.8000 s, 216 channels). Keys and root motion are
not edited.

Placement: both model origins sit at the world origin with no offset. The scale is 2.474. That value is a
chosen calibration: the Ranger's visible height over a 1.8 m reference human. The independent evidence for
the human height is the 1.81 m source height.

Clock: each sampled instance is stepped by `AnimationInstance.Update` deltas that sum to the frame time
(8 equal steps). The instance's own current time is private, so the measured quantity is the total each
instance was stepped by. Both totals must be equal and within 1 ms of the frame time, checked every frame
in both render passes.

Regression guard, not a seating proof. Seating is judged visually. The envelope is the earlier independent
alignment measurement of rider root minus horse `spine_0` (source m), each axis widened by 0.02 m. Run
20261226T155513355 measured:

| Quantity | Measured | Bound | Result |
|---|---|---|---|
| X range (min frame 5, max frame 14) | 0.3014 to 0.3201 | 0.281 to 0.340 | inside |
| Y range (min frame 4, max frame 11) | -0.0564 to 0.0137 | -0.076 to 0.034 | inside |
| Z range (min frame 10, max frame 2) | 0.2268 to 0.3631 | 0.207 to 0.383 | inside |
| End-to-start drift norm | 0.000678 m | 0.001 m | within |
| Parentless root bone (`animroot` in both skeletons), first to last frame displacement difference, rider minus horse | 0.000107 m | 0.001 m | within |

The root displacement uses the first parentless bone of each skeleton, `animroot`, not the pelvis-level
`root` bone, which bobs. The envelope and drift use `root` (rider) and `spine_0` (horse). The bound is a
regression guard fitted to measured data, not a seating proof.

Run 20261226T155737244 repeated the proof with byte-identical outputs (all 10 top-level outputs and 188
frame PNGs; both runs exit 0).

Each C9d capture sets a near plane just in front of the posed geometry (long lens, camera 91 to 655 units
away), capped below the 365.76 unit shadow distance, and asserts the near plane is in front of all geometry
and the estimated depth step at the far side is at most 0.001 source m. The earlier default near plane caused
skin patches and broken legs in renders; the general lesson is in
[screenshots.md](../../screenshots.md#recipe-3d-scene-screenshots-headless-reliable).

The final independent review (run 20261226T155737244; the reviewer had no implementation context and no
expected answer) judged seating frame by frame at the pelvis-offset extremes:

- Side view frames 2 (Z max), 4 (Y min), 10 (Z min), and 11 (Y max): no visible saddle gap, no clear
  clipping, no obvious displacement.
- Front view frames 2 and 4: seat and pelvis hidden by the horse's head and neck, boots visible, rider
  centred. Frames 10 and 11: no clear gap with the seat partly hidden, no obvious clipping, slight lean but
  not a slide.
- Rear three-quarter stills, frames 2 and 10: no visible saddle gap, near leg and boot intact, far side
  hidden.
- All 17 frames of the side and front clips: the rider bobs with the stride with no visible float, sink, or
  slide.
- Not judged: hoof contact (no ground line).
- The reviewer failed the side and front frames on hand-to-rein contact only, not rider placement (see known
  limitations).
- Infantry: scale capture passed (heights within about 2 to 3 percent as posed, both on the ground line),
  soldier stills, squad idle, and squad charge passed; squad strides and head turns are nearly synchronized.

### Known limitations

Stated, not fixed: the rider's left hand is an empty fist and does not hold the reins, and the reins are
static and hang loose. The mane looks flat and jagged, the forelock reads as a solid clump, and the tail end
breaks into dots (stippled edges; no opaque rectangular cards seen).

Searched for a saddle or attach point. None found in the fields checked:

- Horse skeleton `horse01_3k`, 54 bones, read from `horse_body_bay_dark_socks_01.wsmodel`: `animroot`, `root`,
  `leg_left_0..2`, `leg_right_0..2`, `spine_0..2`, `clav_left`, `clav_right`, `foot_left`, `foot_right`,
  `neck_0..4`, `upperarm_left`, `upperarm_right`, `lowerarm_left`, `lowerarm_right`, `hand_left`, `hand_right`,
  `finger_middle_left_0..1`, `finger_middle_right_0..1`, `head`, `tail_0..5`, `ear_left_0`, `ear_right_0`,
  `eyelid_left_0`, `eyelid_right_0`, `jaw_0`, `barding_back_left_0..1`, `barding_back_right_0..1`,
  `chest_left_0`, `chest_right_0`, `barding_front_left_0..1`, `barding_front_right_0..1`. No name contains
  saddle, seat, rider, or attach.
- Horse variant definitions naming `horse_hair` or `dark_socks`: slot names `hair`, `saddle`, `bridle`,
  `body`, `armour`, and `audio_data`, plus `stump_*` slots. No `attach_point` attribute appears in them.
- `database.pack` columns checked by name: `main_units.mount`, `unit_variants.mount_variant` (value read for
  the proof row), `variants.mount_scale`, `variants.scale`, and `variants.scale_variation` (values read for
  the proof rows and not applied, see below), `composed_entities.mount`,
  `composed_entities.num_mounts`, and `composed_entities.autonomous_rider_group`. The values of the other
  columns were not read.

Variant scale values (pinned by `ThreeKingdomsVariantScaleInstalledTests`): `3k_main_unit_fire_mounted_lancer_militia`
mount_scale 1, scale 1, scale_variation 0.075; `3k_main_unit_set_mount_horse_unit_mixed_no_white` 1, 1, 0;
`3k_main_unit_wood_spear_warriors` 1, 1, 0.075. mount_scale 1 has no effect for the proof rows, and
scale_variation is not applied; its application rule is not established.

The seat is therefore defined only by the two clips, and no saddle or attach geometry is placed by the
composer.

Proof command:

```sh
CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
THREE_KINGDOMS_PATH="/mnt/pit2/Network Storage/Transfer/Total War THREE KINGDOMS" \
dotnet run --project src/Panopticon.Tools.TestHarness --no-build -- \
  --headless --built-in-scenario ThreeKingdomsSquadProof
```

Exit codes: 0 pass, 5 a check failed, 6 a determinism mismatch. Outputs go to `/mnt/pit2/Network Storage/temp/`
with the prefix `tw3k-c9d-` and a run stamp. Squad captures: `squad-idle-front34` and `squad-charge-front34` GIFs,
and `scale-ranger-side`, `soldier-front`, and `soldier-side` stills. Cavalry captures: `cavalry-charge-side` and
`cavalry-charge-front` GIFs (17 frames at 20 fps), a `cavalry-still-side` PNG at mid-clip, and
`cavalry-seat-rear34-frame02` and `cavalry-seat-rear34-frame10` stills at orbit -135 degrees. Per-frame PNGs and
`validation_guide.md` go under `frames/tw3k-c9d-run-<stamp>/`.

## 8. References

- RPFM (github.com/Frodo45127/rpfm, MIT): packs, DB schemas, animation tables and fragments. The
  `schema_3k.ron` subset may be ported with credit.
- AssetEditor (github.com/donkeyProgramming/TheAssetEditor): RMV2 v6-8 and animation readers. No
  license is published, so it is a factual reference only and no code is copied.
- No Total War asset is committed.

## 9. Phase split

| Phase | Deliverable | Proof |
|---|---|---|
| C9a | `PackFileSystem` over `PFH5`, DB reader for the section 6 tables | All packs enumerate with section 2 counts; proof unit rows resolve |
| C9b | RMV2 static parts, `.wsmodel`, materials on C3 PBR | `hat_felt_02` and the horse body render textured beside a Generals Ranger |
| C9c | Skeleton import, version 7 clips, tables and fragments | Spearman and horse clips bind with no missing targets and capture deterministically |
| C9d | Variant composer, unit-binding chain, rider and mount pairing | A seeded spearman squad and one cavalry rider render with distinct variants and play `CHARGE` |

The pack project is shared with [C12a](c12-total-war-shogun2-models.md#9-phase-split), which adds the
SHOGUN 2 `PFHs` header variant.

## 10. Risks

- Composite soldiers: a soldier is about ten parts, so per-soldier assembly cost must stay out of
  the per-frame path; C9d composes once per seed and hands B5 a merged result.
- Rider and mount clips must stay in sync; C9d drives both from one clip clock.
- Faction tint semantics behind `s_xml_mask` are unconfirmed and render untinted until settled.

## 11. Architecture diagrams

Every type shown has source at this commit. The C9d types in the class diagram and the composition sequence diagram are the ones built in C9d. The cavalry proof harness is not shown.

Class diagram:

```mermaid
classDiagram
  class FileSystem {
    GetFile(path) FileSystemEntry
  }
  class PackFileSystem {
    PackFileSystem(dataDirectory)
    GetFile(path) FileSystemEntry
  }
  class PackFile {
    Read(stream, path) PackFile$
    Entries
  }
  class DbTable {
    Read(stream, path, schema) DbTable$
    Rows
  }
  class ThreeKingdomsDbSchema {
    MainUnits
    UnitVariants
    Variants
    Mens
    ComposedEntities
    TryGet(tableName, out schema)$
  }
  class ThreeKingdomsUnitResolver {
    Load(fileSystem)$
    Resolve(unitKey, faction) ThreeKingdomsResolvedUnit
  }
  class IModelImporter {
    ImportModel(name, context)
    ImportSkeleton(name, context)
  }
  class ThreeKingdomsModelImporter {
    ImportModel(name, context)
    ImportSkeleton(name, context)
  }
  class ThreeKingdomsRmv2File {
    Read(stream, path) ThreeKingdomsRmv2File$
    Lods
  }
  class ThreeKingdomsMaterialConverter {
    Convert(name, shader, textures, fileSystem, diagnostics, modelPath) ImportedMaterial$
    EmbeddedTextures(mesh)$
  }
  class ImportedModel
  class ImportedModelMaterializer {
    MaterializeModel(importedModel, context)$
  }
  class IAnimationImporter {
    Id
    ImportAnimation(name, context)
  }
  class ThreeKingdomsAnimationImporter {
    Id
    ImportAnimation(name, context)
  }
  class ThreeKingdomsSkeletonImporter {
    SkeletonPath(skeletonName)$
    TryImport(name, context)$
    CreateSkeleton(name, clip)$
  }
  class ThreeKingdomsAnimFile {
    Read(stream, path) ThreeKingdomsAnimFile$
    BoneNames
    TranslationRemaps
    RotationRemaps
    TryGetTranslation(bone, frame, out translation)
    TryGetRotation(bone, frame, out rotation)
  }
  class ThreeKingdomsAnimationTable {
    Read(stream, path) ThreeKingdomsAnimationTable$
    Entries
  }
  class ThreeKingdomsAnimationFragment {
    Read(stream, path) ThreeKingdomsAnimationFragment$
    Slots
  }
  class ThreeKingdomsAnimationResolver {
    LoadTable(tableName)
    LoadFragment(fragmentName)
    ExpandChain(tableName)
    ResolveSlot(tableName, slot)
    PickVariant(slot, seed, unitKey, soldierIndex)$
  }
  class ImportedAnimationMaterializer {
    Materialize(imported)$
  }
  class ModelAnimation {
    Bind(hierarchy) BoundModelAnimation
  }

  class ThreeKingdomsVariantMeshDefinitionFile {
    Read(stream, path) ThreeKingdomsVariantMeshDefinitionFile$
    Nodes
  }
  class ThreeKingdomsVariantSelector {
    Select(fileSystem, rootDefinition, unitKey, seed, soldierIndex) Selection$
  }
  class ThreeKingdomsVariantComposer {
    Compose(context, rootDefinition, unitKey, seed, soldierIndex, diagnostics) ThreeKingdomsComposedVariant$
    Assemble(name, selectorDiagnostics, parts, featureGates)$
  }
  class ThreeKingdomsMaterialGroupFile {
    Read(stream, path) ThreeKingdomsMaterialGroupFile$
    Groups
    Select(boneFlag, targetExists) ThreeKingdomsMaterialGroupChoice
  }

  FileSystem <|-- PackFileSystem
  PackFileSystem --> PackFile : one per pack
  ThreeKingdomsUnitResolver --> FileSystem
  ThreeKingdomsUnitResolver --> DbTable : five tables
  ThreeKingdomsUnitResolver ..> ThreeKingdomsDbSchema : schema per table

  IModelImporter <|.. ThreeKingdomsModelImporter
  ThreeKingdomsModelImporter --> ThreeKingdomsRmv2File
  ThreeKingdomsModelImporter --> ThreeKingdomsMaterialConverter
  ThreeKingdomsModelImporter --> ThreeKingdomsSkeletonImporter : weighted meshes and ImportSkeleton
  ThreeKingdomsModelImporter ..> ImportedModel
  ImportedModelMaterializer ..> ImportedModel

  IAnimationImporter <|.. ThreeKingdomsAnimationImporter
  ThreeKingdomsAnimationImporter --> ThreeKingdomsAnimFile
  ThreeKingdomsAnimationImporter --> ThreeKingdomsSkeletonImporter : reference skeleton
  ThreeKingdomsSkeletonImporter ..> ThreeKingdomsAnimFile
  ThreeKingdomsAnimationResolver --> ThreeKingdomsAnimationTable
  ThreeKingdomsAnimationResolver --> ThreeKingdomsAnimationFragment
  ThreeKingdomsAnimationResolver --> FileSystem
  ImportedAnimationMaterializer ..> ModelAnimation

  ThreeKingdomsVariantSelector --> ThreeKingdomsVariantMeshDefinitionFile
  ThreeKingdomsVariantSelector --> FileSystem
  ThreeKingdomsVariantComposer --> ThreeKingdomsVariantSelector
  ThreeKingdomsVariantComposer --> ThreeKingdomsModelImporter : imports each selected part
  ThreeKingdomsVariantComposer ..> ImportedModel
  ThreeKingdomsModelImporter --> ThreeKingdomsMaterialGroupFile : mesh with .xml.matgroup
```

Sequence diagram: C9d composition and matgroup selection:

```mermaid
sequenceDiagram
  participant Caller
  participant VC as ThreeKingdomsVariantComposer
  participant VS as ThreeKingdomsVariantSelector
  participant FS as FileSystem
  participant VMD as ThreeKingdomsVariantMeshDefinitionFile
  participant MI as ThreeKingdomsModelImporter
  participant MG as ThreeKingdomsMaterialGroupFile

  Caller->>VC: Compose(context, rootDefinition, unitKey, seed, soldierIndex, diagnostics)
  VC->>VS: Select(fileSystem, rootDefinition, unitKey, seed, soldierIndex)
  loop each definition reached by recursive walk
    VS->>FS: GetFile(definition path)
    VS->>VMD: Read(stream, path)
    VMD-->>VS: slots, choices, references
    VS->>VS: uniform pick per slot, seeded by SelectionHash
  end
  VS-->>VC: Selection (parts, diagnostics)
  loop each selected part
    VC->>MI: ImportModel(model path, context)
    opt mesh material is a .xml.matgroup
      MI->>MG: Read(stream, path)
      MI->>MG: Select(boneFlag, targetExists)
      MG-->>MI: selected target or named outcome
    end
    MI-->>VC: ImportedModel
  end
  VC->>VC: Assemble: shared skeleton, rigid parts bound by bone name
  VC-->>Caller: ThreeKingdomsComposedVariant
```

Sequence diagram: C9a unit binding, C9b model and material flow, C9c clip import with its C2 bind, and the C9c slot resolver, which the clip importer does not call:

```mermaid
sequenceDiagram
  participant Caller
  participant FS as FileSystem
  participant DB as DbTable
  participant Res as ThreeKingdomsUnitResolver
  participant MI as ThreeKingdomsModelImporter
  participant RMV2 as ThreeKingdomsRmv2File
  participant MC as ThreeKingdomsMaterialConverter
  participant ANI as ThreeKingdomsAnimationImporter
  participant SI as ThreeKingdomsSkeletonImporter
  participant AFile as ThreeKingdomsAnimFile
  participant AR as ThreeKingdomsAnimationResolver
  participant AMat as ImportedAnimationMaterializer
  participant MA as ModelAnimation

  Note over Caller,Res: C9a unit binding
  Caller->>FS: new PackFileSystem(dataDirectory)
  Caller->>Res: Load(fileSystem)
  Res->>FS: GetFile(db table data path)
  Res->>DB: Read(stream, path, schema)
  DB-->>Res: rows
  Caller->>Res: Resolve(unitKey, faction)
  Res-->>Caller: ThreeKingdomsResolvedUnit

  Note over Caller,MC: C9b model and material flow
  Caller->>MI: ImportModel(name, context)
  MI->>FS: GetFile(model path)
  MI->>RMV2: Read(stream, path)
  MI->>MC: Convert(name, shader, textures, fileSystem, diagnostics, modelPath)
  MC-->>MI: ImportedMaterial
  MI-->>Caller: ImportedModel

  Note over Caller,MA: C9c clip import and C2 bind
  Caller->>ANI: ImportAnimation(name, context)
  ANI->>FS: GetFile(clip path)
  ANI->>AFile: Read(stream, path)
  ANI->>SI: TryImport(skeletonName, context)
  SI->>FS: GetFile(animations/skeletons/skeletonName.anim)
  SI->>AFile: Read(stream, skeleton path)
  SI->>SI: CreateSkeleton(name, clip) with frame 0 as bind
  SI-->>ANI: ImportedSkeleton
  ANI->>ANI: match bone count, names, and parents to skeleton
  ANI->>ANI: offsets per bone from clip local and inverse bind
  ANI-->>Caller: ImportedAnimation with exact-name bone targets
  Caller->>AMat: Materialize(imported)
  AMat-->>Caller: ModelAnimation
  Caller->>MA: Bind(ModelBoneHierarchy)
  MA-->>Caller: BoundModelAnimation

  Note over Caller,AR: C9c slot resolver, not called by the clip importer
  Caller->>AR: ResolveSlot(tableName, slot)
  AR->>AR: expand table chain and load fragments
  AR->>AR: last defining fragment wins, gated by Disable, variants, SelectionWeight
  AR-->>Caller: ThreeKingdomsAnimationSlotResult
  Caller->>AR: PickVariant(slot, seed, unitKey, soldierIndex)
  AR-->>Caller: ThreeKingdomsAnimationFragment.Variant
```
