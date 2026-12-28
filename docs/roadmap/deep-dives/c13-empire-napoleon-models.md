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

C13b supports `.rigid_model` meshes, DDS materials, and Empire `.variant_weighted_mesh` soldier meshes through C1 and C3.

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
| `.rigid_model` | u32 leading value, range 1 to 41, meaning Unknown; value 1 in 1,763 (Empire) and 2,299 (Napoleon) entries; then `0x12345678` | 4,102 (4,097 with magic) | 4,796 (4,791 with magic) |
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
| 1 | Meaning of the `.rigid_model` leading u32 (1 to 41) | Not interpreted | A decoded use of the field in C13b |
| 2 | Meaning of weighted meshes without the `0x12345678` magic (247 Empire, 18 Napoleon) | Not decided | C13b proof |
| 3 | Which Napoleon mesh path the game draws | Not decided | C13c proof capture |
| 4 | Empire faction texture selection | Not decided | C13b proof capture |
| 5 | `.anim` body layout | Header census only (first f32 20.0) | C13d |
| 6 | Mapping of equipment names to model files | Names only | C13c |
| 7 | Engine confirmation of override order, idle and march selection, and the movie pack tie-break | Rules in sections 4 and 6 are Inferred | Engine evidence or a capture |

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

---

## 13. Sources

- Operator-supplied Empire and Napoleon installs (Measured). No payload is committed.
- RPFM rpfm-schemas (MIT) at commit `342e5aba0b09c0175b0c7c54ae302df97d7a86bf`: `schema_emp.ron`, `schema_nap.ron` (Reference). Attribution: `src/Panopticon.FileFormats.Pack/RPFM-NOTICE.md`.
- Repository code paths, checked in this pass:
  - `src/Panopticon.FileFormats.Pack/PackFile.cs`, `PackLoadOrder.cs`, `DbSchema.cs`, `EmpireDbSchema.cs`, `NapoleonDbSchema.cs`, `PackDiagnostic.cs`;
  - `src/Panopticon.IO/PackFileSystem.cs` (base-type convention);
  - `src/Panopticon.FileFormats.Shogun2/VrntFile.cs`, `AnimationTableSet.cs`, `FragmentFile.cs`, `AnimationTextDialect.cs`;
  - `src/Panopticon.Simulation/Content/Importing/Warscape/` (`WarscapeUnitResolver.cs`, `WarscapeTables.cs`, `WarscapeSchemas.cs`, `WarscapeVariantBinder.cs`, `WarscapeAnimationBinder.cs`, `BindingOutcome.cs`).
