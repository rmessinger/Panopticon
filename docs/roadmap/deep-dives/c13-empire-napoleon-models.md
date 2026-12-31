# Deep Dive: Empire: Total War and Napoleon: Total War models (C13a, C13b, C13c, C13d)

> Expands phases C13a, C13b, C13c, and C13d of [Track C: External Models & Animations](../track-c-external-assets.md).
>
> Audience: human + agent. Design for reading the Empire and Napoleon PFH0 packs, DB tables, unit bindings, and animation text through the C1-C3 contracts.

Purpose: add Empire: Total War and Napoleon: Total War as operator-supplied model sources. Both titles use PFH0 packs, Warscape DB tables, and text animation tables. This document owns the facts for both titles. The SHOGUN 2 pack and model layouts are owned by [C12](c12-total-war-shogun2-models.md).

Facts come from operator-supplied installs. No game payload is committed.

Evidence labels:

| Label | Meaning |
|---|---|
| Measured | Count or value produced by reading the operator install or the repository readers |
| Reference | Stated by the pinned RPFM schema commit, or by existing repository code that this design follows |
| Inferred | Conclusion from measured data. Not proven |
| Unknown | Not established. The design states its provisional behaviour where one exists |

---

## 1. Scope

C13a supports:

- installed game roots located through `EMPIRE_TOTAL_WAR_PATH` and `NAPOLEON_TOTAL_WAR_PATH`. Each title is testable alone;
- PFH0 pack enumeration with the precedence rule (sections 3 and 4);
- DB table reads for the unit-binding subset and the text grammar for animation tables and fragments (sections 5 and 6).

C13b supports `.rigid_model` meshes and their DDS materials through C1 and C3 (section 14, implemented under OP #1199). It also imports `.variant_weighted_mesh` soldier and mount meshes in bind pose, for both titles (section 15, implemented under OP #1202).

C13c supports Napoleon soldier composition from `.unit_variant` (VRNT version 0) and `.variant_part_mesh` (VMPF version 0). Implemented under [OP #1203](https://projects.reid-corp.com/work_packages/1203) on branch `track-c13-c-group-3-napoleon-composition`; ticket closure is pending. Details in section 16.

C13d supports frame-rate-first `.anim` clips of both titles as C1 animation channels, in offset form on a reference bind. Implemented under [OP #1201](https://projects.reid-corp.com/work_packages/1201); details in section 17.

The animated Empire and Napoleon infantry, each with its primary-weapon musket and its proof, are in sections 18 and 19 (OP #1204, OP #1205).

Artillery pieces are in section 22 ([OP #1322](https://projects.reid-corp.com/work_packages/1322)): the `.animatable_rigid_model` and `.rigid_model_animation` readers and importers, the gun_types unit chain, the FIRE, RETURN_TO_FIRING_POSITION, and destruction clips, and the artillery proofs.

Out of scope for this document: captures outside sections 18, 19, and 22. Format census entries are counted, not decoded, except the two artillery families in section 22. Each phase owns its decoder details.

---

## 2. Corpus

| Item | Empire | Napoleon | Label |
|---|---|---|---|
| Pack files (`data/*.pack`) | 32 | 11 | Measured |
| Pack format | PFH0 in all 32 | PFH0 in all 11 | Measured |
| Distinct paths after precedence | 80,177 | 86,977 | Measured |
| Duplicated paths | 2,804, none within one pack | 18, all shared by `local_en.pack` (type 1) and `local_en_patch.pack` (type 2) | Measured |

Row counts for the DB tables are in section 5.

---

## 3. PFH0 pack format

Header (24 bytes, no timestamp):

| Offset | Field | Size |
|---|---|---|
| 0 | Magic `PFH0` | 4 |
| 4 | Type, u32 LE | 4 |
| 8 | Dependency count, u32 | 4 |
| 12 | Dependency byte length, u32 | 4 |
| 16 | File count, u32 | 4 |
| 20 | Index byte length, u32 | 4 |

After the header, in order:

1. Dependency names, each NUL-terminated, occupying the dependency byte length.
2. Index, one entry per file: u32 size, then a NUL-terminated path with backslash separators. The index occupies the index byte length.
3. Payloads, sequential, unaligned, uncompressed.

Measured: 24 + dependency bytes + index bytes + sum of sizes equals the file length in all 43 packs.

Measured: type values 0, 1, 2, and 4 occur. Type values with other bits set are rejected.

Dependencies (Measured): Empire `patch2` names `patch.pack` (11 bytes). Empire `patch3` to `patch5` each name the prior pack (12 bytes). No other pack in either title names a dependency.

Path names (Measured): some paths are not valid UTF-8, for example in `voices.pack` and `sound.pack`. Names decode as UTF-8 with a per-name Latin-1 fallback. The fallback choice is Inferred.

The reader rejects empty names, `.` and `..` segments, `:`, and dependency names that contain separators.

---

## 4. Precedence

Rule. Packs mount in ascending base type (0 boot, 1 release, 2 patch, 3 mod, 4 movie), then by case-insensitive file name. Within one base type, a PFH0 pack mounts after the packs it names. Later mounts win. Missing dependencies and cycles are reported as `PackDiagnostic` entries (`MissingDependency`, `DependencyCycle`).

| Claim | Label |
|---|---|
| The base-type order follows the pack-type convention already used by `PackFileSystem`. | Reference |
| The Empire chain `patch` to `patch5` agrees with type and name order, and its overlapping paths differ in content. | Measured |
| Napoleon's only duplicated paths are the 18 shared by `local_en.pack` (type 1) and `local_en_patch.pack` (type 2). | Measured |
| Empire has 2,804 duplicated paths, none within a single pack. | Measured |
| The only same-type overlap outside the patch chain is `movies\frontend.bik`, in `movies.pack` and `ui_movies.pack` (both type 4). | Measured |
| Type order as the game's rule, and the name tie-break, including `ui_movies` over `movies`. | Inferred |
| Engine confirmation of the override order and of the movie pack tie-break. | Unknown |

---

## 5. DB tables and text formats

DB path: `db\<table>_tables\<table>`. A patch replaces the whole table file (Measured).

Header (Measured): an optional version marker `FC FD FE FF` followed by an i32, then byte `0x01`, then a u32 row count. Strings are UTF-16. The `01` plus u32 form the whole header only for unversioned tables.

Schemas are ported from RPFM `schema_emp.ron` and `schema_nap.ron` (rpfm-schemas, MIT) at commit `342e5aba0b09c0175b0c7c54ae302df97d7a86bf`. Attribution: `src/Panopticon.FileFormats.Pack/RPFM-NOTICE.md`. Every ported table decodes to its exact end (Measured).

| Table | Empire version | Empire rows | Napoleon version | Napoleon rows |
|---|---|---|---|---|
| `units` | 2 | 545 | 4 | 442 |
| `unit_stats_land` | 1 | 432 | 5 | 328 |
| `warscape_animated` | 0 | 1,016 | 0 | 980 |
| `warscape_animated_lod` | 0 | 2,002 | 0 | 1,307 |
| `warscape_equipment_items` | 0 | 76 | 0 | 57 |
| `warscape_equipment_themes` | 0 | 104 | 0 | 61 |
| `anim_reference_poses` | 0 | 3 | 0 | 3 |
| `battle_entities` | 0 | 20 | 0 | 20 |
| `uniforms` | absent | none | 0 | 1,120 |

Row counts describe these installs.

Text formats. Animation tables and fragments use the SHOGUN 2 text parsers with an Empire dialect.

- Slot attributes are separated by whitespace and an optional comma. `default_equipment_display` may be empty or end with a comma (Measured).
- Parsed text tables: Empire 49, Napoleon 50 (Measured).
- Every clip path of every parsed fragment opens from the packs: 0 missing (Measured).
- All Napoleon fragments parse (Measured).
- Empire `battleconfiguration/sword_and_shield_movement_fragment.txt` in `anim.pack` holds corrupt bytes and does not parse. It is classified and not used by `man_musket` (Measured).

---

## 6. Bindings

Data links (Measured):

- `units.key` = `unit_stats_land.key`.
- `soldier_model` = `warscape_animated.key`.
- `warscape_animated_lod.animated` = that key, with filename and range.
- `equipment_theme` = `warscape_equipment_themes.theme`. Its slot values = `warscape_equipment_items.equipment_key`.
- `man_animations_table` names a table in `animations/animation_tables/animation_tables.txt`.
- Fragments carry `blend_in_time`, weapon flags, and `equipment_usage`.

Measured (Napoleon, section 16):

- Each `uniforms` row names `variantmodels/units/<filename>.soldier.unit_variant` by unit and faction. All 1,120 rows compose.
- Every VRNT part choice resolves to a `.variant_part_mesh` and a diffuse texture: 0 unresolved part meshes and 0 stems without diffuse.

Inferred:

- Texture suffixes `_diffuse`, `_normal`, and `_gloss_map` apply to `texture_filename_base`.
- `[NN]` indices and `_colour_mask` apply to VRNT texture stems. 39 stems have no colour mask.
- `skeleton_type` `man` maps to reference pose key `human`.
- A later fragment overrides an earlier one.
- Trained units use `STAND_TRAINED_IDLE_1` and `WALK_TRAINED_1`. Untrained units use `STAND_IDLE_1` and `WALK_1`.

Resolution returns a `BindingOutcome`: a bound value or a stated reason (section 10).

---

## 7. Proof-unit chains

Proof units: Empire `euro_line_infantry` (class `infantry_line`) and Napoleon `Inf_Line_French_Fusiliers` (faction `france`). Chains are resolved from the installs (Measured).

Shared by both titles:

- Soldier model `euroline`. Table `man_musket`.
- LODs `UnitModels/Euro_line_Infantry_LOD1` to `LOD4.variant_weighted_mesh` at ranges 5, 10, 15, and 0.
- Textures `UnitModels/Textures/Euro_line_Infantry_{diffuse,normal,gloss_map}.dds`.
- Pose `animations/REFERENCE/Tpose.anim` (root `Hips`).
- Idle `animations/men/musket/mus_stand_trained/mus_t_idle_1.anim` (blend 0.5).
- March `animations/men/musket/mus_trained_locomotion/mus_t_walk_100.anim` (blend 0.25).

Empire `euro_line_infantry`:

- Entity `infantry_euro_medium`, skeleton `man`.
- Fragments `man_common_fragment`, `musket_death_fragment`, `climb_fragment`, and `musket_fragment`.
- Theme `x_euro_musket`.
- No `.unit_variant` is present. Soldiers therefore use `.variant_weighted_mesh` (Inferred).

Napoleon `Inf_Line_French_Fusiliers`:

- Theme `france_musket`.
- Uniform file `variantmodels/units/france_inf_line_french_fusiliers.soldier.unit_variant`, VRNT version 0, read by the SHOGUN 2 `VrntFile` reader. It has 8 part choices (hands 1, Heads 1, belts 2, Hats 2, Legs 1, Torsos 1) and 26 equipment choices. Equipment entries are names only (Measured).
- The composer draws the `unit_variant` parts, a Measured result for the composed model (section 16). That the game draws them is Inferred.

---

## 8. Phases

Phase ticket: [OP #1192](https://projects.reid-corp.com/work_packages/1192).

| Phase | Tickets | Scope | Depends on |
|---|---|---|---|
| C13a | [OP #1198](https://projects.reid-corp.com/work_packages/1198), [OP #1200](https://projects.reid-corp.com/work_packages/1200) | PFH0 packs and precedence (sections 3, 4), DB tables and text grammar (section 5), unit bindings (section 6) | C1 |
| C13b | [OP #1199](https://projects.reid-corp.com/work_packages/1199), [OP #1202](https://projects.reid-corp.com/work_packages/1202) | `.rigid_model` meshes and DDS materials (#1199); Empire `.variant_weighted_mesh` soldier meshes (#1202) | C13a, C3 |
| C13c | [OP #1203](https://projects.reid-corp.com/work_packages/1203) | Napoleon soldier composition from VRNT version 0 and VMPF version 0 | C13b |
| C13d | [OP #1201](https://projects.reid-corp.com/work_packages/1201), [OP #1204](https://projects.reid-corp.com/work_packages/1204), [OP #1205](https://projects.reid-corp.com/work_packages/1205) | `.anim` clips (#1201); Empire animated proof (#1204); Napoleon animated proof (#1205) | C13a-C13c, C2 |

Status: C13b rigid models (OP #1199) and weighted meshes (OP #1202) are implemented on branch `track-c13-b-group-2-static-models`. C13c Napoleon composition (OP #1203) is implemented on branch `track-c13-c-group-3-napoleon-composition`. C13d clips (OP #1201) and the Empire animated soldier with its musket and proof (OP #1204) are implemented on branch `track-c13-d-group-4-animated-infantry`; section 18. The Napoleon animated proof and musket attachment (OP #1205) are implemented on the same branch; section 19. Soldier equipment is OP #1325 (section 21). Ticket closure is pending for C13b, C13c, C13d, OP #1204, and OP #1205.

---

## 9. Format census

Counts are effective entries. The `.animatable_rigid_model` and `.rigid_model_animation` rows are decoded by the section 22 readers. The other rows are counted, not decoded (Measured).

| Format | Header | Empire | Napoleon |
|---|---|---|---|
| `.rigid_model` | u32 mesh count (section 14.1), range 1 to 41; value 1 in 1,763 (Empire) and 2,299 (Napoleon) entries; then `0x12345678` | 4,102 (4,097 with magic) | 4,796 (4,791 with magic) |
| `.variant_weighted_mesh` | `0x12345678`, then u32 1 (magic layout); headerless layout has no signature (section 15.2) | 1,261 (1,014 with magic; 247 without: 10 headerless, 224 high-entropy, 13 unrecognised payload) | 286 (268 with magic; 18 without: 5 headerless, 13 unrecognised payload) |
| `.variant_part_mesh` | `VMPF`, u32 0 | 0 | 299 |
| `.unit_variant` | `VRNT`, u32 0 | 0 | 3,126 |
| `.anim` | first f32 20.0; frame-rate-first layout (section 17.1) | 3,788 | 3,814 |
| `.atlas` | u32 1, u32 0 | 0 | 304 |
| `.animatable_rigid_model` | u32 part count, then `0x12345678` per part (section 22.2) | 160 | 95 |
| `.rigid_model_animation` | u32 part count (0: clip only), then `0x12345678` per part, then an embedded `.anim` (section 22.2) | 704 (703 with magic) | 782 (782 with magic) |
| `.dds` FourCC: DXT5 / DXT1 / none / DXT3 / other | | 6,597: 4,144 / 1,943 / 493 / 16 / 1 | 8,239: 4,850 / 2,406 / 835 / 145 / 3 |

Empire having no `.unit_variant` implies soldiers use `.variant_weighted_mesh` (Inferred). Napoleon has both. That the game draws the `unit_variant` parts is Inferred.

---

## 10. Classified outcomes

| Condition | Outcome |
|---|---|
| Unit resolution | A bound value, or a stated reason: unknown unit, missing row, or missing file |
| Malformed table or text | Throws `InvalidDataException` |
| Pack dependency problems | `MissingDependency` or `DependencyCycle` diagnostic |
| Empire `sword_and_shield_movement_fragment.txt` | Classified as corrupt. Not parsed. Not used by `man_musket` |
| Weighted: path under `campaignpieces/` with a file name containing `ship` | `NotSupportedException` ("ship content is out of scope") before parsing |
| Weighted: joint count matches no skeleton, no vertex qualifies for fit, no skeleton within 0.25 m, or more than one within | `InvalidDataException` naming the file (section 15.4) |
| Weighted: vertex with influence count 0 | Failed (Napoleon `horse_c_artillery_lod2`, section 15.6) |
| Weighted: part with no vertices or no indices | `part_has_no_geometry` diagnostic; part skipped |
| Weighted: equipment record | Imported hidden with `equipment_records_hidden`; geometry-less records get `equipment_has_no_geometry` |
| Weighted: unit with no loadable soldier model at any LOD | `InvalidDataException` naming unit and file; no substitute model (section 15.7) |
| Napoleon composition: required part fails | `InvalidDataException` or `NotSupportedException` naming unit, slot, and mesh path; the unit is not composed |
| Napoleon: missing part mesh or slot without a diffuse texture | `InvalidDataException` naming unit, slot, and path |
| Napoleon: joint fit or bone range failure | `InvalidDataException` naming the file and part |
| Napoleon: trailing bytes after the VMPF layout | `InvalidDataException` naming the file |
| Napoleon: VMPF version other than 0 | `InvalidDataException` naming the file |
| Napoleon: VMPF vertex format 2 (equipment library) | Read by `WarscapeEquipmentLibraryFile`. A wrong version, format, or attachment flag, a count beyond the bytes left, an index out of range, or trailing bytes throws `InvalidDataException` naming the file (section 19.1) |
| Napoleon: rigid part without a matching attachment | `InvalidDataException` naming unit, slot, and part |
| Napoleon: uniform has no faction colour row | `faction_colours_missing` diagnostic; the part renders untinted |
| Napoleon: skeleton type other than `man` | No reference pose; the composer throws `InvalidDataException` naming the skeleton type |
| Napoleon: gloss map named on a part | `gloss_map_unmapped` diagnostic once per model; not bound (section 20.2). The equipment library weapon normal map records `normal_map_tangent_missing`; not bound (section 20.1) |
| `.anim`: version word 1 | `NotSupportedException` naming `version_1`; not read by the C13d importer |
| `.anim`: 28-byte records or no bone names | `NotSupportedException` naming `records_28_byte` or `no_bone_names` (section 17.2) |
| `.anim`: no layout consumes the file exactly | `InvalidDataException` naming `unrecognised_layout` |
| `.anim`: zero bones | `NotSupportedException` naming `no_bones` |
| `.anim`: zero frames | `InvalidDataException` |
| `.anim`: non-finite frame rate, duration, translation, or rotation | `InvalidDataException` naming `non_finite` |
| `.anim`: rotation length differs from 1 by more than 0.01 | `InvalidDataException` naming `invalid_quaternion` |
| `.anim`: parent cycle or parent index out of range | `InvalidDataException` from the reader |
| `.anim`: partial reference bind | Imported; `partial_reference_skeleton` diagnostic (section 17.3) |
| `.anim`: no reference bind | Imported on its own frame 0; `no_reference_skeleton` diagnostic (section 17.3) |
| `.animatable_rigid_model`: part count 0 | `InvalidDataException` naming the file (section 22.2) |
| `.animatable_rigid_model`: no `0x12345678` at offset 4 | `NotSupportedException` naming the file |
| `.animatable_rigid_model` and `.rigid_model_animation`: part version other than 4 or 5 | `NotSupportedException` naming the file and part (layout not established) |
| Rigid part: later signature not `0x12345678`, or bytes after the last part of `.animatable_rigid_model` | `InvalidDataException` naming the file |
| `.animatable_rigid_model`: `ImportModel` without a skeleton | Imported on placeholder bones `part_bone_N`; `engine_skeleton_not_bound` diagnostic (section 22.1) |
| `.animatable_rigid_model`: part bone index at or above the supplied skeleton's bone count | `InvalidDataException` naming the file and skeleton |
| `.animatable_rigid_model`: placeholder bones above 4096 | `InvalidDataException` naming the file |
| `.rigid_model_animation`: part count 0 | Valid. `ImportAnimation` imports the clip. `ImportModel` throws `NotSupportedException` ("clip only") |
| `.rigid_model_animation`: embedded clip in the 28-byte or no-bone-name layout | `NotSupportedException` naming the layout |
| `.rigid_model_animation`: embedded clip matches no layout | `InvalidDataException` naming the file |
| `.rigid_model_animation`: part bone index not below the clip bone count | `InvalidDataException` naming the file, index, and count |
| `.rigid_model_animation`: embedded clip with zero bones | `NotSupportedException` (`no_bones`) |
| `.rigid_model_animation`: path under `rigidmodels/naval/` | `NotSupportedException` ("ship content is out of scope") before parsing |
| Artillery: unit, unit_stats_land row, gun type, gun_types row, model or destruction row, LOD file, or animation table missing | Unbound outcome with a reason; no throw (section 22.5) |
| Artillery: duplicate rows for one key, or more than one gun_types file | `InvalidDataException` naming the table or directory |
| Artillery: destruction first LOD not a `.rigid_model_animation` file | Unbound outcome with a reason |
| Artillery: optional slot FIRE, RETURN_TO_FIRING_POSITION, or STEP_FORWARD unbound | Listed in `UnboundSlots` with its reason; the other slots still bind |

---

## 11. Unknowns

| # | Question | Provisional behaviour | Settled by |
|---|---|---|---|
| 1 | Resolved: the `.rigid_model` leading u32 is the mesh count (section 14.1) | Not applicable | Exact byte consumption of every v4 and v5 file (Measured) |
| 2 | Meaning of weighted meshes without the `0x12345678` magic (247 Empire, 18 Napoleon) | Headerless layout read (10 Empire, 5 Napoleon). The 224 high-entropy Empire files are unsupported and not analysed. The 13 unrecognised payloads per title are unsupported (section 15.6) | A readable copy or published format description of the high-entropy group, outside C13b |
| 3 | Which Napoleon mesh path the game draws | Not decided. Evidence: the French fusiliers' `warscape_animated` LODs name `UnitModels/Euro_line_Infantry_LOD1` to `LOD4.variant_weighted_mesh`, shared with Empire (section 7). The `unit_variant` names French-specific parts, and per-faction atlases pack their textures. Drawing `unit_variant` parts is Inferred; the proof render does not establish it | Engine evidence. The C13c proof capture does not settle it |
| 4 | Empire faction colour strength in game | Applied as the `uniform_colour` blend on soldier parts (section 20.3). Strength against the game is Unknown; the column feeding the shader input is Inferred | One battle screenshot of British `euro_line_infantry`, front view close up |
| 5 | Resolved: `.anim` body layout | Frame-rate-first layout read (section 17.1); version 1, 28-byte, and no-bone-name variants unsupported (section 17.2) | Measured on both installs (OP #1201) |
| 6 | Attachment of equipment records to joints or attach points, and their transforms | Empire: attached to the bone named by the record code, with no transform (section 18.3, Inferred). Napoleon: attached to the bone named by the library part, with no transform (section 19.3, Inferred) | Engine evidence of the attachment transform (row 28) |
| 7 | Engine confirmation of override order, idle and march selection, and the movie pack tie-break | Rules in sections 4 and 6 are Inferred | Engine evidence or a capture |
| 8 | Meaning of the six trailing floats of each rigid vertex | Consumed, not stored | A decoded use in a later phase |
| 9 | Meaning of the fourth string of each rigid mesh (usually empty; sometimes ambient-occlusion names or `test_white`) | Kept as `UnknownName`, not used | A render check of ambient-occlusion use |
| 10 | Layouts of `.rigid_model` versions 1 to 3 (50 Empire and 32 Napoleon non-naval files) | Rejected with `NotSupportedException` | Sample reads of those files |
| 11 | Gloss channels R, G, and B (Measured: R sharpness, G level, B cloth mask) | Only A is bound (Empire faction colour). R, G, and B stay unbound with `gloss_map_unmapped` (section 20.2) | Engine evidence or a capture of each channel's effect on the metallic-roughness renderer |
| 12 | Normal map channel layout: X in red, Y in alpha, Z in blue (Measured) | Resolved for DXT5 maps with alpha not constant 255; other layouts unbound (section 20.1). The importer keeps stored signs | Resolved (OP #1323) |
| 13 | Red and blue order of 32-bit BGRA DDS in the C3 upload | Resolved: the decoder swaps red and blue for red mask `0x00FF0000` (section 20.5). Blind review found no red/blue swap | Resolved (OP #1323) |
| 14 | Handedness of rigid models: source left-handed Y up, engine `(z, -x, y)` | Measured: the signpost painting renders with its source texture's orientation (row 16); `Shogun2AxisSystem` applied | Resolved for rigid models. Weighted meshes use the same map; the Left* joint names and the cross-belt check agree (section 15.3, Inferred from joint names) |
| 15 | Source units as metres (Inferred) and the 2.474 units per metre proof calibration (Inferred) | The importer applies no scale | A measured reference object |
| 16 | Resolved: the painted board in the `WarscapeStaticProof` signpost render matches `signpost_diffuse.dds` in orientation, unmirrored and upright | Measured by comparison with the source texture | Not open |
| 17 | Cause of the vertex fault in `south_euro_townhall_piece01_destruct03_lod01.rigid_model` | Failed with `InvalidDataException` | Origin of the source file (Inferred to be corrupt data) |
| 18 | Content of the 224 high-entropy weighted files in `patch`, `patch2`, `patch3`, and `patch4` (entropy 7.998 to 8.000 bits per byte; possibly encrypted downloadable content, Inferred) | Unsupported. Not decrypted or analysed. 221 are referenced by unit tables, and 56 units have no loadable soldier model (section 15.7) | A readable copy or published format description, outside C13b |
| 19 | Equipment code values (`euro_equipment` codes 0, 1, 2, 3, 13, 29, 30; Napoleon cutlass records carry 2) | Empire: read as the bone index (section 18.3, Inferred); codes 29 and 30 are the hand bones (section 21.3). Napoleon: the library bone index per part, equal to the Empire classes (section 19.1, Inferred) | Engine evidence of the bone map |
| 20 | Resolved with a limitation: influence reduction on animation, dropped weight up to 0.29 and engine skinning from one bind position | Reduction kept; limitation recorded with both sources (single bind position, four-influence limit). Elephant max: 63.37 mm at LOD1 and LOD2, 216.64 mm at LOD3, 130.81 mm at LOD4 (section 17.7) | Measured by repository test (OP #1326); dropped weight measured by probe (OP #1201) |
| 21 | Part `Episodic_American_Chief_hand01` in `episodic_american_chief_lod1` and `_lod2` has 0 vertices and 0 indices | Skipped with `part_has_no_geometry`; cause Unknown | Source review |
| 22 | Napoleon elephant pose: the install has no elephant weighted mesh | Not exercised | An install or mesh with an elephant weighted mesh |
| 23 | Selection weights: none stored in VRNT, so the pick is uniform | Uniform pick per seed, unit, soldier, and slot (Inferred; section 16) | Engine evidence, or a source that stores weights |
| 24 | Colour channel mapping and tint rule: mask R, G, B to colours 1, 2, 3; blend rule | Mask mapping and blend match `variantmesh.fx` and the France fusiliers unit info picture (Measured; section 20.4). Colour linearisation before the shader is Inferred | Engine evidence of the linearisation, or a reference image of a known faction |
| 25 | Runtime use of the colour mask atlases (`variantmodels/units/atlas/*.atlas`) | Not used by the composer; a batching table is Inferred | Engine evidence |
| 26 | Equipment attachment in unit variants (equipment choices are names only in the variant) | The primary weapon and the carried items that the theme draws are attached for both titles (sections 18.3, 19.3, 21.1, 21.3) | Engine evidence for the attached items (row 40) |
| 27 | Equipment record code is the bone index in the 41-bone human reference (Weapon1 = 1 musket, 2 swords, 3 pikes, Hips 0 bags and flasks, Spine2 13 backpacks, 29 and 30 the LeftHand and RightHand bones, which carry the bugle, drumstick and flute records) | Inferred; the Empire primary weapon is attached to that bone (section 18.3) | Engine evidence, or a capture of a record on another code |
| 28 | Equipment item space is bone space: no transform is stored | Inferred; no transform applied, skinned with weight 1 (section 18.3) | Engine evidence of the attachment transform |
| 29 | Equipment geometry path `unitmodels/euro_equipment.variant_weighted_mesh` for every Empire soldier | Inferred; the path is a constant in the composer | Engine evidence, or an Empire unit that names another equipment file |
| 30 | Which carried items are attached: the primary weapon and the ambient items the theme draws (bones 0 and 13) | Inferred from the theme rows; secondary and defensive items on bones 2 and 3 are not attached (section 21.3) | A review of which items the game draws (row 40) |
| 31 | Slot is the part name without trailing digits; no data groups the parts | Inferred (section 18.2) | Source data that groups parts, or engine evidence |
| 32 | Pick is uniform over the parts with geometry, from `WarscapeVariantSelection` over (seed, unit, soldier, slot) | Inferred; same basis as row 23 (section 18.2) | Engine evidence |
| 33 | Right hand hangs free in the clip; the holding grip is the left hand only | Measured distances; the hanging right hand is authored by the clip (section 18.4) | A reference capture of the game's rest pose |
| 34 | Exact contact of the left hand with the butt, hidden sides, and the frame-level grip | Not judgeable from pictures; the cupped-hand grip is authored (section 18.9) | Close-up reference images from the game |
| 35 | Texture handedness of the Empire soldier textures against the game | Unknown | Side-by-side comparison with the game render |
| 36 | Squad lockstep: every soldier plays the same clip from t=0 | Inferred composition behaviour; the game's per-unit start times are Unknown (section 18.9) | Engine evidence of per-unit clip start times |
| 37 | Crossbelt stands off the upper back in the bind pose (median nearest-vertex distance 41 to 42 mm in bind, 39 mm in idle) | Measured distances; authored, not a skinning fault (section 18.9) | Source-artwork review |
| 38 | Knee and ankle creases | Authored skin; the skinning is within 0.28 mm of the per-influence positions at the probe's idle and walk frames (section 17.7) | Source-artwork review |
| 39 | Engine culling by bind bounds for skinned meshes (`ModelMesh`, `TODO: Not right for skinned meshes`) | Resolved by OP #1324: skinned meshes cull by posed box, and the attached item keeps its own bind box (section 18.7). Remaining limit: the small-feature gate uses the bind-position sphere ([b5 section 3.5](b5-rendering-at-scale.md#35-skinned-mesh-bounds)) | Engine decision on the gate's sphere centre. Worst-case reachable bounds: [OP #1034](https://projects.reid-corp.com/work_packages/1034) |
| 40 | Ambient equipment (flask, bag, backpack, ammunition box) that the game draws, per soldier | Theme-drawn ambient items are attached (section 21.2); which of them the game draws is Unknown | Review of the game's drawn equipment |
| 41 | Vertex bytes 24 to 27 and 36 to 63 of the equipment library | Not decoded by `WarscapeEquipmentLibraryFile` (section 19.1) | A decoded use in a later phase |
| 42 | Equipment texture for library parts (`texture_diffuse.dds` for `mesh`, `texture2_diffuse.dds` for `mesh2`) and the `_lod1` part choice | Inferred from the UV fit (section 21.4); the weapon texture matches `equip_diffuse.dds` by eye | Pixel comparison, or an LOD comparison in the game |
| 43 | Ground contact of the boot toes in the front still | Lowest posed z is -7.7 mm (bind) and -6.4 mm (idle) for Napoleon, and -1.9 mm and -0.6 mm for Empire; within 0.05 m (sections 18.5, 19.5). The ground line overlap is Inferred | A reference render of the game at the same camera |
| 44 | Seamless playback of the march GIFs | Not seamless: the authored 1.3 m root travel jumps at the loop point (sections 18.6, 19.6) | Decision on the loop policy |
| 45 | Barrel penetration into the face and shako in the side projection | Not established | A geometry check of the musket against the head mesh |
| 46 | Plume parts drawn for the Napoleon soldier | None in this composition, since the `Plumes` slot has no choices | A composition or seed with plume choices |
| 47 | Relative X/Y sign of 318 building normal maps is opposite to the other maps (Measured by a height integrability test; 319 at 1.5 px smoothing, 328 unsmoothed) | Stored signs kept, with no per-texture detection (section 20.1). That the original game lights them the same way is Inferred | Engine evidence, or a capture of one affected building with and without the sign change |
| 48 | Stored binormal on two-bone torso vertices of the French coat points against the UV gradient (43% of front chest triangles in the 1.25 to 1.35 m band; Measured) | Stored frame used. First bone, weighted blend, second bone, and no transform were tried; none explains it (section 20.1). Cause Unknown | Source review of the torso influences, or engine evidence of the tangent frame |
| 49 | Why the French shako sits over the eyes (its brim crosses them, and the whites show under it; Measured) | Rendered as stored; the textures are correct and the look is unchanged by this work (section 20.7). Cause Unknown | A game reference render of the same head and hat |
| 50 | Musket lies flat at foot level in the bind pose (Measured in review) | Unchanged by this work; cause not established | Source review of the bind pose |
| 51 | Sign of normal X on Napoleon variant parts in the original game (`variantmesh.fx` negates red; the importer does not) | `a*B + r*T + b*N` used (section 20.1). What the game shows is Unknown | French line fusiliers in game, close, chest visible, sun clearly from one side: can settle the X sign from the belt edges and button highlights, and possibly the lower buttons. It cannot settle the building map signs of row 47. OP #1342 |
| 52 | Meaning of the six trailing floats of each part vertex in `.animatable_rigid_model` and `.rigid_model_animation` | Consumed, not stored. Three patterns in animatable files: (1, 1, 1, 1, 0, 0), (1, 0.1, 0.1, 0.1, 0, 0), and all zero (Measured). Same layout as row 8 | A decoded use in a later phase |
| 53 | Layouts of part records at version 1 (Empire `enginemodels/naval_cannon_model`) and version 3 (6 Empire and 3 Napoleon reader rejections of `.rigid_model_animation`) | Rejected with `NotSupportedException` (section 22.2) | Sample reads of those files |
| 54 | Bind of live engine clips: whether the game poses each engine clip from the STAND clip's frame 0 | The STAND frame 0 is the bind for every engine clip (Inferred; section 22.3) | Engine evidence, or a capture of a clip bound to its own frame 0 |
| 55 | LOD order: whether LOD 1 is the first `warscape_animated_lod` row by filename | Inferred (section 22.5) | Engine evidence of LOD selection |
| 56 | Destruction wreck support: whether destroyed pieces rest on the ground and overlap correctly in the last frames | Keys are authored and unmodified. Not judgeable from the low camera (section 22.8) | A capture from an elevated camera over the last frames |

---

## 12. Architecture diagrams

Names are checked against the repository source in this pass. Members are omitted where the design has not fixed them.

### 12.1 Component flow

```mermaid
flowchart LR
  install["Operator install: data/*.pack and db tables"]
  pack["PackFile: PFH0 header, dependencies, index"]
  order["PackLoadOrder: base type, name, dependency chain"]
  fs["PackFileSystem: mounted packs"]
  schemas["WarscapeSchemas.For: EmpireDbSchema or NapoleonDbSchema"]
  tables["WarscapeTables.Load: DB rows"]
  resolver["WarscapeUnitResolver.Resolve"]
  variant["WarscapeVariantBinder.Bind: VRNT"]
  anim["AnimationTableSet and FragmentFile: text grammar"]
  outcome["BindingOutcome: bound value or reason"]
  next["C1 import seam: C13b to C13d"]
  install --> pack --> order --> fs
  fs --> tables
  schemas --> tables
  tables --> resolver
  fs --> resolver
  resolver --> variant
  fs --> anim
  anim --> resolver
  resolver --> outcome --> next
  rigidimp["WarscapeRigidModelImporter.ImportModel"]
  rigidfile["WarscapeRigidModelFile.Read: mesh records and bounds"]
  rigidmat["WarscapeMaterialConverter.Convert"]
  rigidtex["WarscapeTextureResolver: name rules and DDS probe"]
  rigidmodel["ImportedModel: one sub-object per mesh record"]
  fs --> rigidimp --> rigidfile --> rigidmat --> rigidtex
  rigidimp --> rigidmodel --> next
  unitload["WarscapeUnitModelLoader.LoadSoldier"]
  weightimp["WarscapeWeightedModelImporter.ImportModel"]
  weightread["WarscapeWeightedReader: magic or headerless layout"]
  refs["WarscapeWeightedReferences.For: four reference skeletons"]
  fit["WarscapeWeightedSkeletonFit.Choose: 99th-percentile fit"]
  bind["WarscapeWeightedBindGeometry.Bind and WarscapeWeightedInfluenceReducer.Reduce"]
  wequip["WarscapeWeightedEquipmentMesh.AddRecords: hidden"]
  weightmodel["ImportedModel: skinned parts and hidden equipment"]
  resolver --> unitload --> weightimp
  fs --> weightimp --> weightread --> fit
  refs --> fit
  fit --> bind --> weightmodel
  weightimp --> wequip --> weightmodel
  weightmodel --> next
```

### 12.2 Key types

```mermaid
classDiagram
  class PackFile
  class PackLoadOrder
  class PackDiagnostic
  class PackFileSystem
  class DbSchema
  class EmpireDbSchema
  class NapoleonDbSchema
  class WarscapeTitle
  class WarscapeSchemas
  class WarscapeTables
  class WarscapeUnitResolver
  class WarscapeUnitBinding
  class WarscapeVariantBinder
  class WarscapeAnimationBinder
  class BindingOutcome~T~
  class VrntFile
  class AnimationTableSet
  class FragmentFile
  class AnimationTextDialect
  WarscapeSchemas ..> WarscapeTitle : For
  WarscapeTables ..> WarscapeSchemas : Load
  WarscapeUnitResolver --> WarscapeTables
  WarscapeUnitResolver ..> BindingOutcome~T~
  WarscapeUnitResolver ..> WarscapeVariantBinder
  class WarscapeRigidModelFile
  class WarscapeRigidMesh
  class WarscapeRigidModelImporter
  class WarscapeMaterialConverter
  class WarscapeTextureResolver
  class ImportedModel
  WarscapeRigidModelFile "1" --> "many" WarscapeRigidMesh : Meshes
  WarscapeRigidModelImporter ..> WarscapeRigidModelFile : Read
  WarscapeRigidModelImporter ..> WarscapeMaterialConverter : Convert
  WarscapeMaterialConverter ..> WarscapeTextureResolver : Find and Probe
  WarscapeRigidModelImporter ..> ImportedModel : returns
  class WarscapeWeightedMeshFile
  class WarscapeWeightedLayout
  class WarscapeWeightedPart
  class WarscapeWeightedVertex
  class WarscapeWeightedInfluence
  class WarscapeWeightedEquipment
  class WarscapeWeightedReader
  class WarscapeWeightedModelImporter
  class WarscapeWeightedReference
  class WarscapeWeightedSkeletonFit
  class WarscapeWeightedBindGeometry
  class WarscapeWeightedInfluenceReducer
  class WarscapeWeightedEquipmentMesh
  class WarscapeUnitModelLoader
  WarscapeWeightedMeshFile "1" --> "many" WarscapeWeightedPart : Parts
  WarscapeWeightedMeshFile "1" --> "many" WarscapeWeightedEquipment : Equipment
  WarscapeWeightedMeshFile ..> WarscapeWeightedLayout : Layout
  WarscapeWeightedPart "1" --> "many" WarscapeWeightedVertex : Vertices
  WarscapeWeightedVertex "1" --> "many" WarscapeWeightedInfluence : Influences
  WarscapeWeightedReader ..> WarscapeWeightedMeshFile : Read
  WarscapeWeightedModelImporter ..> WarscapeWeightedReader : ReadFile
  WarscapeWeightedModelImporter ..> WarscapeWeightedSkeletonFit : Choose
  WarscapeWeightedModelImporter ..> WarscapeWeightedBindGeometry : Bind
  WarscapeWeightedModelImporter ..> WarscapeWeightedInfluenceReducer : Reduce
  WarscapeWeightedModelImporter ..> WarscapeWeightedEquipmentMesh : AddRecords
  WarscapeWeightedSkeletonFit ..> WarscapeWeightedReference : fits
  WarscapeWeightedReferences ..> WarscapeWeightedReference : For
  WarscapeWeightedModelImporter ..> WarscapeWeightedReference : uses
  WarscapeUnitModelLoader --> WarscapeUnitResolver : Resolve
  WarscapeUnitModelLoader --> WarscapeWeightedModelImporter : ImportModel
  WarscapeWeightedModelImporter ..> ImportedModel : returns
```

### 12.3 Unit-binding sequence

The sequence follows the method names in `WarscapeUnitResolver`.

```mermaid
sequenceDiagram
  participant Caller
  participant Resolver as WarscapeUnitResolver
  participant Tables as WarscapeTables
  participant Pack as PackFileSystem
  participant Variant as WarscapeVariantBinder
  participant Anim as AnimationTableSet
  Caller->>Resolver: Resolve(unitKey, faction)
  Resolver->>Tables: unit row by key
  alt unit or row missing
    Tables-->>Resolver: missing
    Resolver-->>Caller: BindingOutcome with reason
  else row found
    Resolver->>Tables: units.key to unit_stats_land.key
    Resolver->>Tables: soldier_model to warscape_animated.key
    Resolver->>Tables: animated key to warscape_animated_lod rows
    Resolver->>Pack: LOD and texture paths
    Resolver->>Tables: equipment_theme to equipment rows
    opt Napoleon only
      Resolver->>Variant: Bind(unit_variant path)
      Variant->>Pack: part meshes and textures
      Variant-->>Resolver: UnitVariantBinding
    end
    Resolver->>Anim: man_animations_table to animation_tables.txt
    Anim->>Pack: fragment and clip paths
    alt any file missing
      Pack-->>Resolver: missing file
      Resolver-->>Caller: BindingOutcome with reason
    else all present
      Resolver-->>Caller: BindingOutcome bound
    end
  end
```

### 12.4 Rigid-model import sequence

The sequence follows the method names in the C13b importer and its helpers.

```mermaid
sequenceDiagram
  participant Caller
  participant Importer as WarscapeRigidModelImporter
  participant Pack as FileSystem
  participant File as WarscapeRigidModelFile
  participant Converter as WarscapeMaterialConverter
  participant Resolver as WarscapeTextureResolver
  Caller->>Importer: ImportModel(path, context)
  alt path under rigidmodels/naval
    Importer-->>Caller: NotSupportedException, ship content out of scope
  else other path
    Importer->>Pack: GetFile(path)
    alt file absent
      Pack-->>Importer: null
      Importer-->>Caller: null
    else file present
      Importer->>File: Read(bytes, path)
      alt signature or version rejected
        File-->>Importer: NotSupportedException or InvalidDataException
        Importer-->>Caller: exception with path
      else parsed
        File-->>Importer: mesh records and bounds
        Importer->>Importer: check referenced vertices against bounds
        loop each mesh record
          Importer->>Converter: Convert(mesh, path, index)
          Converter->>Resolver: Find(diffuse name, model path)
          Resolver->>Pack: candidate paths and base-name index
          Resolver-->>Converter: pack path or null
          Converter->>Resolver: Probe(path)
          Resolver-->>Converter: Supported or Unsupported (BGRA decodes as Supported, section 20.5)
        end
        Importer-->>Caller: ImportedModel with one sub-object per record
      end
    end
  end
```

### 12.5 Weighted soldier import sequence

The sequence follows the method names in `WarscapeUnitModelLoader` and the C13b weighted importer.

```mermaid
sequenceDiagram
  participant Caller
  participant Loader as WarscapeUnitModelLoader
  participant Resolver as WarscapeUnitResolver
  participant Importer as WarscapeWeightedModelImporter
  participant Reader as WarscapeWeightedReader
  participant Fit as WarscapeWeightedSkeletonFit
  participant Bind as WarscapeWeightedBindGeometry
  participant Reduce as WarscapeWeightedInfluenceReducer
  Caller->>Loader: LoadSoldier(unitKey, faction)
  Loader->>Resolver: Resolve(unitKey, faction)
  alt unit not bound
    Resolver-->>Loader: BindingOutcome with reason
    Loader-->>Caller: InvalidDataException naming unit
  else bound
    Loader->>Importer: ImportModel(Lods[0] path)
    alt path under campaignpieces with ship name
      Importer-->>Loader: NotSupportedException
    else other path
      Importer->>Reader: ReadFile(entry, path)
      Reader-->>Importer: WarscapeWeightedMeshFile with layout
      Importer->>Fit: Choose(path, file, references)
      alt no eligible skeleton or no fit within 0.25 m
        Fit-->>Importer: InvalidDataException
        Importer-->>Loader: exception with unit and file
      else one candidate fits
        Fit-->>Importer: WarscapeWeightedReference
        loop each part and each vertex
          Importer->>Bind: Bind(influences, SourceWorlds)
          Importer->>Reduce: Reduce(path, part, vertex, influences, BoneCount)
        end
        Importer-->>Loader: ImportedModel with skinned parts and hidden equipment
        Loader-->>Caller: ImportedModel
      end
    end
  end
```

---

## 13. Sources

- Operator-supplied Empire and Napoleon installs (Measured). No payload is committed.
- RPFM rpfm-schemas (MIT) at commit `342e5aba0b09c0175b0c7c54ae302df97d7a86bf`: `schema_emp.ron`, `schema_nap.ron` (Reference). Attribution: `src/Panopticon.FileFormats.Pack/RPFM-NOTICE.md`.
- Repository code paths, checked in this pass:
  - `src/Panopticon.FileFormats.Pack/PackFile.cs`, `PackLoadOrder.cs`, `DbSchema.cs`, `EmpireDbSchema.cs`, `NapoleonDbSchema.cs`, `PackDiagnostic.cs`;
  - `src/Panopticon.IO/PackFileSystem.cs` (base-type convention);
  - `src/Panopticon.FileFormats.Shogun2/VrntFile.cs`, `AnimationTableSet.cs`, `FragmentFile.cs`, `AnimationTextDialect.cs`;
  - `src/Panopticon.Simulation/Content/Importing/Warscape/` (`WarscapeUnitResolver.cs`, `WarscapeTables.cs`, `WarscapeSchemas.cs`, `WarscapeVariantBinder.cs`, `WarscapeAnimationBinder.cs`, `BindingOutcome.cs`);
  - C13b rigid models: `src/Panopticon.FileFormats.Pack/WarscapeRigid*.cs` (reader and record types); `src/Panopticon.Simulation/Content/Importing/Warscape/WarscapeRigidModelImporter.cs`, `WarscapeMaterialConverter.cs`, `WarscapeTextureResolver.cs`; `src/Panopticon.Simulation/Content/Importing/ExternalFormatFactory.cs` (`WARSCAPE_RIGID`); `src/Panopticon.Simulation/Data/Dds/DdsFile.cs` (probe);
  - axis and index helpers reused from `src/Panopticon.Simulation/Content/Importing/Shogun2/Shogun2AxisSystem.cs` and `Rmv2ModelImporter.cs`;
  - C13b weighted meshes: `src/Panopticon.FileFormats.Pack/WarscapeWeighted*.cs` (reader and record types); `src/Panopticon.Simulation/Content/Importing/Warscape/WarscapeWeighted*.cs` (importer, skeleton fit, bind geometry, influence reduction, equipment, textures); `WarscapeUnitModelLoader.cs`;
  - proof: `src/Panopticon.Tools.TestHarness/WarscapeStaticProofScenario.cs` and `WarscapeUnitProofScenario.cs`.

---

## 14. C13b rigid models

Status: `.rigid_model` meshes and DDS materials are implemented under [OP #1199](https://projects.reid-corp.com/work_packages/1199) on branch `track-c13-b-group-2-static-models`. Weighted soldier meshes are not covered here.

### 14.1 File layout

Measured by exact byte consumption on every version 4 and 5 file of both titles. Versions 1 to 3 exist; their layouts are Unknown (section 11).

| Field | Encoding | Meaning | Label |
|---|---|---|---|
| Mesh count | u32, at least 1 | Number of mesh records. Replaces the former unknown leading value | Measured |
| Magic | u32 `0x12345678` | Starts each record; offset 4 holds the first | Measured |
| Version | u32, 4 or 5 | Both versions share one layout | Measured |
| Diffuse, normal, gloss | u8 flag, u16 count, UTF-16LE characters, no terminator | Flag 0 is a bare name, 1 is a path such as `RigidModels\DummyTextures\dummy_normal` | Measured |
| Fourth string | u16 count, UTF-16LE | Usually empty; also ambient-occlusion names or `test_white` | Measured layout; meaning Unknown |
| Float parameters | u32 n, then n times (u16 name, f32) | n is 0 to 18 in the corpus | Measured |
| Vector parameters | u32 m, then m times (u16 name, 4 f32) | Same name encoding | Measured |
| Vertices | u32 count, then 80 bytes each | f32 position 3, normal 3, uv 2, tangent 3, binormal 3, then 6 f32 | Measured layout; the 6 trailing floats are Unknown |
| Indices | u32 count (multiple of 3), then u32 each | Every index is below the vertex count | Measured |
| Bounds | 6 f32 after the last record | Min xyz, then max xyz, once per file | Measured |

Implementation checks: the reader rejects a zero mesh count, a texture flag above 1, any count or length that exceeds the remaining bytes, parameter counts above 64, an index count that is not a multiple of 3, an index at or above the vertex count, truncated bounds, and trailing bytes after the bounds.

Offset 4 without `0x12345678` is reported as "no signature" (5 files per title, Measured). Versions 1 to 3 are reported as "layout not established" (Measured: 50 Empire and 32 Napoleon non-naval files).

LODs: Measured: the file has no LOD table. Each LOD is a separate `_lodNN` file.

### 14.2 Coordinates and scale

- Source space: left-handed, Y up (Reference: `Shogun2AxisSystem`).
- Engine space: `(z, -x, y)` for positions, normals, tangents, and binormals (Reference: `Shogun2AxisSystem`). Measured for rigid models: the signpost painting renders with the orientation of its source texture (section 11, row 16).
- Winding: the basis has determinant -1, so each triangle's last two indices swap (Reference: `Rmv2ModelImporter.ConvertIndices`). Measured: the triangle cross product agrees with the stored vertex normals in over 99.8 percent of triangles.
- UV: `(u, 1 - v)` (Reference: `Rmv2ModelImporter.ToEngineUv`); the shader flips v again.
- Bounds: Measured: stored bounds equal the vertex minimum and maximum within 0.001 in all but a few files. Bounds may be larger than the vertices.
- Scale: Measured extents are consistent with metres (a cart about 1.7 x 1.9 x 3.2, a signpost 4.1 tall). That source units are metres is Inferred. Proofs multiply by 2.474 engine units per metre, the THREE KINGDOMS calibration (Inferred). The importer applies no scale.

### 14.3 Importer

Format id `WARSCAPE_RIGID`. The model name is the pack virtual path (Implementation).

- Paths starting `rigidmodels/naval/` (either slash, any case) throw `NotSupportedException` ("ship content is out of scope") before parsing. Measured: 36 files per title.
- A referenced vertex whose position is non-finite, or lies outside the stored bounds by more than 0.01 on any axis, throws `InvalidDataException` naming the mesh and vertex. Unreferenced vertices are not checked. Measured: one Empire file fails this way, `rigidmodels/buildings/south_euro_townhall/south_euro_townhall_piece01_destruct03_lod01.rigid_model`, at mesh 4, vertex 1138, Z about -5.8e17. The cause is Inferred to be corrupt source data.
- One `ImportedSubObject` per mesh record, under the default skeleton `[Default]` with parent bone 0. Names are `path.index`, which keeps them unique. A record with no vertices or indices gets `mesh_has_no_geometry` and is skipped.
- `ImportSkeleton` returns null; rigid models carry no skeleton.
- Materials: metallic 0, roughness 1, base colour from the diffuse texture. Alpha mode is Mask with cutoff 0.5 when the model file name or the diffuse file name contains `alpha` (case-insensitive), otherwise Opaque.

### 14.4 Materials and textures

The diffuse slot is bound. The normal slot binds under the rules in section 20.1. The gloss slot is not bound (section 20.2). Name resolution is case-insensitive (Implementation, `WarscapeTextureResolver`):

1. A name with a path separator: that path, then the path with `.dds` appended.
2. A bare name: the model directory, then `textures` and `aaa_textures` under it, then the same three under each ancestor up to the pack root, nearest first.
3. Fallback for any name not resolved above: every `.dds` file, matched by base name. One match wins. Several matches: the one sharing the longest directory prefix with the model. A tie leaves the name unresolved.

The base-name index is built once per importer instance. Each DDS is probed once with `DdsFile.FromStream`. DXT1, DXT3, DXT5, and 32-bit uncompressed files with a BGRA or RGBA layout bind (section 20.5). Other formats do not bind.

Diagnostics use status `ImportedWithDiagnostics`. The reason is the diagnostic code, and the detail is in `Slot`. Counts are diagnostic entries from the installed census (Measured).

| Reason | Condition | Empire | Napoleon |
|---|---|---|---|
| `missing_texture` | Diffuse name empty or unresolved; no base colour | 61 | 98 |
| `unsupported_dds` | DDS unreadable, or luminance, FourCC 36, 24-bit, BC7, or another format the decoder does not take | 0 | 0 |
| `missing_normal_map` | Normal name does not resolve to a file | 1,052 | 1,177 |
| `normal_map_layout_unmapped` | Normal name present; layout not bound (section 20.1) | 11 | 11 |
| `gloss_map_unmapped` | Gloss name present; not bound (section 20.2) | 13,489 | 14,866 |
| `mesh_has_no_geometry` | Record with no vertices or indices | 0 | 0 |

`unsupported_dds_bgra` no longer exists. It counted 80 Empire and 83 Napoleon textures before OP #1323 (section 20.5).

The name of each normal and gloss map is kept in the material properties `WarscapeNormal` and `WarscapeGloss` (Implementation, `WarscapeMaterialConverter`). The texture bindings are in section 20.

### 14.5 Census

`EmpireRigidModelInstalledTests` and `NapoleonRigidModelInstalledTests` (Interactive) import every `.rigid_model` in an install and assert these counts. With `PANOPTICON_CENSUS_OUT` set, each run also writes a per-file report.

| Outcome | Empire | Napoleon |
|---|---|---|
| Files | 4,102 | 4,796 |
| Imported | 4,010 | 4,723 |
| Unsupported: ship (`rigidmodels/naval/`) | 36 | 36 |
| Unsupported: version 1 to 3 | 50 | 32 |
| Unsupported: no signature at offset 4 | 5 | 5 |
| Failed | 1 | 0 |

All values Measured. The failed Empire file is the one in section 14.3. Diagnostic totals are in section 14.4.

Out of scope: `.rigid_spline` is a different format (1,215 Empire and 1,090 Napoleon files, Measured count) and is not decoded. Ships are excluded by path. `.variant_weighted_mesh` is not decoded here.

### 14.6 Proof scenario

The `WarscapeStaticProof` scenario captures one textured model per title into `artifacts/proofs/c13b/`: Empire `prop_town_signpost` (front, painting, three-quarter) and Napoleon `nsc_crate_of_muskets` (front, three-quarter). Each title runs in a fresh game. Scale is the calibration in section 14.2.

```sh
CNC_GENERALS_PATH='<Generals install>' \
EMPIRE_TOTAL_WAR_PATH='<Empire install>' \
NAPOLEON_TOTAL_WAR_PATH='<Napoleon install>' \
dotnet run --project src/Panopticon.Tools.TestHarness --no-build -- --headless --built-in-scenario WarscapeStaticProof
```

EMPIRE also captures the weighted soldier and horse (section 15.10).

A title whose variable is unset is skipped. With no title configured the run exits 1. A missing diffuse, a failed import or materialization, or an existing output file exits 5. Measured: two runs produced identical PNG bytes. The painted board matches its source texture in orientation, unmirrored and upright (Measured; section 11, row 16).

### 14.7 Source geometry notes

- Measured, source data: the musket mesh of `nsc_crate_of_muskets` has 87 vertices reaching up to 0.064 below the crate base (source y = -0.064, against -0.001 for the base). Two musket ends therefore show under the crate in the proof renders. The importer does not clamp them, since the stored data is the source.
- Independent visual review of the proof renders found no other geometry defect (review, not automated).
- The signpost's blank face is the empty-frame region of the source atlas (Measured by inspection of `signpost_diffuse.dds`).

---

## 15. C13b weighted soldier meshes

Status: `.variant_weighted_mesh` import is implemented under [OP #1202](https://projects.reid-corp.com/work_packages/1202) on branch `track-c13-b-group-2-static-models`. Both titles are censused and imported in bind pose. The importer does not select among parts and applies no scale. Attachment of equipment and animation are not covered (sections 15.8 and 15.5).

### 15.1 Files

Format id `WARSCAPE_WEIGHTED` (Implementation). Paths under `campaignpieces/` whose file name contains `ship` throw `NotSupportedException` before parsing (ships are out of scope; 5 files per title, Measured).

### 15.2 File layout

Two layouts are read.

| Layout | Start | Contents | Count (Measured) |
|---|---|---|---|
| Magic | u32 `0x12345678`, u32 version 1 | Named f32 and vec4 parameters, part table, parts, equipment records | Empire 1,014 and Napoleon 268 files (Measured) |
| Headerless | Part table | Part table onward; equipment count 0 | Empire 10, Napoleon 5 |

Part table: name, vertex count, index count. Equipment record: magic, version 5, name, u32 code, rigid mesh body (read as `WarscapeRigidMesh`).

Vertex: u, v; two 3-float vectors, the tangent (VectorA) and binormal (VectorB), bone-local (Measured; section 20.1); influence count 1 to 8; influences of 32 bytes (u32 joint, local position, local normal, f32 weight); 16 zero bytes.

Measured: no model-space position is stored. Weights sum to 1. A part holds at most 2,969 vertices.

### 15.3 Geometry

- Bind position and normal: weighted sum over all source influences of each influence's local position or normal, transformed by its joint's reference world matrix (Implementation, `WarscapeWeightedBindGeometry.Bind`).
- Conversion: engine `(z, -x, y)` (`Shogun2AxisSystem`), index winding swapped (`Rmv2ModelImporter.ConvertIndices`), UV `(u, 1 - v)` (`Rmv2ModelImporter.ToEngineUv`).
- Handedness: the source is left-handed, going by joint names. `Left*` joints sit at source -x and toes at source +z. Converted `Left*` joints lie at engine +Y, with forward +X (Inferred from joint names).
- Visual check (Measured in the proof and source): the line infantry cross-belt runs from the character's left shoulder to its right hip, in source and in render.
- Scale: none in the importer. The proof uses 2.474 engine units per metre (Inferred, section 14.2). That matches a 1.8 m figure against the Generals Ranger height of 4.453 units. Soldier bounds are about -0.002 to 1.98 m with hats.

### 15.4 Skeleton fit

Reference skeletons, by family:

| Family | Reference | Bones |
|---|---|---|
| Human | `animations/reference/tpose.anim` | 41 |
| Horse | `animations/horse/horse_base.anim` | 40 |
| Camel | `animations/camel/camel_base.anim` | 30 |
| Elephant | `animations/elephant/elephant_base.anim` | 34 |

Rule: the joint count of a file is its highest joint index plus 1. Human is eligible when that count is at most 41. Horse, camel, and elephant are eligible only on an exact match. Exactly one eligible candidate must fit.

Fit value: for each vertex with at least two influences above 0.01, the largest distance between the first influence's predicted position and each other influence's predicted position. The value is the 99th percentile over the file, and it must be at most 0.25 m. Earlier "1 mm" and "3 cm" agreement figures were this percentile, not maxima.

Per-file fit values (median / max, in metres; Measured):

| Source and family | Files | Median | Max |
|---|---|---|---|
| Empire human | 873 | 0.0043 | 0.054 |
| Empire horse | 137 | 0.0007 | 0.0009 |
| Empire camel | 4 | 0.027 | 0.180 |
| Empire elephant | 4 | 0.078 | 0.105 |
| Napoleon human | 142 | 0.004 | 0.054 |
| Napoleon horse | 119 | 0.0006 | 0.0009 |
| Napoleon camel | 5 | 0.021 | 0.180 |

Closest rejected candidate: 2.07 m (Empire) and 2.25 m (Napoleon), as file-level values.

Napoleon has no elephant mesh, so its elephant pose is not exercised.

Table cross-check (Measured): 0 disagreements. A pair is a unit table link and a LOD file. Empire: 3,003 agreeing pairs (soldier and human 1,471; mount horse 1,492, camel 16, elephant 24) and 224 pairs not fitted, whose files are unsupported (section 15.7). Napoleon: 3,376 agreeing pairs (soldier 1,312; horse 2,016; camel 48).

### 15.5 Influence reduction

The importer keeps four joints per vertex (Implementation, `WarscapeWeightedInfluenceReducer`):

1. Weights are merged per joint in stored order. 280 Empire vertices repeat a joint; no Napoleon vertex does.
2. The four largest weights are kept. Ties keep stored order. The kept weights are renormalised.
3. One `influences_reduced` diagnostic is written per file.

Measured dropped weight:

| Title | Files | Vertices reduced | Dropped weight |
|---|---|---|---|
| Empire | 26 files holding 80,051 vertices | 1,203 reduced | median 0.002, 99th percentile 0.06, max 0.29 |
| Napoleon | 5 | 50 | max 0.058 |

Limitation for animation (OP #1201): the 0.29 maximum. Engine skinning from one bind position only approximates the per-influence source positions away from bind. The elephant limitation is in section 17.7.

### 15.6 Census

Counts are files (Measured).

| Outcome | Empire | Napoleon |
|---|---|---|
| Files | 1,261 | 286 |
| Skinned and drawable | 1,018 | 262 |
| Drawable with hidden equipment | 0 | 4 |
| Equipment only | 1 (`euro_equipment`) | 1 |
| Unsupported | 242 | 18 |
| Failed | 0 | 1 (`horse_c_artillery_lod2`, a vertex with influence count 0) |

Unsupported breakdown:

- Empire: ship 5 (out of scope); no magic, not the headerless layout, high-entropy payload 224; no magic, unrecognised payload 13 (`testdata`).
- Napoleon: ship 5 (out of scope); unrecognised payload 13.

The ticket's figure of 967 equals the raw entries in `models` (845), `patch` (108), `testdata` (13), and `anim` (1). It omits `patch2` to `patch4` (302). The explanation is Inferred. The raw count is 1,269 entries; 8 are shadowed, leaving 1,261 distinct paths.

### 15.7 Unsupported soldier units

The high-entropy group is 224 no-magic files in `patch` (56), `patch2` (60), `patch3` (60), and `patch4` (48). Its entropy is 7.998 to 8.000 bits per byte; the other no-magic files measure 5.90 to 6.66. It shadows no other file. It may be encrypted downloadable content (Inferred). It is not decrypted or analysed further.

221 of these files are referenced by unit tables. 56 units have no loadable soldier model at any LOD. 6 of those 56 also lose the officer (marked below).

By class:

| Class | Units |
|---|---|
| `infantry_elite` | 8 |
| `dragoons` | 7 |
| `infantry_line` | 5 |
| `cavalry_heavy` | 5 |
| `cavalry_missile` | 5 |
| `infantry_grenadiers` | 4 |
| `cavalry_light` | 4 |
| `infantry_melee` | 4 |
| `infantry_irregulars` | 3 |
| `infantry_light` | 3 |
| `infantry_skirmishers` | 3 |
| `cavalry_lancers` | 2 |
| `cavalry_irregular` | 2 |
| `infantry_militia` | 1 |

Unit keys, in alphabetical order (`(officer lost)` marks the 6 units that also lose the officer):

| Unit key | Unit key | Unit key | Unit key |
|---|---|---|---|
| `elite_2nd_hussars` | `eua_1st_delaware` | `eua_tarleton_dragoons` (officer lost) | `nan_cherokee_creek_horse_riders` |
| `elite_blue_guard` | `eua_1st_maryland` | `eue_armenian_archers` | `nan_cherokee_muscogee_tribesmen` |
| `elite_bosniaks` | `eua_2nd_dragoons` | `eue_barawardi` | `nan_huron_ojibwa_horse_warriors` |
| `elite_frei-korps` | `eua_2nd_new_york` | `eue_bosnian_panduks` | `nan_huron_ojibwa_warriors` |
| `elite_garde_a_cheval` | `eua_33rd_foot` | `eue_cairo_janissaries` | `nan_huron_petun_wolf_warriors` |
| `elite_garde_du_corp` | `eua_brunswick_dragoons` (officer lost) | `eue_circassian_armoured_cavalry` | `nan_iroquois_mohawk_elite_warriors` |
| `elite_guard_grenadiers` | `eua_hessian_grenadiers` (officer lost) | `eue_haydut_irregulars` | `nan_iroquois_onondaga_fire_keepers` |
| `elite_horse_guards` | `eua_kings_royal` (officer lost) | `eue_libyan_kuloglu` | `nan_iroquois_winnebago_warriors` |
| `elite_hungarian_grenadiers` | `eua_lees_legion` (officer lost) | `eue_mounted_nizam_i_cedit` | `nan_plains_blackfoot_blood_warriors` |
| `elite_legion_united_states` | `eua_morgans_rifles` (officer lost) | `eue_palestinian_auxiliaries` | `nan_plains_cheyenne_dog_soldiers` |
| `elite_siemenovski_foot_guards` | `eua_pulaskis_legion` | `eue_poligar` | `nan_plains_comanche_mounted_warriors` |
| `elite_swiss_guard` | `eua_royal_deux_ponts` | `eue_rajput_zamindar` | `nan_pueblo_apache_mescalero_warriors` |
| `elite_usmc` | `eua_royal_welch` | `eue_wallachian_boyars` | `nan_pueblo_crow_horse_warriors` |
| `elite_walloon_guards` | `eua_select_marksmen` | `nan_cherokee_atakapa_elite_warriors` | `nan_pueblo_navajo_scout_warriors` |

A unit whose model is in this group fails with an error naming the unit and the file. No substitute model is used (`WarscapeUnitModelLoader`).

### 15.8 Parts and equipment

- All random variant parts are imported. No selection rule is applied.
- Part `Episodic_American_Chief_hand01` in `episodic_american_chief_lod1` and `episodic_american_chief_lod2` has 0 vertices and 0 indices. It is skipped with `part_has_no_geometry`.
- Equipment records import hidden, with their textures and an `equipment_records_hidden` diagnostic. The composers attach the primary weapon and the carried theme items (sections 18.3, 19.3, 21.1).
- The line infantryman files have no equipment records in the unit's own weighted mesh. The musket comes from `unitmodels/euro_equipment.variant_weighted_mesh`, attached by the C13d composer (section 18.3).

Equipment census. Attachment is implemented for Empire under [OP #1204](https://projects.reid-corp.com/work_packages/1204) (section 18.3) and for Napoleon under OP #1205 (section 19.3):

- Record names include `rigid_equip_east_rifle02`, `rigid_equip_euro_stake01`, `_flagpole01`, `_spear01`, and `_cutlass01`.
- Code values in `euro_equipment`: 0 (27 records), 1 (36), 2 (31), 3 (27), 13 (6), 29 (4), 30 (3). Meaning Unknown. Cutlass records in the Napoleon battle outfit files carry 2.
- Item geometry is in each item's own space, long along x.
- Records store no transform. The code is read as a bone index (sections 18.3 and 19.1, Inferred).

### 15.9 Materials

- Diffuse: from `warscape_animated.texture_filename_base` through the LOD table, with the file-name convention as fallback.
- Alpha: masked, with binary cut-outs at the mane, tail, and strap edges.
- Normal maps bind under the section 20.1 rules. Gloss maps are not bound, except the A channel that drives the Empire faction colour (section 20.2).
- `missing_texture`: Empire 23, Napoleon 6.
- Faction colour: Empire soldier parts take the uniform colour through the gloss map's A channel (section 20.3). Strength against the game is Unknown (section 11, row 4).

### 15.10 Proof and review

Scenario: `WarscapeStaticProof` (section 14.6) captures the EMPIRE weighted models through `WarscapeUnitProofScenario`. Five captures are written to `artifacts/proofs/c13b/` with the prefix `c13b-20261227T201429-`:

- `infantry-front`
- `infantry-side`
- `infantry-closeup-crossbelt`
- `empire-infantry-scale-beside-generals-ranger`
- `horse-side`

Two runs produced byte-identical PNG files (Measured).

Independent blind visual review: PASS WITH NOTES. Notes:

- The cross-belt end and a rear strip stand off the coat. This is source geometry: its influences reconstruct with zero disagreement. The kept belt part is `Euro_Provincial_Cavalry_crossbelt02`, the first belt variant in file order.
- Horse stirrups look like plain straps from the side. The irons are thin along that axis and no triangles are alpha-cut (Inferred).
- In single-subject views the ground line crosses the soles and hooves by 4 to 11 px. It does not cross in the long-lens pair (perspective, Inferred).
- The Ranger's dark arm extension is its rifle (Inferred).
- Thin hands, a hard collar rim, and the tail profile are minor and unverified against the game.

Not judgeable from these captures: backs, undersides, far sides, motion, and z-fighting.

### 15.11 Artillery

Artillery `.rigid_model_animation` and `.animatable_rigid_model` files are in section 22 ([OP #1322](https://projects.reid-corp.com/work_packages/1322)). Texture bindings are in section 20 ([OP #1323](https://projects.reid-corp.com/work_packages/1323)).

---

## 16. C13c Napoleon composition

### 16.1 Entry points

- `NapoleonSoldierComposer`: composes one soldier from a unit binding, under the rules below.
- `NapoleonVariantPartLoader`: loads VMPF version 0 parts, checks trailing bytes, and runs the joint fit.
- `NapoleonUniformColours`: faction colour triples for a uniform.
- `WarscapeVariantSelection`: pure seeded pick. Intended for reuse by OP #1204. Empire selection is not implemented.
- `WarscapeAtlasFile` (`src/Panopticon.FileFormats.Pack/`): reads `.atlas` files. The composer does not use it.
- `VrntFile` and `VmpfFile` (SHOGUN 2 readers): additive members only, `EmptySlotNames` and `TrailingByteCount`.

### 16.2 File layouts

VRNT version 0 (Measured: all 3,126 files parse exactly to end of file):

- Header: 20 bytes.
- Category record: 528 bytes. A 512-byte UTF-16 category name, u32 slot id, u32 0, u32 choice count, u32 first mesh. The slot id equals the category position in all but 14 of 27,184 category records.
- Mesh record: 1,026 bytes. A 512-byte mesh path, a 512-byte texture stem, and a u16 flag. The flag is 0 for all 21,229 part records and 1 for all 12,760 equipment records.
- No weights are stored.

VMPF version 0 (Measured: formats 0 and 1 are read by the existing reader and consume each file exactly to end of file. The reader accepts versions 0, 2, and 3; the composer accepts version 0 only):

- Format 0 (rigid): 64-byte vertex stride.
- Format 1 (skinned): 40-byte vertex stride, two influences, no second tangent or binormal.
- No skeleton name is stored.
- 294 files hold four parts with non-increasing index counts (levels of detail; part 0 is used). 3 files hold one part.
- Format 2 (2 files, `variantmodels/equipment`): the layout differs from the SHOGUN 2 format 2 that `VmpfFile` reads, and the NAPOLEON path does not use that reader branch. Probed layout (Measured by probe; implemented in C13d, section 19.1): per part, an 80-byte name, i32 -1, u32 vertex count, u32 index count, 64-byte vertices, and u16 indices; then the parameters; no trailing skeleton name. The two files hold 150 and 34 parts. The composer reads both files with `WarscapeEquipmentLibraryFile`: `mesh.variant_part_mesh` for the primary weapon (OP #1205, section 19.1), and both files for the carried items (section 21.1).

Counts: 299 = 267 skinned + 30 rigid + 2 format 2.

### 16.3 Joint order and fit

- Parts bind by joint index to `animations/reference/tpose.anim` (41 bones, `human` reference). Measured.
- The composer fits each skinned part it loads. For each vertex with two influences, the distance between the two influence positions in the reference pose is measured. The 99th percentile over the part must be at most 0.25 m, or the composer throws `InvalidDataException` naming the file and part. A bone index outside the reference also throws `InvalidDataException`.
- Measured on part 0 of the 267 skinned files: 195 have two-influence vertices, with a per-file 99th percentile median of 0.0001 m and a maximum of 0.0299 m. The other 72 have no two-influence vertices and pass on bone range only.
- Control probe (Measured): a shifted joint map on the French coat gives 1.97 m.

### 16.4 Selection and equipment

- Seed: FNV-1a 32 over the UTF-8 text `{seed}|{unitKey}|{soldierIndex}|{slot}`, with the unit key and slot lowercased. The hash seeds `System.Random`, and the pick is `Next(count)` over the slot's part choices.
- The pick is uniform (Inferred: no weights are stored).
- Every slot with part choices contributes one part. Slots with no part choices are recorded as empty.
- Equipment choices are recorded by name for each slot, including mixed slots. C13c attached nothing; the attached items are described in sections 19.3 and 21.

### 16.5 Texture variants

- 9 of 299 part stems have only indexed diffuse files (`stem[NN]_diffuse.dds`). One index is chosen per (seed, unit, soldier, stem), so parts that share a stem share an index. The index rule is Inferred. A plain `stem_diffuse.dds` wins over indexed files. Synthetic tests cover both rules (`NapoleonTextureVariantTests`).
- 39 stems have no colour mask. Parts without a mask draw their diffuse only, untinted.

### 16.6 Rigid parts (plumes)

- All 30 rigid parts are plumes. Each is placed through the attachment named after its slot (`Plumes`, case-insensitive) on the picked hat. The attachment matrix is transposed, then the attachment's bone reference world is applied. The attachment's bone is 19, Head.
- Measured: all 1,131 variants with a Plumes slot have the attachment on every hat choice (1,148 hat choices). A missing attachment throws `InvalidDataException`.
- The attachment semantics are Inferred from names and the render and bounds check.

### 16.7 Faction colour and tint

- Mask: `<stem>_colour_mask.dds` (DXT1). Colours come from `uniform_to_faction_colours` (1,026 rows). A uniform row for the faction wins; otherwise the `faction_uniform_colours` row for the faction (73 rows) supplies the colours.
- Coverage (Measured, 1,120 uniforms rows): 1,023 have a uniform row, 97 use the faction row, and 0 have neither.
- Mask R, G, and B select colours 1, 2, and 3 (Measured; section 20.4). The blend matches `variantmesh.fx` (Measured). Baked per texture through `Shogun2TintBakeCache`.
- French fusiliers (Measured): colour 1 (49, 65, 100), colour 2 (170, 0, 0), colour 3 (255, 255, 255).
- A missing faction colour row renders the part untinted with a `faction_colours_missing` diagnostic.

### 16.8 Colour mask atlases

- Layout (Measured): u32 1, u32 0, u32 count, then count records of 1,048 bytes. Each record holds a 512-byte source stem, a 512-byte source file or `BlankTexture` (none), and six f32 values: u, v, width, height, source width, source height.
- 304 files (76 names, each as colour mask, diffuse, gloss, and normal) hold 16,262 entries. 304 matching DDS atlas textures exist.
- 182 entries over 30 distinct source paths do not resolve. All are colour masks. Examples: `variantmodels/unitparts/euro/hands/gloves_1/tex/texture_colour_mask.dds` (71 entries) and `gloves_2` (29 entries).
- Runtime use is Unknown. A batching table is Inferred. The composer does not use atlases.

### 16.9 Normal and gloss maps

Normal maps bind on parts with a stored tangent frame, under the section 20.1 rules. The equipment library weapon records `normal_map_tangent_missing` and is not bound. Gloss maps are named material properties only, and a `gloss_map_unmapped` diagnostic is written once per model when any part names one (section 20.2).

### 16.10 Census

Installed tests: `NapoleonVariantCensusInstalledTests` and `NapoleonRowComposeInstalledTests` (Interactive). All values Measured.

| Census | Total | Outcome |
|---|---|---|
| `unit_variant` | 3,126 files | 3,126 parsed to end of file and composable: 21,229 part choices and 12,760 equipment choices; 0 unresolved part meshes; 0 stems without diffuse |
| `variant_part_mesh` | 299 files | 267 skinned, 30 rigid, 2 format 2; 297 load; 0 joint fit failures |
| `atlas` | 304 files | 304 parsed; 16,262 entries; 182 unresolved entries over 30 paths |
| Part stems | 299 distinct | 9 indexed only; 39 without colour mask |
| Uniforms rows | 1,120 rows | 1,120 compose (soldier 0, seed 0) |

### 16.11 Proof

Scenario `NapoleonCompositionProof` (TestHarness, headless): unit `Inf_Line_French_Fusiliers`, faction `france`, seed 1. Figures are drawn at `WarscapeStaticProofScenario.MetreCalibration` (2.474 engine units per metre, Inferred calibration, section 14.2). Each figure is placed by model origin, and the lowest vertex must lie within 0.05 m of its origin. Two runs produced byte-identical PNG files (Measured).

Captures, stamp 20261227T213248, in `artifacts/proofs/c13c/` (not committed):

- `fusilier-front` and `fusilier-side`: soldier 0.
- `squad-front`: soldiers 0 to 5 at 2.0 m spacing, 3072 by 768 pixels. Each figure is 400 px tall. Gaps between neighbouring figures are 12.0 to 12.5 px.
- `squad-heads`: the same six at 0.65 m spacing, 3840 by 768 pixels, framed on hats and faces. The shoulders and upper arms cross the bottom edge.
- `fusilier-scale-beside-generals-ranger`: long lens, with a near-plane check.

Scale pair (run log, Measured): soldier world height 5.139 engine units (2.077 m source at 2.474 per metre); Generals Ranger `AIRNGR_SKN` 4.453 engine units at scale 1; world height ratio 1.154; measured pixel ratio 1.148 (318 px to 277 px) in this render. The Ranger's height is in engine units, so the ratio depends on the Inferred calibration.

Squad: five distinct pick signatures across soldiers 0 to 5. Both shako styles and both belt styles occur.

Review (independent, blind, not an engine check): soldier captures PASS or PASS WITH NOTES. Notes: the eyes look staring, with white slivers under the shako brims; a thin belt strip stands off the back in profile; the ground line crosses the soles by a few pixels (perspective, Inferred). The scale pair was marked FAIL for the Generals Ranger alone: a long one-sided extension with no distinct feet. That is the unchanged reference model, and the extension is its rifle (Inferred, as in section 15.10). Backs, undersides, and motion are not judgeable from these captures.

### 16.12 Composition sequence

The sequence follows the method names in `NapoleonSoldierComposer`, `WarscapeUnitResolver`, and the helpers.

```mermaid
sequenceDiagram
  participant Caller
  participant Composer as NapoleonSoldierComposer
  participant Resolver as WarscapeUnitResolver
  participant Binder as WarscapeVariantBinder
  participant Selection as WarscapeVariantSelection
  participant Loader as NapoleonVariantPartLoader
  participant Colours as NapoleonUniformColours
  participant Tint as Shogun2TintBakeCache
  Caller->>Composer: Compose(unitKey, faction, soldierIndex, seed)
  Composer->>Resolver: Resolve(unitKey, faction)
  Note over Resolver,Binder: Resolve binds the unit_variant path, read as VRNT version 0 by VrntFile
  Resolver->>Binder: Bind(unit_variant path)
  Binder-->>Resolver: UnitVariantBinding
  alt unit not bound, no reference pose, or no uniform variant
    Resolver-->>Composer: BindingOutcome with reason
    Composer-->>Caller: InvalidDataException naming unit
  else bound
    Resolver-->>Composer: binding with reference pose and variant
    Composer->>Colours: Find(faction, uniform name)
    loop each slot with part choices
      Composer->>Selection: Pick(seed, unitKey, soldierIndex, slot, count)
    end
    loop each selected part
      Composer->>Loader: Load VMPF version 0, trailing bytes checked
      Loader->>Loader: joint fit, 99th percentile at most 0.25 m
      Composer->>Tint: GetOrBake(diffuse, colour mask, tint)
    end
    Composer->>Composer: place rigid parts on the picked hat attachment
    Composer-->>Caller: NapoleonComposedSoldier with ImportedModel
  end
```

### 16.13 Open items

- OP #1205: VMPF format 2 equipment library and equipment attachment, implemented in C13d (sections 19.1 and 19.3).
- OP #1323: texture bindings are in section 20. Gloss channels R, G, and B remain unbound.

---

## 17. C13d animation clips

`WarscapeAnimationImporter` (format id `WARSCAPE_ANIM`) imports the frame-rate-first `.anim` clips of both titles as `ImportedAnimation`. Each bone gets translation x, y, z and quaternion channels, as offsets on a reference bind (section 17.3). The importer is registered in `ExternalFormatFactory.TryCreateAnimationImporter`. The SHOGUN 2 `ANIM` importer is unchanged. Implemented under [OP #1201](https://projects.reid-corp.com/work_packages/1201). The animated proofs and musket attachment are in sections 18 and 19.

### 17.1 Layout

Measured: every parsed clip in both titles uses this layout, with zero bytes left over.

| Field | Type | Content | Label |
|---|---|---|---|
| Frame rate | f32 | 20.0 in every parsed file | Measured |
| Duration | f32 | Seconds. Frame count is duration x frame rate + 1 | Measured |
| Bone count | u32 | Bones in file order | Measured |
| Bone | u16 length, UTF-16 name, i32 parent | Parent is -1 for a root | Measured |
| Frame count | u32 | Records per bone | Measured |
| Records | 10 f32 per bone per frame, frame-major | Translation x, y, z; quaternion x, y, z, w; three trailing f32 (section 17.5) | Measured |
| Event block | u32 event count; per event a u32 string count; per string a u16 length and UTF-16 | Reported, not used (section 17.4) | Measured |

The ticket's "40 to 114 trailing bytes" are this event block: 4 bytes when empty, up to 1,432 bytes.

Common event names: `IMPACT_TIME`, `IMPACT_POSITION`, `FIRE_TIME`, `FIRE_POSITION*`, `FACE_UP`, `FACE_DOWN`, `DISTANCE`, `ON_BONE2`, `ON_BONE3`, `OFF_BONE2`, `OFF_BONE3`, `FUSE_POSITION`. The importer reports them through the `events_unused` diagnostic, with the first string of each event, distinct.

### 17.2 Variants and rejections

Measured: two further layouts appear in both installs. Each is consumed exactly and is unsupported. A version word of 1 (the SHOGUN 2 layout) is rejected as well.

| Layout | Files per title | Reason |
|---|---|---|
| 28-byte records, same header and event block | 27 | `records_28_byte` |
| No bone names: i32 parents, 28-byte records, no event block | 4 | `no_bone_names` |
| Version word 1 (SHOGUN 2 layout) | none in the installs | `version_1` |

Measured: 22 clips per title have zero bones (`no_bones`). A file that no layout consumes exactly is `unrecognised_layout`. `WarscapeAnimLayout.Detect` walks each candidate from offset 0 and accepts it only when the walk ends at EOF. Every count is checked against the bytes that remain before anything is allocated.

### 17.3 Bind rule

Each channel is an offset from the bind: offset = local x inverse(bind). At runtime, offset x bind reproduces the authored local. The bind is chosen in this order, over the references human, horse, camel, and elephant (section 15.4):

1. Exact: the first reference whose bone table equals the clip's (canonical names and parent indices). No diagnostic.
2. Partial: else the first reference where every clip bone exists by canonical name, with the same canonical parent name (or both are roots), and every clip parent precedes its child. The bind has one bone per clip bone, in clip order, with the clip's parent indices. Each bone's translation, rotation, scale, and local matrix are copied from the reference bone of that name. Diagnostic `partial_reference_skeleton`, slot `family: absent reference bones`.
3. Own frame 0: else the clip's frame 0 through `Shogun2SkeletonImporter.CreateSkeleton`. Diagnostic `no_reference_skeleton`.

Inferred: the runtime poses the 41-bone model from its reference bind. A clip bound to its own frame 0 applies offsets relative to a pose the runtime does not use as bind, so it plays wrongly. The partial rule keeps the reference bind for the bones the clip drives.

Measured: `BuildAnimation` is unchanged. Its only warning, `non_unit_scale`, is forwarded per warning. A successful import also records `frame_vector_unused` (slot: bones x frames x 3 f32) and, when events exist, `events_unused`.

Failures are listed in section 10. The synthetic tests cover the partial rule with a reference holding one extra bone, and the fallback to own frame 0 when a parent name differs.

### 17.4 Census

Measured on the installs, with the importer's own classification:

| Item | Empire | Napoleon | Label |
|---|---|---|---|
| `.anim` files | 3,788 | 3,814 | Measured |
| Imported | 3,733 | 3,760 | Measured |
| Full bind (exact bone table) | 3,620 | 3,647 | Measured |
| Partial bind | 53 | 53 | Measured |
| Own frame 0 | 60 | 60 | Measured |
| Unsupported: `no_bones` | 22 | 22 | Measured |
| Unsupported: `records_28_byte` | 27 | 27 | Measured |
| Unsupported: `no_bone_names` | 4 | 4 | Measured |
| Failed | 2 | 1 | Measured |
| Frame 0 trailing vectors not 0.001 | 0 | 0 | Measured |

Measured: own frame 0 covers the engine rigs (`animations/engine`), the ship rigs (`animations/campaignpieces`), and artillery and episodic clips. Partial binds cover the men and horse clips.

Failed clips, Empire:

- `animations/men/campaign/cam_thugee/cam_t_matched_stab.anim`: 15 non-finite floats (`non_finite`).
- `animations/men/musket/mus_stand_trained/mus_t_idle_6_alt1.anim`: values up to about 1.5e23 and a zero-length quaternion (`invalid_quaternion`).

Failed clips, Napoleon: `animations/men/campaign/cam_thugee/cam_t_matched_stab.anim` (`non_finite`).

Measured against the independent probe: partial 53 and own frame 0 60 match in both titles. The probe's breakdown of the partial group and the two 41-bone reparented clips in the own frame 0 group were not checked clip by clip in the repository.

### 17.5 Conventions and the third vector

Measured:

- Translation is in source metres. The quaternion is x, y, z, w as stored.
- Local is rotation then translation (row vector). World is local x parent world.
- Engine space is (z, -x, y), applied by conjugation (`Shogun2SkeletonImporter`).
- tpose frame 0 against `unitmodels/euro_line_infantry_lod1.variant_weighted_mesh`: influence disagreement p99 0.0175 m (largest 0.0246 m over 1,422 vertices). Control with the quaternion read as w, x, y, z: p99 0.44 m. Control with the quaternion conjugated: p99 0.27 m.
- `animations/reference/tpose.anim` imports as identity offsets on all 41 bones and all frames.
- `mus_t_idle_1` frame 0, tolerance 3 mm: LeftHand (0.097, 0.269, 1.021) m; Weapon1 (0.107, 0.180, 1.346) m.
- `mus_t_walk_100`, 27 frames: LeftFoot Y > 0 and RightFoot Y < 0 on every frame; Head Z > 1.5 on every frame; the forward-most foot is LeftFoot on some frames and RightFoot on others.

Third vector (Inferred; purpose Unknown):

- Frame 0 holds (0.001, 0.001, 0.001) in every Records40 file.
- In later frames it tracks 0.001 minus the bone's world displacement since the previous frame. Correlation is 0.993 to 0.995 over 248 sampled moving EMPIRE clips, and the walk clip gives 0.993. The mean relative residual is about 10 percent.
- The purpose is Unknown. A motion-blur or velocity value is plausible. It is not used for posing. `AnimFile.GetFrameRateFirstVector` exposes it, and the importer records it as `frame_vector_unused`.

### 17.6 Root motion

Measured: `mus_t_walk_100` moves Hips 1.300 m in world X from its first to its last frame, over 1.3 s. This motion is authored in the root keys. The importer never edits keys.

### 17.7 Influence reduction on animation

Repository evidence (Measured):

- `EmpireElephantSkinningInstalledTests` (installed, Interactive).
- `WarscapeSkinningComparisonTests` (synthetic).
- Shared helper: `WarscapeSkinningComparison`.
- Proof scenario: `WarscapeElephantProof`.

Cases. Each case is compared against full influence (every stored influence at its own position):

- (a) single bind position with all influences.
- (b) four influences, each at its own stored position, renormalised.
- (c) importer path: four slots from one bind position.

Coverage: every LOD of the unit's chain, every clip of the mount tables with that skeleton (25 elephant, 25 camel), every frame. The test fails when a max or p99 exceeds its baseline by 0.1 mm.

Measured, max / p99 mm:

| Mesh | Vertices | Over four joints | (a) | (b) | (c) |
|---|---|---|---|---|---|
| elephant LOD1 | 1,748 | 28 | 63.37 / 3.34 | 33.95 / 0.44 | 63.37 / 5.50 |
| elephant LOD2 | 1,166 | 26 | 63.37 / 2.82 | 33.95 / 3.05 | 63.37 / 6.02 |
| elephant LOD3 | 783 | 28 | 59.45 / 3.87 | 217.77 / 12.87 | 216.64 / 14.90 |
| elephant LOD4 | 385 | 19 | 50.28 / 4.88 | 130.81 / 9.08 | 130.81 / 11.89 |
| elephant all | 4,082 | 101 | 63.37 / 3.47 | 217.77 / 5.39 | 216.64 / 7.67 |
| camel LOD1 | 1,611 | 0 | 11.34 / 0.39 | 0.00 / 0.00 | 11.34 / 0.39 |
| camel LOD2 | 1,229 | 0 | 11.35 / 0.23 | 0.00 / 0.00 | 11.35 / 0.23 |
| camel LOD3 | 830 | 0 | 5.36 / 0.22 | 0.00 / 0.00 | 5.36 / 0.22 |
| camel LOD4 | 346 | 2 | 30.71 / 7.89 | 39.77 / 0.00 | 39.77 / 8.84 |
| camel all | 4,016 | 2 | 30.71 / 1.13 | 39.77 / 0.00 | 39.77 / 1.18 |

Largest error (Measured):

- The single bind position sets the largest error at elephant LOD1 and LOD2: 63.37 mm, ear, charge attack clip.
- The four-influence limit sets it at elephant LOD3 (216.64 mm, a `saddle_low` vertex with dominant bone `spine1`, clip `elephant_stand_elephant_shot_001`, frame 25) and LOD4.

Other families (one-off measurement, no repository test; case (c), all table clips):

- Empire human (873 meshes): max 80.10, p99 0.02, mean 0.007. Its 1,100 vertices over four joints: max 31.54, p99 2.44.
- Napoleon human (142 meshes): max 80.34, p99 0.00, mean 0.010.
- Horse: max 0.33 in both titles.
- Napoleon has no elephant mesh.

Earlier probe, valid only at its scope (Measured by probe, four frames of trained idle and walk):

- `euro_line_infantry` largest error 0.28 mm.
- Napoleon human meshes over four joints: at most 0.13 mm.

Visible effect (Measured, one-off measurement, no repository test: baked renders at 1024 px, current skinning, case (c), against full influence):

| View | Largest difference, mm / on-screen px | Note |
|---|---|---|
| LOD1 charge attack frame 8, close view | 63.37 / 20.76 | Left ear: a thin sliver of the ear is missing in current skinning. The under-jaw edge moves up to about 5 px. Subtle at normal size, visible when flipping |
| LOD1 charge attack frame 8, whole animal | 63.37 / 11.44 | The under-jaw edge moves about 3 px. Easy to miss |
| LOD1 walk frame 4 | 22.19 / 3.17 | The under-jaw edge moves about 2 px. Not apparent at normal size |
| Walk animation, side | 22.19 / 2.53 | Seen only zoomed |
| Walk animation, front | 22.19 / 4.57 | One ear edge moves 1 to 4 px. Not obvious at normal size |
| LOD3 worst frame, close view | 216.64 / 135.64 | Saddle blanket pattern shifts along its trim and the lower neck outline moves up to about 7 px. Visible when flipping at normal size |
| LOD3 worst frame, whole animal | 216.64 / 34.33 | The hanging blanket fringe sits differently over about 100 by 110 px (straight edge in current skinning, notched under full influence). Visible when flipping. No spike, tear or collapsed limb |

The baked renders compare positions. They do not exercise the importer's normals or engine skinning.

An independent review of the image pairs, not told which was which, found no break present in only one of the two.

LOD selection:

- Measured: `warscape_animated_lod` ranges are LOD1 15, LOD2 25, LOD3 60, LOD4 0.
- Implementation: Panopticon draws no mount. The unit loaders take the first LOD row by file name and ignore `range`, so no unit path draws `elephant_lod3`.
- Unknown: the unit of `range`, and the shipped game's selection rule, so the distance at which the game draws LOD3.

Decision: the limitation is recorded. The reducer and bind are unchanged.

Measured and not adopted (one-off measurements, no repository test):

1. Solved bind pose. One bind pose per mesh, fitted to the stored per-influence positions, used only when the whole mesh fits within 1 mm (influences above 0.01). Elephant fit residual 0.001 mm, against up to 161.66 mm under `elephant_base.anim`. No shipped pose fits better than `elephant_base.anim`. That the original bind pose differs from `elephant_base.anim` is Inferred. The solved pose is Inferred: it fits the mesh, and no shipped file confirms it.
   - Elephant (c), all clips, max / p99 / mean: 216.64 / 7.67 / 0.346 current; 217.77 / 5.39 / 0.187 solved.
   - Held-out clips (every second clip): 210.77 / 7.70 / 0.333 against 209.79 / 5.29 / 0.174.
   - LOD1 max 63.37 to 33.96; p99 5.50 to 0.44.
   - Under the same rule, 787 of 873 Empire human meshes would change bind with no change in max.
   - Not adopted: the visible effect is small at LOD1; the largest elephant error comes from the four-influence limit and remains; it needs changes to the shared-skeleton check in the composer, equipment attachment, skeleton lookup by name, and mesh bounds; the solved pose is unconfirmed.
2. Four-influence selection by subtree motion. Keep the four joints and weights that minimise, summed over every joint, the squared difference in weight inside that joint's subtree times the squared distance from the vertex to that joint's pivot.
   - Elephant (c), all clips: 170.15 / 7.32 / 0.320 against 216.64 / 7.67 / 0.346.
   - Samples of vertices over four joints: 14.37 percent worse by more than 1 mm; 27.40 percent better.
   - LOD1 held-out clips: 59.99 / 5.27 / 0.214 against 59.99 / 5.55 / 0.222.
   - Human vertices over four joints, max / p99: 26.92 / 1.99 against 31.54 / 2.44. Camel max 37.63 against 39.77.
   - Not adopted: little gain at LOD1; a share of affected samples gets worse; it changes the reducer for every family.

### 17.8 Component flow

```mermaid
flowchart LR
  install["Operator install: data/*.pack"]
  fs["PackFileSystem: mounted packs"]
  entry["WarscapeAnimationImporter.ImportAnimation"]
  layout["WarscapeAnimLayout.Detect: Records40, Records28, NoBoneNames, Unrecognised"]
  reader["AnimFile.Read: frame-rate-first parse and parent checks"]
  validate["ValidateClip: zero frames, non-finite values, quaternion length"]
  refs["WarscapeWeightedReferences.For: human, horse, camel, elephant"]
  resolve["ResolveBind: exact, then partial, then own frame 0"]
  partial["TryPartialBind: reference bones by canonical name"]
  own["Shogun2SkeletonImporter.CreateSkeleton: clip frame 0"]
  build["Shogun2AnimationImporter.BuildAnimation: offsets on the bind"]
  vector["AnimFile.GetFrameRateFirstVector: not used for posing"]
  diag["ExternalImportDiagnostics: reasons and slots"]
  anim["ImportedAnimation: TRS channels per bone"]
  install --> fs --> entry --> layout --> reader --> validate --> refs --> resolve
  resolve --> partial --> build
  resolve --> own --> build
  build --> anim
  resolve --> diag
  reader --> vector --> diag
  anim --> next["C1 and C2 animation consumers"]
```

### 17.9 Import sequence

```mermaid
sequenceDiagram
  participant Caller
  participant Importer as WarscapeAnimationImporter
  participant Layout as WarscapeAnimLayout
  participant Clip as AnimFile
  participant Refs as WarscapeWeightedReferences
  participant Shogun as Shogun2AnimationImporter
  participant Diag as ExternalImportDiagnostics
  Caller->>Importer: ImportAnimation(name, context)
  alt empty name or missing entry
    Importer-->>Caller: null
  else entry found
    Importer->>Importer: read bytes, version word 1 gives version_1
    Importer->>Layout: Detect(bytes)
    alt Records28, NoBoneNames, or Unrecognised
      Importer-->>Caller: NotSupportedException or InvalidDataException
    else Records40
      Importer->>Clip: Read(stream, path)
      Note over Importer,Clip: parent cycle or range errors rethrown as InvalidDataException
      Importer->>Importer: ValidateClip
      Importer->>Refs: For(context.FileSystem)
      Importer->>Importer: ResolveBind: exact, then TryPartialBind, then CreateSkeleton
      Importer->>Shogun: BuildAnimation(clip, bind, diagnostics)
      Shogun-->>Importer: ImportedAnimation and warnings
      Importer->>Diag: Add partial_reference_skeleton or no_reference_skeleton
      Importer->>Diag: Add frame_vector_unused and events_unused
      Importer-->>Caller: ImportedAnimation
    end
  end
```

### 17.10 Open items

- Animated proofs: sections 18 and 19.
- Elephant skinning limitation (section 17.7). Unknown: the shipped game's LOD selection rule (section 17.7).
- Equipment attachment: sections 18.3 and 19.3.

## 18. C13d animated Empire infantry

Scope: the Empire soldier `euro_line_infantry` (seed 1) with one part per slot, the primary-weapon musket attached, and the trained idle and march clips bound. Implemented under [OP #1204](https://projects.reid-corp.com/work_packages/1204) on branch `track-c13-d-group-4-animated-infantry`. Tint, gloss, normal, and faction textures, and artillery are out of scope.

### 18.1 Chain

Measured: `euro_line_infantry`, then `binding.Lods[0]` (the LOD1 weighted mesh), then one part per slot, then the musket, then the trained idle `animations/men/musket/mus_stand_trained/mus_t_idle_1.anim` and the march `animations/men/musket/mus_trained_locomotion/mus_t_walk_100.anim`. Zero missing and zero ambiguous bone targets. Title data needs only the EMPIRE install. The scale reference, the Generals Ranger, needs Generals.

### 18.2 Slots and picks

Measured: 18 parts make 7 slots. Only parts with geometry are choices.

Inferred: a slot is the part name without trailing digits, since no data groups the parts. The pick is `WarscapeVariantSelection.Pick` over (seed, unit, soldier, slot), uniform (section 11, rows 23 and 32).

### 18.3 Weapon attachment

Inferred: the equipment record code is the bone index in the 41-bone human reference. Weapon1 is 1 (muskets), 2 (swords), 3 (pikes), Hips is 0 (bags and flasks), Spine2 is 13 (backpacks), and 29 and 30 are the LeftHand and RightHand bones (section 21.3).

- No transform is stored. Item space is bone space.
- Each vertex is skinned with weight 1 to that bone. The clips animate Weapon1.
- Geometry comes from `unitmodels/euro_equipment.variant_weighted_mesh`, a constant path.
- The primary weapon is attached here. The carried theme items follow the same rule (section 21.1). No per-clip or per-frame tuning exists.

The attachment is `WarscapeEquipmentAttachment.Attach`. The record is chosen by `EmpireSoldierComposer.Compose`.

### 18.4 Carry

Measured, shoulder arms:

- Left hand: `LeftHandMiddle1` to the musket is 0.0311 to 0.0312 m in idle (61 frames) and 0.0294 to 0.0295 m in march (27 frames). The left hand holds the butt.
- Right hand: hangs free by the design of the clip. It is 0.467 to 0.546 m from the musket in idle and 0.457 to 0.493 m in march. The holding-hand check applies to the left hand only.
- Muzzle: item +X points up and leans back on every frame (engine Z at least 0.9, X at most 0.05).

### 18.5 Scale and heights

Measured: the proof applies 2.474 units per metre (`WarscapeStaticProofScenario.MetreCalibration`) in its world matrix only. The importer applies no scale.

| Subject | Bind | Idle t=0 |
|---|---|---|
| Weapon-free soldier, source metres | 1.9473 m (4.8175 units) | 1.9369 m (4.7917 units) |
| Generals Ranger | 4.4527 units | |
| Ratio, soldier to Ranger | 1.0819 | 1.0761 |

The calibration itself stays Inferred (section 11, row 15).

Measured, from the scale topic log: the lowest posed z of the weapon-free soldier is -0.0019 m (bind) and -0.0006 m (idle t=0), in source metres. Both are within the 0.05 m origin tolerance and are not corrected.

### 18.6 Root motion and looping

Measured: `mus_t_walk_100` moves Hips 1.300 m in X from its first to its last frame. The keys are unedited, so a looping march GIF jumps back by that distance at the loop point. The proof checks the travel at 1.300 m plus or minus 0.005 m. GIFs use `-loop 0` (repeat forever). The march GIFs do not loop seamlessly: the frame at the loop point jumps back 1.3 m. Not corrected.

### 18.7 Skinned mesh culling

Before OP #1324, `ModelMesh` culled a skinned mesh by its bind box, with the comment `TODO: Not right for skinned meshes`. The musket's bind position lies on the ground at the origin, so it would vanish whenever the feet leave the view. `WarscapeEquipmentAttachment` avoided this by enlarging the attached item's bounds to enclose the body and the item.

OP #1324 removed the workaround. The item keeps its own bind box and sphere. The engine culls skinned meshes by the posed box. The design and measurements are in [b5 section 3.5](b5-rendering-at-scale.md#35-skinned-mesh-bounds).

The small-feature gate (`ModelLod`, unchanged) takes the distance to the bind-position centre, not to the posed item, so it can skip an attached item whose projected radius is above 1 px. The largest such radius is 1.0026 px (EMPIRE musket, idle frame 37). With the enlarged sphere the gate skipped the EMPIRE musket only beyond 15347 engine units; it now skips at 3036.

The synthetic test is `AttachedBoundsAreTheItemsOwnBindBox`. The installed tests `EmpirePosedBoundsInstalledTests` and `NapoleonPosedBoundsInstalledTests` check every skinned vertex against the posed box on every idle and march frame.

### 18.8 Proof

Scenario `EmpireAnimatedProof`. It requires `EMPIRE_TOTAL_WAR_PATH` and `CNC_GENERALS_PATH`, and `NAPOLEON_TOTAL_WAR_PATH` must be unset.

```sh
EMPIRE_TOTAL_WAR_PATH='/path/to/Empire Total War' \
CNC_GENERALS_PATH='/path/to/Command and Conquer Generals' \
dotnet run --project src/Panopticon.Tools.TestHarness --no-build -- --headless --built-in-scenario EmpireAnimatedProof
```

Each topic runs in a fresh `Game`. Output names are `c13d-<stamp>-empire-<topic>`.

| Topic | Published file | Setting |
|---|---|---|
| bind-front | PNG | Bind pose, no weapon, front |
| idle-front | GIF, 61 frames at 20 fps | Idle, front |
| march-side | GIF, 27 frames | March, orbit +Y |
| march-front | GIF, 27 frames | March, camera +X, long lens |
| weapon-front | PNG | Close-up, source z 0.7 to 1.8 m, front. Muzzle and feet may leave the frame |
| weapon-side | PNG | Close-up, source z 0.7 to 1.8 m, side. Muzzle and feet may leave the frame |
| squad-march | GIF, 27 frames | Soldiers 0 to 5, two ranks of three, all marching together |
| scale-ranger | PNG | Weapon-free soldier beside the Generals Ranger |

Failing checks: missing texture, missing or ambiguous bone target, empty capture, figure cut by the frame (weapon close-ups excepted), squad figure under 250 px, near-plane failure, no motion, Hips travel outside 1.300 plus or minus 0.005 m, forward-most foot not alternating over the logged times, and idle and march geometry within 0.01 m of each other.

Results: two full runs, both exit 0 with zero failed checks. The runs are `20261227T231602-empire` and `20261227T231636-empire`. Their `hashes.tsv` files are identical (151 lines: header, 61 idle frames, 27 each for march-side, march-front, and squad, 4 stills, and 4 GIF lines).

| File | sha256 |
|---|---|
| `hashes.tsv` | `8786a17027cad585c496330ee448f3f1d0707bf5a78a33b07ad614fae806de0f` |
| `c13d-20261227T231636-empire-idle-front.gif` | `9dda7886fa1f2f93e158145084eaf608846cbf0d2a56dccaab35e5c2cddf8350` |
| `c13d-20261227T231636-empire-march-front.gif` | `e007f5885aae8f7fda905f24e773f1acd0f067ca20e0b05992c7a563ba192016` |
| `c13d-20261227T231636-empire-march-side.gif` | `254a16848828156ef386b4c039645aacb7f70339b25b2638e3809f0fbd1a808c` |
| `c13d-20261227T231636-empire-squad-march.gif` | `4ed2a68ce7e8439afff4d60b3626b9f120d7cd0e06df1820af9e33a37a70b3f1` |

Published copies are in `/mnt/pit2/Network Storage/temp/`: the eight top-level files, the four frame directories under `frames/`, and `hashes.tsv` as `frames/c13d-20261227T231636-empire-hashes.tsv`. Each copy matches its source by sha256.

### 18.9 Blind review

Result: pass with notes. Each note is authored in the source or not judgeable from the pictures.

- Boot toes: the ground line crosses the boot bottoms in the front view. The lowest posed z is -1.9 mm (bind) and -0.6 mm (idle), in source metres (section 18.5). Inferred: the ground line sits at the origin depth, and a toe nearer the camera projects lower in perspective. Not re-rendered to confirm.
- Cupped-hand grip at the butt: authored pose, not wrapped.
- Knee and ankle creases: authored skin. The skinning is within 0.28 mm of the per-influence positions at the probe's idle and walk frames (section 17.7).
- Crossbelt off the upper back: present in the bind pose. The median nearest-vertex distance is 41 to 42 mm in bind and 39 mm in idle, so it is authored.
- Squad lockstep: every soldier plays the same clip from t=0.
- Not judgeable from the pictures: exact contact, hidden sides, and texture handedness against the game.

### 18.10 Component flow

```mermaid
flowchart LR
  install["EMPIRE install: data/*.pack"]
  fs["PackFileSystem: mounted packs"]
  proof["EmpireAnimatedProofScenario.Run"]
  session["WarscapeAnimatedProof.Session: fresh Game per topic"]
  compose["EmpireSoldierComposer.Compose"]
  slots["WarscapePartSlots.Group: slots by trailing digits"]
  pick["WarscapeVariantSelection.Pick: seed, unit, soldier, slot"]
  weapons["EmpireSoldierComposer.WeaponRecords: rigid_equip records"]
  attach["WarscapeEquipmentAttachment.Attach: bone space, weight 1, bounds"]
  clips["WarscapeAnimationImporter.ImportAnimation: idle and march"]
  animmat["ImportedAnimationMaterializer.Materialize"]
  topics["WarscapeAnimatedProof.RunTopic: fit, checks, hashes"]
  cap["StandaloneModelCapture.Capture"]
  gif["ThreeKingdomsAnimatedProof.RenderGif: -loop 0"]
  install --> fs --> session --> compose
  proof --> session
  compose --> slots --> pick
  compose --> weapons --> attach
  fs --> clips --> animmat
  proof --> topics --> cap
  topics --> gif
```

### 18.11 Composition and proof sequence

```mermaid
sequenceDiagram
  participant Proof as EmpireAnimatedProofScenario
  participant Composer as EmpireSoldierComposer
  participant Slots as WarscapePartSlots
  participant Pick as WarscapeVariantSelection
  participant Attach as WarscapeEquipmentAttachment
  participant Clips as WarscapeAnimationImporter
  participant Topic as WarscapeAnimatedProof
  participant Capture as StandaloneModelCapture
  Proof->>Composer: Compose(euro_line_infantry, soldier index, seed 1, include weapon)
  Composer->>Slots: Group(part names)
  loop each slot with geometry
    Composer->>Pick: Pick(seed, unit, soldier, slot, count)
  end
  Composer->>Pick: Pick(seed, unit, soldier, equipment primary, count)
  Composer->>Attach: Attach(model, musket item, human source worlds)
  Composer-->>Proof: EmpireComposedSoldier
  Proof->>Clips: ImportAnimation(idle path, then march path)
  Proof->>Topic: RunTopic(session, topic, output, stamp)
  Topic->>Topic: FrameCamera over every frame's posed points
  loop each frame
    Topic->>Capture: Capture(game, subjects, context, path, size, options)
  end
  Topic->>Topic: SHA-256 per frame, RenderGif with loop 0
  Topic-->>Proof: failure count
```

## 19. C13d animated Napoleon infantry

Scope: the NAPOLEON soldier `Inf_Line_French_Fusiliers` (faction `france`, seed 1), with the C13c parts unchanged, the primary-weapon musket attached, and the trained idle and march clips bound. Implemented under [OP #1205](https://projects.reid-corp.com/work_packages/1205) on branch `track-c13-d-group-4-animated-infantry`. Tint, gloss, normal, faction textures, ambient equipment, and artillery are out of scope.

### 19.1 Equipment library

Measured: `variantmodels/equipment/mesh.variant_part_mesh` is a format 2 VMPF file. `WarscapeEquipmentLibraryFile.Read` reads both format 2 files in the install to the last byte. The primary weapon reads only `mesh.variant_part_mesh`; the carried items read both files (section 21.1).

| Field | Type | Content |
|---|---|---|
| Header | 36 bytes | `VMPF`, u32 version 0, u32 format 2, u32 attachment 0, u32 part count, u32 total vertices, u32 total indices, u32 float parameter count, u32 vector parameter count |
| Part | 92-byte header, then vertices, then indices | 80-byte UTF-16LE name, i32 bone index (-1 for helpers), u32 vertex count, u32 index count, 64-byte vertices, u16 indices |
| Vertex | 64 bytes | f32 position x, y, z at offset 0; f32 normal x, y, z at 12; f32 texture u, v at 28. Bytes 24 to 27 and 36 to 63 are not decoded |
| Float parameter | 68 bytes | 64-byte name, f32 |
| Vector parameter | 66 bytes minimum | 64-byte name, u16 character count, UTF-16LE text, four f32 |

Measured counts: 150 parts, 14311 vertices, and 41541 indices in `mesh.variant_part_mesh`; 34 parts, 9006 vertices, and 29370 indices in the second file. The parameter counts across the library are 9 float and 2 vector; the per-file split is not recorded here.

Measured bone indices: muskets 1, sabres 2, lances 3, bugles 29, flutes 30, and flasks 0 in `mesh.variant_part_mesh`; backpacks 13 and ammunition pouch 0 in the second file; -1 for helper parts. These equal the EMPIRE record codes for the same classes, which corroborates section 18.3. The EMPIRE reading stays Inferred. Codes 29 and 30 are the LeftHand and RightHand bones, so they name hands, not instruments (section 21.3).

Measured: item space equals the EMPIRE weighted record positions and indices for `euro_musket01`.

### 19.2 Weapon pick

Measured: the names come from the variant slot `equipment_primary_weapon`, with choices `rigid_equip_euro_musket01` to `06`. One is picked by `WarscapeVariantSelection.Pick` over (seed, unit, soldier, key `equipment:primary_weapon`). The part is `<name>_lod1`.

Inferred: the `_lod1` choice, the constant library path, and the texture `variantmodels/equipment/texture_diffuse.dds` beside the library. The texture matches `unitmodels/textures/equip_diffuse.dds` by eye.

Measured in the proof log, seed 1, soldiers 0 to 5: `rigid_equip_euro_musket04`, `02`, `06`, `06`, `04`, `02`. The squad has five distinct pick signatures.

### 19.3 Attachment

Same rule as section 18.3: item space is bone space, skinned with weight 1 to the library bone (1, `Weapon1`), with no transform and no per-clip tuning. `WarscapeEquipmentAttachment.Attach` uses the human reference source worlds. Bounds follow section 18.7. The primary weapon is attached here. Carried ambient items follow the same rule (section 21.1).

### 19.4 Carry

Measured, shoulder arms, with the same clips and item geometry as section 18.4:

- Left hand: `LeftHandMiddle1` to the musket is 0.0311 to 0.0312 m in idle (61 frames) and 0.0294 to 0.0295 m in march (27 frames).
- Right hand: free by the design of the clip. It is 0.467 to 0.546 m from the musket in idle and 0.457 to 0.493 m in march.
- Muzzle: up and leaning back on every frame.

### 19.5 Scale, heights, and soles

Measured, with the same 2.474 units per metre calibration as section 18.5 (Inferred, section 11 row 15):

| Subject | Bind | Idle t=0 |
|---|---|---|
| Weapon-free soldier, including the shako, source metres | 2.0771 m (5.1387 units) | 2.0702 m (5.1216 units) |
| Lowest posed z, source metres (units) | -0.0077 m (-0.0190) | -0.0064 m (-0.0158) |
| Generals Ranger | 4.4527 units | |
| Ratio, soldier to Ranger | 1.1541 | 1.1502 |

The lowest posed z values are within the 0.05 m origin tolerance and are not corrected. The toes are 6 to 8 mm below z = 0.

### 19.6 Root motion and looping

Measured: `mus_t_walk_100` moves Hips 1.300 m in X over the clip, as in section 18.6. The keys are unedited, so the side and squad march GIFs jump back 1.3 m at the loop point. Not corrected (section 19.8).

### 19.7 Proof

Scenario `NapoleonAnimatedProof`. It requires `NAPOLEON_TOTAL_WAR_PATH` and `CNC_GENERALS_PATH`, and `EMPIRE_TOTAL_WAR_PATH` must be unset.

```sh
NAPOLEON_TOTAL_WAR_PATH='/path/to/Napoleon Total War' \
CNC_GENERALS_PATH='/path/to/Command and Conquer Generals' \
dotnet run --project src/Panopticon.Tools.TestHarness --no-build -- --headless --built-in-scenario NapoleonAnimatedProof
```

`WarscapeAnimatedProof.Run` owns the topics, checks, and output. It takes a `ProofTitle` adapter (slug, label, variables, unit, seed, composer). `NapoleonAnimatedProofScenario` supplies `NapoleonSoldierComposer` and the clip paths from the binding. Topics, cameras, framing, checks, and hashes follow section 18.8, with names `c13d-<stamp>-napoleon-<topic>`.

Measured: after the refactor, the Empire proof output is byte-identical. Its `hashes.tsv` sha256 is `8786a17027cad585c496330ee448f3f1d0707bf5a78a33b07ad614fae806de0f` in run `20261227T233452-empire` and in the later run `20261227T233958-empire`.

Measured runs: `20261227T233533-napoleon` and `20261227T233610-napoleon`. Both exit 0 with zero failed checks, and their `hashes.tsv` files are identical (151 lines). The sole measurement run `20261227T234033-napoleon` has the same `hashes.tsv`.

| File | sha256 |
|---|---|
| `hashes.tsv` | `ad3eec1e8f80ddfab1bd3ead51bc73f9e72e5ac2357d26a4e2f21a7a54777a22` |
| `c13d-20261227T233610-napoleon-idle-front.gif` | `9e830b0795611b8a24a7f2f40101933416f59dcfdc0fa4a993848d3b5e6e8dc5` |
| `c13d-20261227T233610-napoleon-march-front.gif` | `540012710a4e316d8bc05b51b9b186fc67e2fa8a0e2472bf43e7b8126e784d5c` |
| `c13d-20261227T233610-napoleon-march-side.gif` | `8b9c34e5c88360fde180a733374a7afc86f2c0f37844cbf9c3f1b5a8fe769763` |
| `c13d-20261227T233610-napoleon-squad-march.gif` | `ce2f0b0c95746c56e3798cfa37f0792a32ba6a93ef7bad4926e8624d93731aee` |

Published copies are in `/mnt/pit2/Network Storage/temp/`: the eight top-level files, the four frame directories under `frames/`, and `hashes.tsv` as `frames/c13d-20261227T233610-napoleon-hashes.tsv`. Each copy matches its source by sha256.

### 19.8 Blind review

Result: FAIL for seamless side and squad march loops (section 19.6); otherwise pass with notes.

- Seamless loops: the authored 1.3 m root travel is a playback discontinuity of the looped capture.
- Ground line and boot bottoms: the front still shows the ground line crossing the boot bottoms. The lowest posed z is -7.7 mm (bind) and -6.4 mm (idle) in source metres (section 19.5), within 0.05 m. Inferred: the ground line sits at the origin depth, and near toes project below it in perspective. Not re-rendered to confirm.
- Barrel over the face and shako in the side projection: penetration not established. This is a projection overlap.
- Weapon close-ups crop the shako, since the fit band is source z 0.7 to 1.8 m (section 18.8).
- Plumes: the `Plumes` slot has no choices in this composition, so no plume is drawn and the plume check is vacuous.
- Tint: navy, white, and red from the C13c tint. Faction colours are not checked against the game.
- Squad lockstep: every soldier plays the same clip from t=0, as in section 18.9.
- Not judgeable from the pictures: exact contact, hidden sides, and texture handedness against the game.

### 19.9 Component flow

```mermaid
flowchart LR
  install["NAPOLEON install: data/*.pack"]
  fs["PackFileSystem: mounted packs"]
  proof["NapoleonAnimatedProofScenario.Run"]
  shared["WarscapeAnimatedProof.Run: topics, checks, hashes"]
  adapter["NapoleonAnimatedProofScenario.Compose: ProofTitle adapter"]
  compose["NapoleonSoldierComposer.Compose(attachWeapon)"]
  parts["Parts: VMPF version 0 per slot, tint bake"]
  pick["WarscapeVariantSelection.Pick: equipment_primary_weapon"]
  lib["WarscapeEquipmentLibraryFile.Read: format 2"]
  attach["WarscapeEquipmentAttachment.Attach: bone space, weight 1, bounds"]
  clips["WarscapeAnimationImporter.ImportAnimation: idle and march"]
  cap["StandaloneModelCapture.Capture, RenderGif with loop 0"]
  install --> fs --> compose
  proof --> shared --> adapter --> compose
  compose --> parts
  compose --> pick --> lib --> attach
  fs --> clips --> shared
  shared --> cap
```

### 19.10 Attach and proof sequence

```mermaid
sequenceDiagram
  participant Proof as NapoleonAnimatedProofScenario
  participant Shared as WarscapeAnimatedProof
  participant Composer as NapoleonSoldierComposer
  participant Lib as WarscapeEquipmentLibraryFile
  participant Attach as WarscapeEquipmentAttachment
  participant Clips as WarscapeAnimationImporter
  participant Capture as StandaloneModelCapture
  Shared->>Proof: ProofTitle.Compose(session, diagnostics, index, attachWeapon)
  Proof->>Composer: Compose(Inf_Line_French_Fusiliers, france, index, seed 1, attachWeapon)
  Composer->>Composer: pick each slot with part choices
  alt attachWeapon
    Composer->>Lib: Read(mesh.variant_part_mesh bytes, path)
    Lib-->>Composer: parts with bone indices
    Composer->>Attach: Attach(model, musket item, reference source worlds)
  end
  Composer-->>Proof: NapoleonComposedSoldier (picks, weapon, binding)
  Proof-->>Shared: ProofFigure with idle and march paths
  Shared->>Clips: ImportAnimation(idle path), ImportAnimation(march path)
  loop each topic and frame
    Shared->>Capture: Capture(game, subjects, context, path, size, options)
  end
  Shared->>Shared: SHA-256 per frame, RenderGif with loop 0
```

---

## 20. Texture bindings (OP #1323)

Implementation: C13 follow-up group 1, branch `track-c13-followup-group-1-textures`. Covers the normal maps, the gloss maps, the 32-bit BGRA decode, and the Empire faction colour. Gloss channels R, G, and B stay unbound.

### 20.1 Normal maps

Layout (Measured, from the shipped shaders `weighted.fx`, `variantmesh.fx`, `rigid.fx`, and `util.fx_fragment`):

- X is red.
- Y is alpha, along the stored binormal (+V of the stored UV).
- Z is blue. The game reads it. The importer passes it through (`ImportedChannelRemap.NormalXInRedYInAlpha`).

Net normal (a = alpha, r = red, b = blue; T, B = stored tangent and binormal). Measured: `weighted.fx` and `rigid.fx` compute `a*B + r*T + b*N`; `variantmesh.fx` computes `a*B - r*T + b*N`. The importer uses the first form for all three, so X on variant parts deliberately departs from `variantmesh.fx`. Measured: the stored frame follows +U (0.975) and +V (0.938) on single-bone triangles, and 480 of 512 maps have X and Y in the same sense, 12 the opposite, 20 undecided (measured at 1.5 px smoothing along the texture's U and V axes; the test cannot distinguish both axes flipped from neither). Negating X alone would break that relation on most maps; in renders it turns 13 of 14 buttons on the one proof soldier (`Inf_Line_French_Fusiliers`) sunken side to side. Inferred: the current sign is the better reading of most maps. Unknown: what the game shows, and whether its runtime vertex data or shader differs from the shipped files.

Known limitations (OP #1342): the cross-belt's edges look sunken, because its red runs the other way. On the same soldier, 6 of the 14 buttons read raised side to side but sunken top to bottom with the current sign (8 read raised on both axes), cause unknown.

Binding (Implementation, `WarscapeTextureResolver.BindNormal`): a map binds only when the DDS is DXT5 and its alpha is not constant 255. Otherwise the slot is unbound with `normal_map_layout_unmapped`.

Three plain RGB maps have no alpha layout and do not bind: `newwood_normal` (battlefieldprops/textures), `equipment_small_packed_normal` (unitmodels/textures), and `texture2_normal` (variantmodels/equipment). Reading blue instead of reconstructing Z differs by a median below 1 degree on sampled proof textures. The 99th percentile is about 45 degrees on some small parts (Measured).

Sign variation (Measured, height integrability test): 318 building normal maps have the opposite relative X/Y sign (319 at 1.5 px smoothing, 328 unsmoothed). In each title, about 980 normal-mapped rigid models use them (of 3,013 Empire and 3,633 Napoleon), and 3,254 meshes use them. Examples: `american_house03_wall` (X inverted) and `american_house-06_wall02` (Y inverted). Unit maps disagree less often: 2 of 298 Empire, 1 of 64 Napoleon, and 12 of 512 Napoleon variant parts (Measured).

The importer keeps the stored signs. Decision: reproduce what the files say, with no per-texture detection. That the original game lights them the same way is Inferred (section 11, row 47).

Tangent basis (Measured): the renderer takes stored tangents and binormals and never generates them. Mirrored UVs (about 44% of triangles) follow the stored frame. On rigid meshes the binormal agrees with +V on 0.996 of corners in affected meshes and 0.993 in unaffected models.

Weighted meshes (Measured): `.variant_weighted_mesh` stores one tangent (VectorA) and one binormal (VectorB) per vertex, bone-local. `weighted.fx` transforms each by every influence and blends by weight. The importer does the same (Implementation, `WarscapeWeightedModelImporter`). Napoleon variant parts use the first bone only, as `variantmesh.fx` does.

Share of corners where the stored vector agrees with the UV gradient (dot greater than 0.5, Measured):

| Mesh | Tangent | Binormal |
|---|---|---|
| Empire proof soldier | 93.6% | 74.4% |
| Napoleon proof soldier | 87.2% | 83.6% |
| Napoleon plumes | 99.6% | 100% |

On two-bone torso vertices of the French coat, the stored binormal can point against the UV gradient: 43% of front chest triangles in the 1.25 to 1.35 m band (Measured). First bone, weighted blend, second bone, and no transform were tried; none explains it. Observed: some lower lapel buttons shade upside down in renders lit from above and from below. Whether the binormal causes this is Unknown (section 11, row 48, OP #1342).

The equipment library weapon (vertex format 2) has no decoded tangent. Its normal map is not bound and records `normal_map_tangent_missing` (Measured, Implementation `NapoleonSoldierComposer`).

A weighted LOD with no gloss file records `missing_gloss_map`. With no normal file, it records `missing_normal_map` (Implementation, `WarscapeWeightedTextures`).

### 20.2 Gloss maps

Channels (Measured, `weighted.fx` and `variantmesh.fx`): R is specular sharpness, G is specular level, B is the cloth mask, and A is the faction tint mask. `rigid.fx` uses sharpness = R*R and level = G*B.

Only A is bound, for the Empire faction colour (section 20.3). R, G, and B stay unbound and record `gloss_map_unmapped`, because the metallic-roughness renderer has no matching input (Implementation).

Rigid models: gloss maps are not bound (887 Empire and 948 Napoleon referenced textures, Measured). Napoleon weighted soldiers write `gloss_map_unmapped` once per model when any part names a gloss map.

### 20.3 Empire faction colour

- Colour: `factions_tables` `uniform_colour` (Measured). That this column feeds the shader's faction colour input is Inferred.
- Blend (Measured, `weighted.fx`): on linear diffuse c, the result is lerp(c, c * (u/255)^2.2, gloss.a), where u is the colour value on the 0 to 255 scale.
- Scope: soldier parts only. Rigid equipment is untouched.
- `EmpireSoldierComposer.Compose` takes an optional faction (Implementation, `WarscapeFactionTint`).
- Diagnostics (Implementation): `faction_colour_unbound` (no faction given), `faction_colours_missing` (unknown faction or missing table), and `faction_colour_mask_missing` (gloss map does not read).
- The shipped pre-tinted textures under `testdata/euroline/` agree in hue and coat area with the bake, but are lighter, less saturated, and use another UV layout (Measured).
- Exact in-game strength is Unknown (section 11, row 4). One battle screenshot of British `euro_line_infantry`, front view close up, would settle it.

### 20.4 Napoleon tint

The existing rule matches `variantmesh.fx` (Measured). The shipped France line fusiliers unit info picture agrees with mask R, G, and B taking colours 1, 2, and 3 (Measured). How the colours are linearised before the shader is Inferred (section 11, row 24).

### 20.5 32-bit BGRA

A 32-bit DDS with red mask `0x00FF0000` decodes with red and blue swapped into RGBA (Implementation, `ImportedImageDecoder`). `unsupported_dds_bgra` no longer exists. It counted 80 Empire and 83 Napoleon textures before this change (Measured).

The only Empire rigid models with a BGRA texture are the 80 campaign agent icons (Measured). Blind review of the proof renders found no red and blue swap (section 20.8).

### 20.6 Census

Referenced rigid textures (Measured):

| Map | Empire | Napoleon |
|---|---|---|
| Diffuse | 1,068, all bound (77 BGRA) | 1,170, all bound (32 BGRA) |
| Normal | 904: 903 bound, 1 plain RGB | 965: 964 bound, 1 plain RGB |
| Gloss | 887, not bound | 948, not bound |

Rigid census diagnostics (Measured): `gloss_map_unmapped` 13,489 and 14,866; `normal_map_layout_unmapped` 11 and 11; `missing_texture` 61 and 98; `missing_normal_map` 1,052 and 1,177; `unsupported_dds` 0 and 0 (Empire and Napoleon, in that order).

### 20.7 Eyes under the shako brim

The whites that show under the French shako brim are there because the brim crosses the eyes. The textures are correct, and the look is the same without this change (Measured). Why the hat sits there is Unknown (section 11, row 49).

### 20.8 Proof

Scenario: `WarscapeTextureProof`, a built-in TestHarness scenario. `C13E_VARIANT` names the output. One directional light above and to the right, with ambient 0.35. The "without" captures come from commit `cdf858f25` (Measured).

Each variant is byte-identical across two processes (Measured). Captures are prefixed `c13e-20261228T164626` (with) and `c13e-20261228T164701` (without). They are not committed.

Blind review (independent, not automated):

- Preferred the new render for both Empire soldier views, the Napoleon front view, the Napoleon building, and the flag icon.
- Narrowly preferred the old render for both churches (grittier siding and masonry) and for the Napoleon close-up (cup-like lower buttons).
- Found no consistent relief inversion and no red and blue swap.
- Noted, unchanged by this work: the musket lies flat at foot level in the bind pose (section 11, row 50).

### 20.9 Limits

- Normal map signs: section 11, row 47.
- French coat binormal: section 11, row 48.
- Gloss channels R, G, and B are unbound (section 20.2).
- The equipment library weapon normal map is unbound (section 20.1).
- Empire faction colour strength: section 11, row 4.
- Variant part X sign, cross-belt and button shading: section 11, row 51, and section 20.1 (OP #1342).
- `eu_town_education_lvl3_religious.rigid_model` (Napoleon) lacks the same side wall on both side arms: it is absent from the mesh (Measured) and appears authored that way (Inferred). How the game shows it is Unknown.

---

## 21. Soldier equipment (OP #1325)

Implementation: OP #1325. Covers the non-primary theme items of both titles. The primary weapon is described in sections 18.3 and 19.3.

### 21.1 Scope and entry points

- `EmpireSoldierComposer.Compose` (`includeEquipment`) and `NapoleonSoldierComposer.Compose` (`attachEquipment`) resolve the non-primary theme items, attach the carried ones after the primary weapon, and append `#equipped` or `#equipment` to the model name. With the flag off, the output is unchanged.
- `WarscapeEquipment.cs`: the pick record (`WarscapeEquipmentPick`) and the shared rules (`WarscapeEquipmentRules`: pick key, reason codes, carried bones).
- `EmpireEquipmentResolver.cs` and `NapoleonEquipmentResolver.cs`: the name rules and the seeded pick.
- `WarscapeEquipmentAttachment.Attach`: places each item in bone space (section 18.3).
- Proof scenarios: `EmpireEquipmentProofScenario` and `NapoleonEquipmentProofScenario` in the TestHarness. Output names are `c13f-<stamp>-<title>-<topic>`.

### 21.2 Slot and pick rules

Empire:

- Theme slots in `warscape_equipment_themes` name items in `warscape_equipment_items`. An item matches the records `rigid_equip_<item>` followed by digits, ignoring case, that have geometry. There is no fuzzy or prefix matching.
- The pick is `WarscapeVariantSelection.Pick` over the key `equipment:{slot}:{item}`, seeded by seed, unit, and soldier.

Napoleon:

- The unit's theme decides which kinds are drawn (Inferred). The reason: the variant lists the same ammunition box, bag, and flask kinds in all 502 `unit_variant` files with an `equipment_ambient` slot, so the variant alone cannot say which kinds a unit draws, and the theme is the only per-unit source.
- Names come from the variant slot `equipment_<slot>` when it has named choices, otherwise from the library part names.
- Geometry is the part `<name>_lod1`, looked up by exact name in `mesh.variant_part_mesh`, then in `mesh2.variant_part_mesh`. Nothing is substituted. The variant name `rigid_equip_euro_straightsabre01` has no part `rigid_equip_euro_straightsabre01_lod1`; the library holds `rigid_equip_euro_straightsabre_lod1` (Measured), so that entry is unresolved.
- A kind that the variant lists and its theme slot does not draw gets `equipment_choice_not_in_theme`. It is never attached.
- Of the 502 files, 347 also name six backpacks and 155 do not (Measured).
- The theme draws its ambient items on 319 rows (105 units) whose variant has no ambient slot (Measured).
- On 246 rows (88 units) the variant lists ambient names while the unit's themes row has an empty ambient slot. The rows are 44 artillery and 44 cavalry units, none infantry. Nothing is attached for these rows, which is treated as the unit carrying none (Inferred). No lookup fails (Measured).
- For the French line fusiliers (theme `france_musket`), the theme's primary weapon is `euro_musket`, which agrees with the variant's `musket01` to `06`.
- The musket comes from the variant slot `equipment_primary_weapon`. The ambient items come from the theme.
- Whether the game draws an item is Inferred for every item. The known schemas have no probability or condition column (tables without a schema are unchecked), and VRNT stores no weights.
- The French line fusiliers unit info picture shows a backpack behind the collar. A pouch and a flask cannot be judged from the front (reviewer observation, not a measurement).

### 21.3 Bones

- Carried bones: 0 (Hips) and 13 (Spine2). An item on any other bone is not attached and gets `equipment_bone_not_carried`.
- Measured in the bind pose, bones 1, 2, and 3 sit at the world origin. In the musket idle and march clips, Weapon2 (bone 2) is 0.82 to 0.98 m from the body and Weapon3 (bone 3) is 1.3 to 2.0 m.
- Measured: bone 29 is LeftHand and bone 30 is RightHand. Bugles, drumsticks, and flutes carry codes 29 and 30. Those codes name hand bones, not instrument bones.
- Secondary weapons (bone 2) and the defensive items (bone 3) are left off.

| Reason | Meaning |
|---|---|
| `equipment_item_unresolved` | No record or library part matches the item name |
| `equipment_bone_not_carried` | The picked record or part names a bone other than 0 or 13 |
| `equipment_choice_not_in_theme` | Napoleon only: the variant lists a kind that its theme slot does not draw |

### 21.4 Textures

- Empire records: diffuse `equip_diffuse`. Measured (soldier 0, seed 1, all five attached items: musket03, ammobox01, backpack02, bag06, flask03): each has a normal texture bound, and no normal diagnostic is written. Binding follows the rule in section 20.1 (DXT5 with non-constant alpha); the DDS layout itself was not read in this check. Measured: the gloss map is recorded as a property, not bound, and each of the five records writes `gloss_map_unmapped`.
- Napoleon library parts: only the diffuse is bound, `variantmodels/equipment/texture_diffuse.dds` for `mesh` and `texture2_diffuse.dds` for `mesh2`. The two sets also have normal and gloss files. The normal is not bound because the library does not decode tangents, so the diagnostic is `normal_map_tangent_missing`. The gloss map is not bound and reports `gloss_map_unmapped`.
- The `mesh2` texture choice is Inferred from the UV fit: the mesh2 UV islands fit `texture2_diffuse.dds` and not `texture_diffuse.dds`. The code path is `NapoleonEquipmentResolver.TextureStem`.
- Tint: the Empire faction tint is applied to soldier parts before attachment, so equipment is untinted. Installed tests `RigidEquipmentIsNeverTinted` (`EmpireFactionTintInstalledTests`) and `BritainTintReachesSoldierPartsAndLeavesEquipmentUntinted` (`EmpireAnimatedSoldierInstalledTests`) check this. Napoleon equipment is built with no tint.

### 21.5 Census

Choices per item are the number of records (Empire) or library parts (Napoleon) that a theme item matches. Bone codes are those of the matched records or parts. Counts are per item, not per unit.

Empire, theme slots (census of 104 themes rows):

| Slot | Units using | Items | Items resolving | Matches per item | Bone codes |
|---|---|---|---|---|---|
| primary_weapon | 429 | 26 | 20 | 1 to 6 (`euro_musket` 6, `east_musket` 4, `east_sword` 4, `euro_pitchfork` 4) | 1, 2, 3 |
| secondary_weapon | 132 | 10 | 8 | 1 to 4 (`east_sword` 4, `euro_tomahawk` 3, `euro_hanger` 2, `gen_lance` 2) | 2; `gen_lance` 3 |
| defensive | 14 | 2 | 2 | 2 to 3 (`east_shield` 3, `euro_shield` 2) | 3 |
| ambient | 339 | 8 | 8 | 1 to 6 (`euro_backpack` 6, `euro_bag` 6, `euro_ammobox` 5) | 0; `euro_backpack` 13; `gen_quiver` 0 |
| personal | 0 | 0 | n/a | n/a | n/a |

The 8 Empire theme items with no record: `airrifle` (primary), `doublemusket` (primary), `east_cavalrysabre` (primary and secondary; the record is `rigid_equip_east_cavalrysabre` with no number, so the pattern does not match), `east_grenadelauncher` (primary), `horsebow` (primary), `_pike` (primary), `pistol` (secondary; the record is `rigid_equip_gen_pistol`, a different item name), and `club` (referenced by no unit in the theme slots).

Napoleon, theme slots (census of 61 themes rows, 1120 uniforms rows):

| Slot | Units using | Items | Items resolving | Matches per item | Bone codes |
|---|---|---|---|---|---|
| primary_weapon | 326 | 12 | not extracted | the weapon is picked from the variant, not the theme (section 19.2); `euro_musket` has 6 choices | 1 (`euro_musket`) |
| secondary_weapon | 36 | 4 | 2 | `east_sword` 4 parts; `east_cavalrysabre` 1 part; `euro_cavalrysabre` and `euro_straightsabre` have no part (variant names carry `01`, library names do not) | 2 |
| defensive | 0 | 0 | n/a | n/a | n/a |
| ambient | 157 | 10 | 10 | 1 to 3 (`east_bag`, `east_flask`, `east_powderhorn`, `euro_flask`: 3 each; `nap_ammopouch`: 1; five `nap_backpack_*`: 1 each) | 0 (flasks, bags, pouch); 13 (backpacks) |
| personal | 0 | 0 | n/a | n/a | n/a |

Resolved, seed 1, soldier 0, counted per entry (Empire: per unit; Napoleon: per uniforms row):

- Empire: 432 units, 423 bound, 9 not bound (a non-UTF-8 movement fragment). 1248 non-primary entries: 1112 attached (all ambient), 10 unresolved (`east_cavalrysabre` 8, `pistol` 2), and 126 bone not carried (secondary 121: bone 2 118, bone 3 3; defensive 5 on bone 3).
- Napoleon: 1120 uniforms rows, all bound. 3251 entries. Ambient 3120: 1538 attached and 1582 not in theme (ammunition box 490, backpack 334, bag 490, flask 268). Secondary 131: 39 unresolved (`euro_straightsabre` 31, `euro_cavalrysabre` 8), 72 bone not carried, and 20 not in theme (knife 16, hanger 3, handaxe 1).

Defensive reconciliation (Empire). Fourteen units use a defensive slot (13 `east_shield`, 1 `euro_shield`). The census reports 5 defensive entries among bound units, and each bound unit with a defensive item produces one entry. So 9 defensive-using units are not among the bound set (14 less 5). The census does not name those 9 units, so whether they are exactly the 9 units that do not bind is Unknown. The two named failure examples in the compose-failure census (`east_ethnic_swordsmen` and `east_ethnic_swordsmen_fellahin`) are both on the non-UTF-8 fragment; their defensive use was not checked.

Personal and defensive slots:

- Empire: the theme personal slot is empty for all 432 units.
- Napoleon: the theme personal and defensive slots are empty for all 328 units. Of the 3126 `unit_variant` files, 440 have an `equipment_personal` slot, all with named choices. None of the 1058 files referenced by the uniforms rows has one. The composers compose soldier variants only, so personal choices are not attached.

Records or library parts matched by no name: Empire 38 of 134 records; Napoleon 152 of 184 library parts.

### 21.6 Proof

Each title has two runs with byte-identical `hashes.tsv` (Empire 101 lines, Napoleon 99 lines). Empire runs `20261228T224336-empire` and `20261228T224415-empire` use faction britain. Napoleon runs `20261228T222405-napoleon` and `20261228T222444-napoleon` are the Napoleon set. Stamp `20261228T222239-empire` is superseded: it is untinted, and its `items.tsv` equals the britain run.

The squad (soldiers 0 to 5, seed 1) has 6 distinct pick signatures in Empire and 5 in Napoleon.

Per proof item, from `items.tsv` (source metres, item vertex to body triangle, nearest to furthest; bind, idle, march):

| Title | Item | Slot | Bone | Record or part | Texture | Bind | Idle | March |
|---|---|---|---|---|---|---|---|---|
| Empire | euro_musket | primary_weapon | 1 | rigid_equip_euro_musket03 | equip_diffuse | 0.0026 to 1.0984 | 0.0000 to 0.6949 | 0.0000 to 0.6916 |
| Empire | euro_ammobox | ambient | 0 | rigid_equip_euro_ammobox01 | equip_diffuse | 0.0170 to 0.1004 | 0.0172 to 0.1006 | 0.0164 to 0.1014 |
| Empire | euro_backpack | ambient | 13 | rigid_equip_euro_backpack02 | equip_diffuse | 0.0003 to 0.1730 | 0.0003 to 0.1732 | 0.0003 to 0.1747 |
| Empire | euro_bag | ambient | 0 | rigid_equip_euro_bag06 | equip_diffuse | 0.0006 to 0.1296 | 0.0000 to 0.1296 | 0.0000 to 0.1296 |
| Empire | euro_flask | ambient | 0 | rigid_equip_euro_flask03 | equip_diffuse | 0.0024 to 0.0697 | 0.0003 to 0.0704 | 0.0001 to 0.0713 |
| Napoleon | euro_musket | equipment_primary_weapon | 1 | rigid_equip_euro_musket04_lod1 | variantmodels/equipment/texture_diffuse.dds | 0.0010 to 1.0982 | 0.0000 to 0.5845 | 0.0001 to 0.5524 |
| Napoleon | nap_ammopouch | ambient | 0 | rigid_equip_nap_ammopouch_lod1 | variantmodels/equipment/texture2_diffuse.dds | 0.0002 to 0.0577 | 0.0000 to 0.0577 | 0.0000 to 0.0577 |
| Napoleon | nap_backpack_french | ambient | 13 | rigid_equip_nap_backpack_french_lod1 | variantmodels/equipment/texture2_diffuse.dds | 0.0017 to 0.2221 | 0.0013 to 0.2222 | 0.0002 to 0.2231 |

These distances are a regression guard, not proof of placement.

### 21.7 Visual review

A fresh reviewer, not told the expected content, reviewed `20261228T222239-empire` and the Napoleon set `20261228T222405-napoleon`. The britain run is not reviewed again: only coat colours change, and its silhouettes match the untinted set (XOR 0).

Result: no item slides, lags, or detaches in motion. Judged doubtful:

- Empire knapsack: the lower half stands off the back.
- Empire haversack: a corner wedges into the knapsack.
- Empire canteen: crowds the waist box and the musket stock.
- Empire waist box: tilted, with no visible fastening.
- Napoleon small pouch: centred on the lower back, with no visible strap.
- Napoleon backpack: the outer flap pouch projects.
- Both crossbelts (body parts, section 11, row 37).
- Musket: under the soles in bind (section 11, row 50).

### 21.8 Limits

(a) Empire waist box. Measured: ammobox01 stands 12.1 mm clear of the body and ammobox05 stands 11.4 mm clear. Of the `euro_` records measured, ammobox02, ammobox03, and ammobox04 intersect the body, and so do all `euro_backpack`, `euro_bag`, and `euro_flask` records. The `east_` records were not measured.

Authored (Measured): the raw principal axes of ammobox01 are 18.6, 30.0, and 25.9 degrees off the item axes (+Y, +X, +Z). The Hips bind rotation (bone 0) is a 15.4 degree rotation about the model's left axis (local Y stays on engine +Y). It keeps the long axis at 18.6 degrees and moves the other two nearest-axis angles to 20.2 and 11.0 degrees.

Slope sign, front view: the long axis of ammobox01 is 17.3 degrees from horizontal with its left (+Y) end down. The long axis of ammobox05 is 13.1 degrees with its left end up. Both are read from the placed axis vectors.

Side boxes ammobox02 and ammobox03 are authored pitched, about 18.0 and 16.5 degrees from item +X in the raw vertices. After placement their upright axes end 2.9 and 2.4 degrees from vertical.

Conclusion: the tilt is in the raw vertices, and the roll differs per variant. The other items on bone 0 sit correctly: the side boxes are level and the Napoleon pouch is 0.0 degrees in the front view. There is no common rotation error. The front boxes and the pouch keep a forward pitch of about 7 to 10 degrees that the side boxes do not. That the pitch follows the belly and lower back is Inferred.

The Napoleon copy of ammobox01 is vertex-identical to the Empire record and intersects the Napoleon body in bind. No offset is applied.

(b) Overlaps on the drawn Empire soldier (seed 1, soldier 0), depth in mm. Positive values are overlap depths; no offset is applied. The routine returns 500.000 mm for two unit cubes shifted 0.5 m, using 10 mm sample spacing. Soldier pairs use 2 mm spacing.

| Pair | Bind | Idle, min to max | March, min to max | Meshes |
|---|---|---|---|---|
| musket03 / flask03 | 0.000 | 32.522 to 39.574 | 20.143 to 39.659 | musket and flask open (6 boundary edges each): approximate |
| flask03 / ammobox01 | 2.135 | 2.135 | 2.135 | flask open: approximate; both on bone 0, constant over frames |
| backpack02 / bag06 | 10.414 | 5.534 to 11.783 | 11.719 to 18.802 | both closed |

(c) Pre-existing compose failures, unchanged by equipment. Empire: 19 of 432 units fail on the primary weapon (no record), 56 on high-entropy model files, and 9 on a non-UTF-8 fragment. All 19 primary-weapon cases compose with the weapon off. Napoleon: 169 of 1120 uniforms rows fail on the primary weapon part (no `<name>_lod1` in the library). All 169 compose with the weapon off. The whole `Compose` call throws in each failing case.

(d) Draw conditions are Unknown: which carried items the game draws, and under what conditions.

---

## 22. Artillery (OP #1322)

Implementation: [OP #1322](https://projects.reid-corp.com/work_packages/1322). Covers the artillery pieces of both titles: the `.animatable_rigid_model` and `.rigid_model_animation` families, the gun_types unit chain, the intact piece, and the destroyed piece with its FIRE, RETURN_TO_FIRING_POSITION, and destruction clips. Textures bind as in section 20. The embedded and engine clips are read by the section 17 importer.

### 22.1 Scope and entry points

- Readers (`src/Panopticon.FileFormats.Pack/`): `WarscapeAnimatableModelFile` and `WarscapeRigidAnimationFile`. Shared part records: `WarscapeRigidPartRecords`, part type `WarscapeRigidPart`.
- Importers (`src/Panopticon.Simulation/Content/Importing/Warscape/`): `WarscapeAnimatableModelImporter` (format id `WARSCAPE_ANIMATABLE`) and `WarscapeRigidAnimationImporter` (format id `WARSCAPE_RIGID_ANIMATION`). Both are registered in `ExternalFormatFactory`.
- Composer: `WarscapeArtilleryComposer`. `Resolve` binds a unit to its pieces, `Compose` builds the intact piece, `ImportSlot` imports one animation slot, and `ComposeDestruction` builds the destroyed piece with its clip. Records: `WarscapeArtilleryRecords.cs`.
- Census: `EmpireEngineModelInstalledTests` and `NapoleonEngineModelInstalledTests` (Interactive, through `WarscapeEngineModelCensus`).
- Piece tests: `EmpireArtilleryInstalledTests` and `NapoleonArtilleryInstalledTests` (Interactive).
- Proof: built-in scenarios `EmpireArtilleryProof` and `NapoleonArtilleryProof`. Shared core `WarscapeArtilleryProof`, GIFs from `WarscapeArtillerySequence`, text report from `WarscapeArtilleryReport`.

### 22.2 File layouts

Both families share the part records. Each part is read the same way in both.

| Field | Encoding | Meaning | Label |
|---|---|---|---|
| Part count | u32 | Number of part records that follow. `.animatable_rigid_model`: 0 is invalid. `.rigid_model_animation`: 0 is valid and the file is the clip alone | Measured |
| Signature | u32 `0x12345678` | Starts each part. Missing on part 0 gives `NotSupportedException`. Missing on a later part gives `InvalidDataException` | Measured |
| Version | u32, 4 or 5 | Both versions share one layout. Other values give `NotSupportedException` | Measured |
| Mesh body | As section 14.1: strings, float and vector parameters, vertices, indices | Vertices are 80 bytes: position 3, normal 3, uv 2, tangent 3, binormal 3, then 6 trailing floats. No bounds block | Measured |
| Bone index | u32 | Bone the part follows (section 22.3). In `.rigid_model_animation` it is below the clip's bone count | Measured |
| Clip | `.rigid_model_animation` only: the rest of the file | One frame-rate-first `.anim` clip (section 17.1) with 40-byte records. Frame rate is 20 in every file read. Frames equal duration x 20 + 1. The event block is included | Measured |
| End of file | `.animatable_rigid_model`: directly after the last part | Trailing bytes give `InvalidDataException` | Measured |
| Six trailing vertex floats | Consumed, not stored | Meaning Unknown (section 11, row 52). Animatable files show three patterns | Unknown |

### 22.3 Parts, pivots, and time

- Vertices are stored in the space of the part's bone. Parts are rigid, not skinned (Measured).
- Pivot: the bone origin. World equals local times parent world (section 17.5, Measured).
- Live guns: the file has no skeleton. The cannon's bones come from the engine clips: `bone_cannon_base`, `bone_chassis`, `bone_leftwheel`, `bone_rightwheel`, and `bone_barrel` (Measured). The STAND clip's frame 0 is the bind (Inferred; section 11, row 54). Each slot is imported against that bind, not against its own frame 0 (Measured: `WarscapeArtilleryComposer` passes the STAND skeleton to every slot).
- Destruction files: the skeleton is the embedded clip's frame 0, and every bone is a root (Measured). Frame 0 reassembles the intact gun within 0.015 m (Measured on the two proof pieces).
- Time: each frame holds translation and quaternion per bone (section 17.5). FIRE moves the root back 1.528 m. RETURN_TO_FIRING_POSITION (`cannon_anim_finishfire`) moves it from -1.528 m to 0 (Measured).
- Culling: parts follow their bones, so culling bounds follow them (Inferred).

### 22.4 Census

Counts are files (Measured). Reader and import outcomes are separate tallies of the census.

`.animatable_rigid_model`

| Outcome | Empire | Napoleon |
|---|---|---|
| Files | 160 | 95 |
| Read | 158 | 95 |
| Unsupported: no signature (`enginemodels/cannon_test_model`) | 1 | 0 |
| Unsupported: version 1 (`enginemodels/naval_cannon_model`) | 1 | 0 |
| Imported | 158 | 95 |

`.rigid_model_animation`

| Outcome | Empire | Napoleon |
|---|---|---|
| Files | 704 | 782 |
| Reader: read | 698 | 779 |
| Reader: unsupported, version 3 | 6 | 3 |
| Import: imported | 649 | 742 |
| Import: unsupported, ship (`rigidmodels/naval/`) | 51 | 37 |
| Import: unsupported, no geometry (clip only) | 1 | 0 |
| Import: unsupported, version 3 | 2 | 1 |
| Import: failed | 1 | 2 |

The Empire clip-only file is `enginemodels/field_cannon_24lb_destruction`. It has no parts, so it has no signature at offset 4. That is the 704 against 703 difference in section 9 (Measured).

Failed files (Measured):

- Empire: `rigidmodels/buildings/indian_hut04/indian_hut04_piece01_destruct01_anim.rigid_model_animation`. Non-unit quaternion, length 0.797, frame 14, bone 15.
- Napoleon: `rigidmodels/campaignbuildings/buildings/eu/eu_rtimber2_timber_lumber_mill.rigid_model_animation` (duplicate bone names after canonicalization) and `rigidmodels/campaignbuildings/buildings/ott/ott_rgold1_gold_mine.rigid_model_animation` (zero quaternion, frame 219, bone 21).

### 22.5 References and unit chain

References (Measured). Only `warscape_animated_lod` names either family by filename.

| Reference | Empire | Napoleon |
|---|---|---|
| Distinct `.animatable_rigid_model` named | 151 (9 files unreferenced) | 93 (2 unreferenced) |
| Distinct `.rigid_model_animation` named | 653 (2 missing from the packs; 53 files unreferenced) | 753 (2 missing; 31 unreferenced) |

Gun types (Measured): `gun_types` has 52 Empire rows and 62 Napoleon rows. Every model resolves to animatable files and every `destruction_animation` to a `.rigid_model_animation`. Buildings also use `.rigid_model_animation`. No projectile table names a file of either family (Measured). Some projectile table strings, such as `rocket` and `mortar`, equal model keys. Whether they select a model is Unknown.

Animation tables by gun type, Empire / Napoleon rows (Measured): `engine_cannon` 24 / 36, `engine_naval_cannon` 18 / 17, `engine_mortar` 5 / 2, `engine_rocket` 4 / 7, `engine_puckle` 1 / 0.

Chain, as resolved by `WarscapeArtilleryComposer` (Measured):

1. `units.key` = `unit_stats_land.key`.
2. `unit_stats_land.gun_type` selects the `gun_types` row.
3. `gun_types.model` selects the `warscape_animated` row. Its `texture_filename_base` is the texture directory.
4. `warscape_animated_lod` rows whose `animated` is the model, ordered by `filename`. LOD 1 is the first (Inferred; section 11, row 55).
5. `gun_types.gun_animations_table` selects a table in `animation_tables.txt`. Slots STAND (required), FIRE, RETURN_TO_FIRING_POSITION, and STEP_FORWARD (optional).
6. `gun_types.destruction_animation` selects a `warscape_animated` row with its own texture directory and LOD rows. Its first LOD must be a `.rigid_model_animation`.

A missing row or file gives a reason, not an exception. The gun_types table is read by the composer, not by `WarscapeTables`, so content without it still loads.

```mermaid
flowchart LR
  units["units row, key"] --> stats["unit_stats_land row, gun_type"]
  stats --> gun["gun_types row"]
  gun -->|"model"| model["warscape_animated row"]
  model -->|"texture_filename_base"| tex["intact texture directory"]
  model --> lods["warscape_animated_lod rows, LOD 1 first by filename"]
  gun -->|"gun_animations_table"| table["animation_tables.txt table"]
  table --> stand["STAND frame 0 bind, with FIRE, RETURN_TO_FIRING_POSITION, STEP_FORWARD"]
  lods --> intact["Compose: animatable part records on the STAND skeleton"]
  stand --> intact
  stand --> slots["ImportSlot: each clip against the STAND skeleton"]
  gun -->|"destruction_animation"| destr["warscape_animated row, destruction"]
  destr -->|"texture_filename_base"| dtex["destruction texture directory"]
  destr --> dlods["warscape_animated_lod rows, first LOD must be rigid_model_animation"]
  dlods --> destroyed["ComposeDestruction: part records, embedded clip frame 0 as skeleton"]
```

Proof units (Measured):

- Empire: unit `12_lber_land_cannon`, gun `cannon_12_pounder`, model `Field_Cannon_12lb`, textures `EngineModels/Textures`.
- Napoleon: unit `Art_Foot_French_12_lber`, gun `cannon_12_pounder_France`, model `Field_Cannon_12lb_France`, textures `EngineModels/Textures_France`.

The model file is shared by both factions. The texture directory selects the faction set: the French carriage is painted olive green and the black iron reads grey (visual observation in the proof renders).

Attachments seen but not built (Measured): `unit_stats_land` `ammo_caisson_model` names the limber (`limber_model`); `gun_types` `equipment_table` names crew equipment, and `unit_stats_land` `man_animations_table` names crew clips under `animations/men/artillery/`; the FIRE clip carries `FIRE_POSITION` and `FUSE_POSITION` events for firing effects; horses and unit composition.

### 22.6 Textures

- Diffuse and normal bind under the section 20 rules. Gloss does not bind (`gloss_map_unmapped`, section 20.2) (Measured).
- The texture directory of the intact piece is the model row's `texture_filename_base`. The destroyed piece uses the destruction row's (Measured; section 22.5).

### 22.7 Proof

Command, with each title's install alone:

```sh
CNC_GENERALS_PATH='<Generals install>' \
EMPIRE_TOTAL_WAR_PATH='<Empire install>' \
dotnet run --project src/Panopticon.Tools.TestHarness --no-build -- --headless --built-in-scenario EmpireArtilleryProof
```

Use `NapoleonArtilleryProof` with `NAPOLEON_TOTAL_WAR_PATH` in place of the Empire variable. Setting the other title's variable gives setup error 1.

Output: `artifacts/proofs/c13g/<stamp>-<title>/`, with files `c13g-<stamp>-<title>-<subject>` and GIF frames under `frames/`.

Topics (both titles, Measured). Each file is `c13g-<stamp>-<title>-<slug>` with `.png` for stills and `.gif` for GIFs. The report is `c13g-<stamp>-<title>-report.txt`:

- Intact stills: `front`, `side`, `three-quarter`, `closeup-barrel`.
- FIRE stills: `fire-first`, `fire-middle`, `fire-last`. GIF `fire-return`: FIRE then RETURN_TO_FIRING_POSITION on a fixed side camera.
- Destruction stills: `destruction-first`, `destruction-middle`, `destruction-last`. GIF `destruction`.
- Scale capture: `scale-beside-generals-ranger`.

Two runs in separate processes are byte-identical. The Empire set is 143 files and the Napoleon set is 103 (Measured). Evidence stamps in the screenshot directory: file prefixes `c13g-20261229T002800-empire-` and `c13g-20261229T002902-napoleon-`.

Source dimensions from the STAND pose, in source metres (Measured):

| Measure | Empire | Napoleon |
|---|---|---|
| Length | 3.564 | 3.731 |
| Width | 1.444 | 1.535 |
| Height | 1.499 | 1.501 |
| Wheel diameter | 1.499 | 1.498 |
| Lowest point | 0.0016 | 0.0011 to 0.0044 |

The dimensions are plausible for a real 12-pounder with a wheel near 1.5 m (Inferred). The 2.474 engine units per metre are applied only in the proof (Inferred; section 14.2). The importer applies no scale.

Interactive piece tests (Interactive): `ProofPieceResolvesItsChainAndComposesOnTheStandBind`, `FireClipMovesTheRootBackAboutOneAndAHalfMetres`, `ReturnClipBindsToTheStandFrameZero`, and `DestroyedPieceFrameZeroMatchesTheIntactBounds`, in each title's artillery test class.

An independent visual review, given no expected content, found no defect in assembly, texture orientation, winding, or motion. Its doubts are in section 22.8.

### 22.8 Limits

- Trailing vertex floats are Unknown (section 11, row 52). Layouts of versions 1 and 3 are Unknown (row 53).
- STAND as the bind for every clip is Inferred (row 54). LOD order is Inferred (row 55).
- Exact ground contact cannot be judged from pictures. The measured lows are in section 22.7.
- Destruction wreck support and overlap in the last frames cannot be judged from the low camera. Keys are authored and unmodified (row 56).
- No rear or underside view was captured. Fracture-face capping is unverified.
- The destruction GIFs jump back to intact at the loop restart (visual review).
- The close-up clips the near wheel (visual review).
- STEP_FORWARD is bound but not captured (Measured).
- The naval cannon, mortar, rocket, and puckle rigs are imported by the census but not composed or proven (Measured).
- `ImportModel` on an `.animatable_rigid_model` without a skeleton uses placeholder bones `part_bone_N` and reports `engine_skeleton_not_bound`. The intact piece is built by `Compose`, not by this path (Measured).
- One Napoleon naval destruction file holds a non-finite vertex. The ship rule excludes it (Measured).
- Failed files are listed in section 22.4. Attachments not built are listed in section 22.5.
