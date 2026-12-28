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

C13b supports `.rigid_model` meshes and their DDS materials through C1 and C3 (section 14, implemented under OP #1199). Empire `.variant_weighted_mesh` soldier meshes are not yet supported (OP #1202).

C13c supports Napoleon soldier composition from `.unit_variant` (VRNT version 0) and `.variant_part_mesh` (VMPF version 0).

C13d supports `.anim` clips as C1 channels, bound through C2, for the proof units.

Out of scope for this document: mesh, clip, and material decoding, and captures. Format census entries are counted, not decoded. Each phase owns its decoder details.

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

Inferred:

- Texture suffixes `_diffuse`, `_normal`, and `_gloss_map` apply to `texture_filename_base`.
- Napoleon: `variantmodels/units/<uniforms.filename>.soldier.unit_variant`, where the filename comes from `uniforms` by unit and faction.
- `.variant_part_mesh` extension and texture suffixes, including `[NN]` indices and `_colour_mask`, apply to VRNT paths.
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
- That the game draws the `unit_variant` parts is Inferred.

---

## 8. Phases

Phase ticket: [OP #1192](https://projects.reid-corp.com/work_packages/1192).

| Phase | Tickets | Scope | Depends on |
|---|---|---|---|
| C13a | [OP #1198](https://projects.reid-corp.com/work_packages/1198), [OP #1200](https://projects.reid-corp.com/work_packages/1200) | PFH0 packs and precedence (sections 3, 4), DB tables and text grammar (section 5), unit bindings (section 6) | C1 |
| C13b | [OP #1199](https://projects.reid-corp.com/work_packages/1199), [OP #1202](https://projects.reid-corp.com/work_packages/1202) | `.rigid_model` meshes and DDS materials (#1199); Empire `.variant_weighted_mesh` soldier meshes (#1202) | C13a, C3 |
| C13c | [OP #1203](https://projects.reid-corp.com/work_packages/1203) | Napoleon soldier composition from VRNT version 0 and VMPF version 0 | C13b |
| C13d | [OP #1201](https://projects.reid-corp.com/work_packages/1201), [OP #1204](https://projects.reid-corp.com/work_packages/1204), [OP #1205](https://projects.reid-corp.com/work_packages/1205) | `.anim` clips (#1201); Empire animated proof (#1204); Napoleon animated proof (#1205) | C13a-C13c, C2 |

---

## 9. Format census

Counts are effective entries. They are counted, not decoded (Measured).

| Format | Header | Empire | Napoleon |
|---|---|---|---|
| `.rigid_model` | u32 mesh count (section 14.1), range 1 to 41; value 1 in 1,763 (Empire) and 2,299 (Napoleon) entries; then `0x12345678` | 4,102 (4,097 with magic) | 4,796 (4,791 with magic) |
| `.variant_weighted_mesh` | `0x12345678`, then u32 1 | 1,261 (1,014 with magic, 247 without; the no-magic meaning is Unknown) | 286 (268 with magic, 18 without) |
| `.variant_part_mesh` | `VMPF`, u32 0 | 0 | 299 |
| `.unit_variant` | `VRNT`, u32 0 | 0 | 3,126 |
| `.anim` | first f32 20.0 | 3,788 | 3,814 |
| `.atlas` | u32 1, u32 0 | 0 | 304 |
| `.rigid_model_animation` | u32, then `0x12345678` | 704 (703 with magic) | 782 (782 with magic) |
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

---

## 11. Unknowns

| # | Question | Provisional behaviour | Settled by |
|---|---|---|---|
| 1 | Resolved: the `.rigid_model` leading u32 is the mesh count (section 14.1) | Not applicable | Exact byte consumption of every v4 and v5 file (Measured) |
| 2 | Meaning of weighted meshes without the `0x12345678` magic (247 Empire, 18 Napoleon) | Not decided | C13b proof |
| 3 | Which Napoleon mesh path the game draws | Not decided | C13c proof capture |
| 4 | Empire faction texture selection | Not decided | C13b proof capture |
| 5 | `.anim` body layout | Header census only (first f32 20.0) | C13d |
| 6 | Mapping of equipment names to model files | Names only | C13c |
| 7 | Engine confirmation of override order, idle and march selection, and the movie pack tie-break | Rules in sections 4 and 6 are Inferred | Engine evidence or a capture |
| 8 | Meaning of the six trailing floats of each rigid vertex | Consumed, not stored | A decoded use in a later phase |
| 9 | Meaning of the fourth string of each rigid mesh (usually empty; sometimes ambient-occlusion names or `test_white`) | Kept as `UnknownName`, not used | A render check of ambient-occlusion use |
| 10 | Layouts of `.rigid_model` versions 1 to 3 (50 Empire and 32 Napoleon non-naval files) | Rejected with `NotSupportedException` | Sample reads of those files |
| 11 | Gloss map meaning (green as specular intensity and blue as a tint mask, Inferred) | Recorded, not bound | A capture with and without a gloss rule |
| 12 | Normal map channel remap for X in red and Y in alpha (Measured on samples) | Recorded, not bound; no existing C3 remap fits | A C3 channel remap, outside C13b |
| 13 | Red and blue order of 32-bit BGRA DDS in the C3 upload | Not bound; `unsupported_dds_bgra` diagnostic | A decoder fix, outside C13b |
| 14 | Handedness of rigid models: source left-handed Y up, engine `(z, -x, y)` | Measured: the signpost painting renders with its source texture's orientation (row 16); `Shogun2AxisSystem` applied | Resolved for rigid models; skeleton check under OP #1202 remains for weighted meshes |
| 15 | Source units as metres (Inferred) and the 2.474 units per metre proof calibration (Inferred) | The importer applies no scale | A measured reference object |
| 16 | Resolved: the painted board in the `WarscapeStaticProof` signpost render matches `signpost_diffuse.dds` in orientation, unmirrored and upright | Measured by comparison with the source texture | Not open |
| 17 | Cause of the vertex fault in `south_euro_townhall_piece01_destruct03_lod01.rigid_model` | Failed with `InvalidDataException` | Origin of the source file (Inferred to be corrupt data) |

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
          Resolver-->>Converter: Supported, Unsupported, or UnsupportedBgra
        end
        Importer-->>Caller: ImportedModel with one sub-object per record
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
  - proof: `src/Panopticon.Tools.TestHarness/WarscapeStaticProofScenario.cs`.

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

Only the diffuse slot is bound. Name resolution is case-insensitive (Implementation, `WarscapeTextureResolver`):

1. A name with a path separator: that path, then the path with `.dds` appended.
2. A bare name: the model directory, then `textures` and `aaa_textures` under it, then the same three under each ancestor up to the pack root, nearest first.
3. Fallback for any name not resolved above: every `.dds` file, matched by base name. One match wins. Several matches: the one sharing the longest directory prefix with the model. A tie leaves the name unresolved.

The base-name index is built once per importer instance. Each DDS is probed once with `DdsFile.FromStream`. DXT1, DXT3, and DXT5 bind. Unreadable formats and 32-bit uncompressed files with red mask `0x00FF0000` do not bind.

Diagnostics use status `ImportedWithDiagnostics`. The reason is the diagnostic code, and the detail is in `Slot`. Counts are diagnostic entries from the installed census (Measured).

| Reason | Condition | Empire | Napoleon |
|---|---|---|---|
| `missing_texture` | Diffuse name empty or unresolved; no base colour | 61 | 98 |
| `unsupported_dds` | DDS unreadable, or luminance, FourCC 36, 24-bit, BC7, or another format the decoder does not take | 0 | 0 |
| `unsupported_dds_bgra` | 32-bit uncompressed DDS with red mask `0x00FF0000` | 80 | 83 |
| `normal_map_layout_unmapped` | Normal name present; recorded, not bound | 13,489 | 14,866 |
| `gloss_map_unmapped` | Gloss name present; recorded, not bound | 13,489 | 14,866 |
| `mesh_has_no_geometry` | Record with no vertices or indices | 0 | 0 |

Normal maps (Measured on sampled textures): X in red, Y in alpha, green 0 (DXT5). No existing C3 channel remap fits (Reference: `ImportedChannelRemap`). The name is kept in the material property `WarscapeNormal`, and the slot is not bound.

Gloss maps are kept in `WarscapeGloss` and not bound. Green looks like specular intensity and blue like a tint mask (Inferred). No tint rule is applied.

32-bit BGRA DDS: the C3 upload swaps red and blue for this layout (Reference: the existing C3 path, which C13b does not change). The decoder is not fixed here.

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

A title whose variable is unset is skipped. With no title configured the run exits 1. A missing diffuse, a failed import or materialization, or an existing output file exits 5. Measured: two runs produced identical PNG bytes. The painted board matches its source texture in orientation, unmirrored and upright (Measured; section 11, row 16).

### 14.7 Source geometry notes

- Measured, source data: the musket mesh of `nsc_crate_of_muskets` has 87 vertices reaching up to 0.064 below the crate base (source y = -0.064, against -0.001 for the base). Two musket ends therefore show under the crate in the proof renders. The importer does not clamp them, since the stored data is the source.
- Independent visual review of the proof renders found no other geometry defect (review, not automated).
- The signpost's blank face is the empty-frame region of the source atlas (Measured by inspection of `signpost_diffuse.dds`).
