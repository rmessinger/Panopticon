# H1-H2: Map storage audit

> Part of [Track H](../track-h-storage-formats.md), phase H1 (format audit). Implementation plan: [track-h-h1-h3-map-storage.md](../implementation/track-h-h1-h3-map-storage.md).
>
> Audience: human + agent.

## Scope and ownership

This audit records the legacy `.map` container, its 29 top-level sections, and the code that reads and writes them. It states current behavior with file:line citations at base commit `bc908cf`. It makes no format decision. Options are tracked in [WI-H1-02](https://projects.reid-corp.com/work_packages/619).

Code location: `src/Panopticon.Simulation/Data/Map/`, plus `SidesList` (`Logic/Map/SidesList.cs`) and the Scb reader (`Data/Scb/`). In tables, a bare file name is relative to `src/Panopticon.Simulation/Data/Map/`. Other paths are relative to `src/Panopticon.Simulation/`. Line numbers refer to base `bc908cf`.

## Legacy container

| Element | Behavior | Citation |
|---|---|---|
| Uncompressed FourCc | `CkMp`. The reader backs up 4 bytes so `Parse` reads it again. | MapFile.cs:20, :115-118 |
| RefPack FourCc | `EAR\0`. Reads a u32 size, then wraps the stream in `RefPackStream`. | MapFile.cs:121-125 |
| Zlib FourCc | `ZL5\0`. Reads a u32 size and checks header bytes `0x78 0x9C`. Decompresses fully into a `MemoryStream`. | MapFile.cs:129-150 |
| Other FourCc | Throws `NotSupportedException`. | MapFile.cs:152-153 |
| Post-decompress check | `Parse` requires `CkMp` after decompression and throws `InvalidDataException` otherwise. | MapFile.cs:157-167 |
| Name table | u32 count, then `count` pairs of length-prefixed string and u32 index. Indices run from count down to 1. Each index must equal its expected value. | AssetNameCollection.cs:19-38 (check :29-31) |
| Name lookup | Section headers reference names by u32 index. An unknown index throws `ArgumentException`. | AssetNameCollection.cs:46-52 |
| Parse context | Stack of end positions. The root `MapFile` entry pushes the stream length. | MapParseContext.cs:5-27; MapFile.cs:281 |
| Section header | u16 version, u32 data size, payload. End position is the payload start plus the size. | Asset.cs:14-23 |
| Section end check | Reader position must equal the end position after parsing. Otherwise throws `InvalidDataException`. | Asset.cs:33-36 |
| Section loop | Reads until the current end position. Reads a u32 index per section and dispatches by name. | Asset.cs:41-51 |
| Unknown section name | Throws `NotImplementedException`. | MapFile.cs:403-404 |
| Write container | Always uncompressed. Writes `CkMp`, then the name table, then sections. | MapFile.cs:413-421 (comment :416) |
| Write passes | Pass one writes to `BinaryWriter.Null` to collect names. Indices are assigned on first use. Pass two writes the name table and the sections. | MapFile.cs:423-436; AssetNameCollection.cs:54-63 |
| Name table write | Written with indices in descending order. | AssetNameCollection.cs:65-76 |
| Section write | `WriteAssetTo` writes the version, a placeholder size, the payload, then back-patches the size. | Asset.cs:59-79 |
| Section write order | Fixed order in `WriteMapDataTo`, independent of read order. | MapFile.cs:438-592 |

## Dataflow

Load path, from stream to parsed `MapFile`. The write path is the reverse of the table rows under "Write" in the container table, with two passes and back-patched section sizes.

```mermaid
flowchart TD
    A[Stream] --> B[Decompress by FourCc]
    B --> C[Check CkMp]
    C --> D[Read asset name table]
    D --> E[Loop over sections to root end]
    E --> F[Read u32 name index]
    F --> G[Dispatch by name to section Parse]
    G --> H[Read u16 version and u32 size]
    H --> I[Check reader at end position]
    I --> E
```

## Section inventory

All 29 top-level section classes call `ParseAsset` and `WriteAssetTo`. The Gate column is the `[AddedIn]` attribute on the `MapFile` property (MapFile.cs:22-98). 21 properties carry the attribute and 8 do not. Version handling lists the version comparisons in the section file and its nested types under `Data/Map/`. "None found" means no numeric version comparison in those files. Rows are in dispatch order.

| # | Section | File | Parse | WriteTo | Gate | Version handling |
|---|---|---|---|---|---|---|
| 1 | AssetList | AssetList.cs | :12 | :31 | Cnc3 | None found |
| 2 | GlobalVersion | GlobalVersion.cs | :10 | :15 | Ra3 | None found |
| 3 | HeightMapData | HeightMapData.cs | :78 | :128 | none | 16-bit elevations when version >= 5 (:112; WriteTo :150). Border Parse and WriteTo branch on version >= 6 (:184, :208). |
| 4 | BlendTileData | BlendTileData.cs | :170 | :356 | none | Thresholds 6, 7, 10, 11, 14, 15, 16, 17, 24, 25 in Parse (:174-253) and WriteTo (:369-412). |
| 5 | WorldInfo | WorldInfo.cs | :18 | :29 | none | None found |
| 6 | MPPositionList | MPPositionList.cs | :12 | :35 | Bfme | Element MPPositionInfo: version > 0 (MPPositionInfo.cs:27, :35, :55, :62) |
| 7 | SidesList | Logic/Map/SidesList.cs | :86 | :171 | none | Parse :93 (>= 6), :106 (>= 5), :118 (>= 2). WriteTo :175 (>= 6), :187 (>= 5). Writes version 3 (:61). |
| 8 | LibraryMapLists | LibraryMapLists.cs | :12 | :35 | Bfme | None found |
| 9 | Teams | Teams.cs | :12 | :31 | Bfme | None found |
| 10 | PlayerScriptsList | PlayerScriptsList.cs | :13 | :36 | Bfme | None found |
| 11 | BuildLists | BuildLists.cs | :12 | :31 | Bfme | Nested BuildList field set chosen by (version, mapHasAssetList) at BuildList.cs:66-74 |
| 12 | ObjectsList | ObjectsList.cs | :29 | :52 | none | None found |
| 13 | PolygonTriggers | PolygonTriggers.cs | :16 | :49 | none | Parse branch version == 1 at :36. Element PolygonTrigger takes version (Logic/Map/PolygonTrigger.cs:86, :203). |
| 14 | TriggerAreas | TriggerAreas.cs | :12 | :31 | Bfme2 | None found |
| 15 | GlobalWaterSettings | GlobalWaterSettings.cs | :15 | :27 | Cnc3 | None found |
| 16 | FogSettings | FogSettings.cs | :13 | :26 | Cnc3 | None found |
| 17 | MissionHotSpots | MissionHotSpots.cs | :12 | :31 | Ra3 | None found |
| 18 | MissionObjectives | MissionObjectives.cs | :12 | :31 | Ra3 | None found |
| 19 | StandingWaterAreas | StandingWaterAreas.cs | :12 | :31 | Bfme2 | None found |
| 20 | RiverAreas | RiverAreas.cs | :12 | :31 | Bfme2 | Element RiverArea: version >= 3 (RiverArea.cs:58, :92) |
| 21 | StandingWaveAreas | StandingWaveAreas.cs | :12 | :31 | Bfme2 | Element StandingWaveArea: thresholds 2, 3, 4 (StandingWaveArea.cs:61, :74, :80; WriteTo :104, :117, :123) |
| 22 | GlobalLighting | GlobalLighting.cs | :84 | :133 | none | Parse branches at :101, :108, :115 (band 7 to 10, 12, 8). WriteTo at :146, :151, :157. Version 6 assigned at :44 and :72. |
| 23 | PostEffectsChunk | PostEffectsChunk.cs | :12 | :34 | Bfme2 | Version >= 2 at :16 and :38. Element PostEffect: >= 2 (PostEffect.cs:30, :52). |
| 24 | EnvironmentData | EnvironmentData.cs | :24 | :59 | Bfme | Parse :30 (>= 3), :36 (< 5), :44 (>= 4), :50 (>= 6, and position before end). WriteTo :63, :69, :77, :82. |
| 25 | NamedCameras | NamedCameras.cs | :11 | :30 | Bfme | None found |
| 26 | CameraAnimationList | CameraAnimationList.cs | :12 | :31 | Bfme2 | None found |
| 27 | CastleTemplates | CastleTemplates.cs | :16 | :45 | Bfme | None at section level. Element CastleTemplate: >= 4 (CastleTemplate.cs:28, :44) |
| 28 | WaypointsList | WaypointsList.cs | :17 | :36 | none | None found |
| 29 | SkyboxSettings | SkyboxSettings.cs | :16 | :27 | Bfme | None found |

Sections written without a null check (MapFile.cs:452-459, :467-468, :494-495, :551-552, :584-585) are HeightMapData, BlendTileData, WorldInfo, SidesList, ObjectsList, GlobalLighting, and WaypointsList. Every other section is written only when its property is non-null.

### Composition

Relations use cardinality 0..1 because the write path null-guards most section properties (MapFile.cs:438-592).

```mermaid
classDiagram
    MapFile *-- "0..1" AssetList
    MapFile *-- "0..1" GlobalVersion
    MapFile *-- "0..1" HeightMapData
    MapFile *-- "0..1" BlendTileData
    MapFile *-- "0..1" WorldInfo
    MapFile *-- "0..1" MPPositionList
    MapFile *-- "0..1" SidesList
    MapFile *-- "0..1" LibraryMapLists
    MapFile *-- "0..1" Teams
    MapFile *-- "0..1" PlayerScriptsList
    MapFile *-- "0..1" BuildLists
    MapFile *-- "0..1" ObjectsList
    MapFile *-- "0..1" PolygonTriggers
    MapFile *-- "0..1" TriggerAreas
    MapFile *-- "0..1" GlobalWaterSettings
    MapFile *-- "0..1" FogSettings
    MapFile *-- "0..1" MissionHotSpots
    MapFile *-- "0..1" MissionObjectives
    MapFile *-- "0..1" StandingWaterAreas
    MapFile *-- "0..1" RiverAreas
    MapFile *-- "0..1" StandingWaveAreas
    MapFile *-- "0..1" GlobalLighting
    MapFile *-- "0..1" PostEffectsChunk
    MapFile *-- "0..1" EnvironmentData
    MapFile *-- "0..1" NamedCameras
    MapFile *-- "0..1" CameraAnimationList
    MapFile *-- "0..1" CastleTemplates
    MapFile *-- "0..1" WaypointsList
    MapFile *-- "0..1" SkyboxSettings
```

## Nested types

| Type | File | Parse | WriteTo | Version handling |
|---|---|---|---|---|
| AssetListItem | AssetList.cs | :51 | :60 | None found |
| BlendDescription | BlendDescription.cs | :30 | :105 | One active throw at :56. Commented-out throws at :50 and :79. |
| BlendTileTexture | BlendTileTexture.cs | :43 | :72 | None found |
| CameraAnimation | CameraAnimation.cs | :15 | :46 (abstract :59) | None found |
| CameraAnimationFrame | CameraAnimationFrame.cs | :13 (generic), :48, :77, :104 | :33 (generic), :60, :89, :112 | None found |
| CastlePerimeter | CastlePerimeter.cs | :12 | :33 | Takes version. No branch found. |
| CastlePerimeterPoint | CastlePerimeterPoint.cs | :11 | :33 | Takes version. No branch found. |
| CastleTemplate | CastleTemplate.cs | :18 | :37 | >= 4 at :28, :44 |
| CliffTextureMapping | CliffTextureMapping.cs | :19 | :34 | None found |
| BuildList | BuildList.cs | :18 | :45 | Field set by GetBuildListInfoFields at :66-74 |
| GlobalLight | GlobalLight.cs | :21 | :31 | None found |
| GlobalLightingConfiguration | GlobalLightingConfiguration.cs | :52 | :95 | Thresholds 7 and 10 at :58-62, :70-74, :82-86, :99-103, :111-115 |
| HeightMapBorder | HeightMapData.cs | :182 | :206 | >= 6 at :184, :208 |
| LibraryMaps | LibraryMaps.cs | :12 | :29 | None found |
| MapColorArgb | MapColorArgb.cs | :21 | :33 | None found |
| MapObject | MapObject.cs | :38 | :53 | None found |
| MissionHotSpot | MissionHotSpot.cs | :14 | :24 | None found |
| MissionObjective | MissionObjective.cs | :16 | :28 | None found |
| MPPositionInfo | MPPositionInfo.cs | :17 | :48 | > 0 at :27, :35, :55, :62 |
| NamedCamera | NamedCamera.cs | :19 | :34 | None found |
| PostEffect | PostEffect.cs | :20 | :48 | >= 2 at :30, :52 |
| PostEffectParameter | PostEffect.cs | :75 | :108 | None found |
| Player | Player.cs | :148 | :165 | Field set by GetBuildListInfoFields at :181-185 |
| RiverArea | RiverArea.cs | :33 | :76 | >= 3 at :58, :92 |
| ScriptList | Scripting/ScriptList.cs | :63 | :100 | Not audited |
| ScriptTeams | Data/Scb/ScriptTeams.cs | :13 | :31 | Not audited. Scb format. |
| StandingWaterArea | StandingWaterArea.cs | :26 | :54 | None found |
| StandingWaveArea | StandingWaveArea.cs | :36 | :88 | < 3, == 2, >= 4 at :61, :74, :80. WriteTo :104, :117, :123. |
| Team | Team.cs | :404 | :409 | None found |
| TriggerArea | TriggerArea.cs | :14 | :45 | None found |
| WaypointPath | WaypointPath.cs | :10 | :19 | None found |

## Readers, writers, and consumers

### Readers and writers

| Caller | Location | Operation |
|---|---|---|
| WorldBuilder startup | src/Panopticon.Tools.WorldBuilder.Avalonia/Program.cs:60 | Read: `MapFile.FromStream` |
| WorldBuilder main window | src/Panopticon.Tools.WorldBuilder.Avalonia/MainWindow.cs:608 | Read: `MapFile.FromStream` |
| WorldBuilder save | src/Panopticon.Tools.WorldBuilder.Core/EditorMap.cs:61-63 | Write: `MapFile.WriteTo` |
| New map | src/Panopticon.Tools.WorldBuilder.Core/NewMapFactory.cs:41 | Create: `MapFile.CreateEmpty` |
| Generated preview | src/Panopticon.Geospatial.Preview/GeneratedMapPreviewBuilder.cs:115 | Create: `MapFile.CreateFromHeights` |
| Geo import preview | src/Panopticon.Tools.GeoImport/PreviewMapTransaction.cs:198 | Write: `WriteTo` |
| User map cache | src/Panopticon.Simulation/Data/Map/UserMapCache.cs:123-130 | Read: `FromFileSystemEntry`, then HeightMapData and ObjectsList |
| Game setup | src/Panopticon.Simulation/Game.cs:797, :808 | Read: `FromFileSystemEntry`. HeightMapData passed to TerrainLogic at :808. |
| Castle behavior | src/Panopticon.Simulation/Logic/Object/Behaviors/CastleBehavior.cs:53-56 | Read: `FromFileSystemEntry`, then ObjectsList and CastleTemplates |
| Replay metadata | src/Panopticon.Tools.ReplaySketch.Core/Services/MapMetadataService.cs:114 | Read: `FromFileSystemEntry` |
| Texture bake | src/Panopticon.Tools.TestHarness/TerrainTextureBakeRunner.cs:41 | Read: `FromFileSystemEntry` |
| Scb file | src/Panopticon.Simulation/Data/Scb/ScbFile.cs:22, :89-95 | Read: `MapFile.Parse` with a separate Scb root. Write: `CkMp` header, then its own map data. |
| Round-trip test | test/Panopticon.Simulation.Tests/Data/Map/MapFileTests.cs:61-68 | Decompress, `FromStream`, `WriteTo` |

The geospatial preview and GeoImport callers belong to [B4b](r-real-world-maps.md).

### Consumers of parsed fields

| Consumer | Location | Fields used |
|---|---|---|
| Scene3D | src/Panopticon.Simulation/Scene3D.cs:313-318 | PolygonTriggers, StandingWaterAreas, StandingWaveAreas, BlendTileData |
| Terrain | src/Panopticon.Simulation/Terrain/Terrain.cs:64, :79 | Holds the `MapFile` reference |
| TerrainVisual | src/Panopticon.Simulation/Terrain/TerrainVisual.cs:42-51 | HeightMapData Area, Width, Height, Elevations |
| PartitionCellManager | src/Panopticon.Simulation/Logic/PartitionCellManager.cs:92 | HeightMapData Borders[0] |
| GameLogic | src/Panopticon.Simulation/Logic/GameLogic.cs:545-546 | PolygonTriggers Triggers, persisted in game state |

## Limitations

- Writes are uncompressed only (MapFile.cs:416-418).
- The reader decodes strings as ASCII (MapFile.cs:161). The writer uses the default `BinaryWriter` encoding (MapFile.cs:415, AssetNameCollection.cs:73).
- An unknown section name throws `NotImplementedException` on load (MapFile.cs:403-404).
- A section whose parsed size does not match its header throws `InvalidDataException` (Asset.cs:33-36).
- A name index that does not match its position throws `InvalidDataException` (AssetNameCollection.cs:29-31).
- The writer emits sections in a fixed order that does not follow the read order (MapFile.cs:438-592).
- `GlobalLighting` reads an opaque block whose size depends on version: 4 bytes when version >= 9, otherwise 44 (GlobalLighting.cs:101-103).
- `SidesList` states that versions below 2 cannot round-trip (SidesList.cs:58-60).
- `PolygonTriggers` and `TriggerAreas` are alternatives for different game families (MapFile.cs:51).
- The round-trip test skips listed maps (MapFileTests.cs:25-57). The comment at :29-30 attributes the skips to passability bytes beyond the map width.
- `AddedInAttribute` is not read by reflection in `src` or `test`. The gate is metadata only.
- `ScriptList` and `ScriptTeams` version handling is not audited in this document.

## Not a decision

This document records current behavior only. It does not compare storage formats, choose one, or recommend changes. Follow-up: [WI-H1-02](https://projects.reid-corp.com/work_packages/619).

## Settled choices confirmed

Checked 2026-11-06 against this audit at base `bc908cf`: the choices settled in the [implementation plan](../implementation/track-h-h1-h3-map-storage.md) and the [Map storage format Decision](../open-questions.md) are confirmed against the audit tables by [WI-H1-02](https://projects.reid-corp.com/work_packages/619).

| Settled choice | Consumer | Requirement | Audit evidence | Verdict |
|---|---|---|---|---|
| B4a owns runtime chunk residency and paging; H3 owns the on-disk chunk encoding it adopts | B4a (B4a-5 chunk store) | Residency and paging consume the on-disk chunk encoding reserved by H3 | Runtime consumers read whole resident sections today: `TerrainVisual.cs:42-51`, `PartitionCellManager.cs:92`, `Game.cs:797, :808` | Confirmed |
| One file per chunk per layer, mirroring the B4b payload shape | B4b (B4b-7 writes generated packages) | Generated packages write the B4b payload shape through H2 and H3 | The geospatial preview and GeoImport callers are the B4b readers: `GeneratedMapPreviewBuilder.cs:115`, `PreviewMapTransaction.cs:198` ([B4b](r-real-world-maps.md)) | Confirmed |
| Directory package container with `manifest.json` at the package root | H2 (map interchange) | Every payload value has a format-neutral interchange home | 29 heterogeneous sections dispatched by name-index indirection: loop `Asset.cs:41-51`, lookup `AssetNameCollection.cs:46-52`, payloads per the section inventory | Confirmed |
| Raw little-endian arrays with JSON metadata; H3 owns manifest, schema, versioning, and chunk bytes | H3 (manifest schema, chunk reader and writer) | `manifest.json` names versions, chunk layout, layers, metadata, provenance, and hashes | Section-level ad hoc version integers per the inventory table (u16 per section, `Asset.cs:14-23`); no container version on Generals-era maps because `GlobalVersion` is Ra3-gated (`MapFile.cs:25`, `GlobalVersion.cs:10-15`) | Confirmed |
| H3 owns the new format; H6 wires the WorldBuilder lifecycle to it | H6 (WorldBuilder authoring) | WorldBuilder authors, saves, and reloads a map in the new format | Today's write path `EditorMap.cs:61-63` calls `MapFile.WriteTo`, uncompressed only (`MapFile.cs:416-418`) in a fixed section order (`MapFile.cs:438-592`); ASCII read decode (`MapFile.cs:161`) against default write encoding (`MapFile.cs:415`); round-trip test skips listed maps (`MapFileTests.cs:25-57`) | Confirmed |

The choices above answer the three format-design questions recorded for H1 on [Track H](../track-h-storage-formats.md); each answer is traced to where it was recorded, none is newly decided. Read/write scope: the new format is read and written, per the H6 milestone on [Track H](../track-h-storage-formats.md), the plan's H3 round-trip acceptance, and the plan's coordination note that H6 wires the WorldBuilder read and write lifecycle to H3 ([implementation plan](../implementation/track-h-h1-h3-map-storage.md)); the audit's Writers rows show the existing write path it replaces. Human-editable vs binary: hybrid, JSON manifest and JSON metadata beside raw little-endian binary chunk payloads ([implementation plan](../implementation/track-h-h1-h3-map-storage.md), [Decision](../open-questions.md)). Shared vs separate containers: map packages stay separate from object/unit-definition storage; H4 owns a separate format over H2a's shared representation ([Track H](../track-h-storage-formats.md), [Decision](../open-questions.md)).

## H2 map interchange design

This section designs the format-neutral interchange for [WI-H2-01](https://projects.reid-corp.com/work_packages/620). It is design only. Implementation follows in the cards listed under Implementation cards.

### Scope and ownership

One common interchange model, `MapInterchange`, serves four roles: the legacy adapter reference read, B4b-7 generated content, the runtime bridge, and H3 read and write serialization. H6 consumes the model through H3. H3 is not the only write consumer: B4b-7 generated packages and H6 saves write the same model.

Ownership follows [`r-real-world-maps.md`](r-real-world-maps.md) section 6:

- B4b owns source parsing, coordinate normalization, generation policy, and diagnostics.
- B4a owns chunked runtime terrain and streaming.
- H2 owns the format-neutral interchange model and the reader-source seam.
- H3 owns the versioned on-disk package and its serialization. Format-specific parsing never writes H3 bytes directly.
- H6 supplies the WorldBuilder read and write lifecycle.

Every source enters through the reader-source seam and produces a `MapInterchange`. Writers serialize only from `MapInterchange`. The sequence below shows the load path with its two sources.

```mermaid
sequenceDiagram
    participant Caller
    participant Seam as Reader seam
    participant Legacy as Legacy MapFile adapter
    participant Pkg as H3 package source
    participant Model as MapInterchange
    participant Runtime as Runtime bridge
    Caller->>Seam: Open map source
    alt Legacy map file
        Seam->>Legacy: Read sections
        Legacy->>Model: Build model with section dispositions
    else H3 package
        Seam->>Pkg: Read manifest and chunk files
        Pkg->>Model: Build the same model
    end
    Seam->>Model: Run model-level validation
    alt Validation fails
        Model-->>Caller: Typed diagnostics, nothing published
    else Validation passes
        Model->>Runtime: Materialize terrain, masks, and objects
        Runtime-->>Caller: Loaded map
    end
    Note over Model: H3 writer and B4b-7 generator serialize or produce this same model
```

Failed imports publish no partial content, per the policy in [`h2a-unit-content-import.md`](h2a-unit-content-import.md).

### Units, frames, and quantities

Every coordinate, height, spacing, and scale value declares its unit and frame. Source values are preserved as read. A checked conversion runs only in a runtime or legacy adapter and is never implied by the contract. The contract assumes no physical unit for `GameUnit`. No metric cutover is part of this design.

| Quantity kind | Declared unit | Frame | Interchange home | Source |
|---|---|---|---|---|
| Horizontal sample spacing (lattice) | `GameUnit` | Map local XY, origin at southwest corner | `TerrainLayout.SampleSpacing` | [`r-real-world-maps.md`](r-real-world-maps.md) section 4, section 5.1a |
| Vertical height samples | `GameUnit` as float32 | Map local Z, rebased to vertical origin | `HeightLayer` | section 4 elevation formula, section 5.1a |
| Vertical scale and datum | `Meter` with datum label, plus dimensionless exaggeration | Source vertical | `TerrainLayout.GeospatialTransform` | section 4 |
| Source horizontal coordinates | Source CRS unit (degree for EPSG:4326, meter for UTM) | Source CRS | `Provenance.SourceRecord` | section 4 |
| Source vertical elevations | `Meter` | Source vertical with declared datum | `Provenance.SourceRecord` | section 4 |
| Legacy engine XY and Z | `GameUnit` | Legacy engine XY and Z | Typed section homes in the preservation table | section 6.1 |

Adapter behavior, not contract:

- Legacy engine XY and Z are read as `GameUnit` without conversion. Section 6.1 states that stored waypoint coordinates use engine XY, not indices.
- Legacy elevations are 16-bit with vertical scale `0.0390625` when `ElevationsAre16Bit` is set, otherwise 8-bit with scale `0.625` (`HeightMapData.cs:15-17`). The legacy preview writes `gameZ / 0.0390625` with clamping and reported loss ([`r-real-world-maps.md`](r-real-world-maps.md) section 6.1).
- Ten game units per sample is the lattice spacing in section 4 and section 5.1a. The legacy preview maps index `(i, j)` to engine XY `((i - border) * 10, (j - border) * 10)` (section 6.1).
- The physical length of one engine unit is not a contract property. An existing feet-like reading is an adapter convention: the C4a animation notes apply the meters-to-feet factor `3.28084` to translation only ([`c4f-ee2-scale-animation.md`](c4f-ee2-scale-animation.md)).

### Interchange document model

The model has one root. Terrain, objects, and waypoints are components of the root, and provenance and the import report sit beside them. The interchange schema version is independent of the source payload version (see Validation and error behavior).

```mermaid
classDiagram
    class MapInterchange
    class MapIdentity
    class TerrainLayout
    class Chunk
    class HeightLayer
    class MaterialLayer
    class MaskLayer
    class ImageryLayer
    class BlendModel
    class PlacedObjectSet
    class PlacedObject
    class AssetReference
    class WaypointSet
    class Waypoint
    class Provenance
    class SourceRecord
    class GeneratedFeature
    class ImportReport
    class RetainedSection
    class ReaderSeam
    class LegacyMapReader
    class PackageReader
    class GeneratorSource
    class InterchangeWriter
    class RuntimeBridge
    MapInterchange *-- "1" MapIdentity
    MapInterchange *-- "1" TerrainLayout
    MapInterchange *-- "1" BlendModel
    MapInterchange *-- "0..1" PlacedObjectSet
    MapInterchange *-- "0..1" WaypointSet
    MapInterchange *-- "1" Provenance
    MapInterchange *-- "1" ImportReport
    MapInterchange *-- "0..*" RetainedSection
    TerrainLayout *-- "0..*" Chunk
    Chunk *-- "1" HeightLayer
    Chunk *-- "1" MaterialLayer
    Chunk *-- "1" MaskLayer
    Chunk *-- "0..1" ImageryLayer
    PlacedObjectSet *-- "0..*" PlacedObject
    PlacedObject --> AssetReference
    WaypointSet *-- "0..*" Waypoint
    Provenance *-- "0..*" SourceRecord
    Provenance *-- "0..*" GeneratedFeature
    LegacyMapReader ..|> ReaderSeam
    PackageReader ..|> ReaderSeam
    GeneratorSource ..> MapInterchange : produces
    ReaderSeam ..> MapInterchange : produces
    InterchangeWriter ..> MapInterchange : serializes
    RuntimeBridge ..> MapInterchange : materializes
```

| Component | Contents | Notes |
|---|---|---|
| `MapIdentity` | Map name, source kind, legacy `GlobalVersion` value when present | Source version is provenance, not the interchange schema version |
| `TerrainLayout` | `SampleSpacing`, core and apron dimensions, chunk grid, `GeospatialTransform`, border, nodata policy | Chunk geometry in the chunk section below |
| `Chunk` | Chunk key `(cx, cy)` and its layers | Layers exist per chunk; `ImageryLayer` is optional |
| `HeightLayer` | Float32 game-unit heights including apron | Finite values only in the model |
| `MaterialLayer` | Palette indices, core only | Index space in the masks and palette section |
| `MaskLayer` | Known mask flags, core only | Unknown bits fail validation |
| `ImageryLayer` | RGBA8 pixels, chunk aligned | Asset-level reference; not gameplay data |
| `BlendModel` | `MaterialPalette` entries with texture references | Palette is the material vocabulary |
| `PlacedObjectSet` | Objects with stable IDs, positions, orientation, and `AssetReference` type | Legacy object dictionaries are preserved per object |
| `AssetReference` | Scope and name | Resolved through AssetStore scopes at the runtime bridge |
| `WaypointSet` | Waypoints with stable IDs and game-unit positions | Player-start Z handling per section 6.1 |
| `Provenance` | `SourceRecord` entries with SHA-256 digests, source schema or payload version, `GeneratedFeature` entries | Byte digests of layer files are written by H3 |
| `ImportReport` | Diagnostics, fill counts, outside-footprint counts, control-point results, kernel and sample-distance ratios | Import result, not package content |
| `RetainedSection` | Section name, section version, and original bytes with SHA-256 digest | Used only for retained opaque sections |

Roles in the class diagram: `LegacyMapReader` and `PackageReader` implement the reader seam; `GeneratorSource` is the B4b-7 generator; `InterchangeWriter` is the H3 writer; `RuntimeBridge` materializes resident terrain for B4a and the game.

### Payload mapping

Every item in the B4b payload ([`r-real-world-maps.md`](r-real-world-maps.md) section 6.1) has an interchange home. The payload version is source-schema provenance and is not the H2 interchange schema version. `report.json` is not package content; it maps to `ImportReport`, the import-result home, so diagnostics are kept without entering the package.

| Payload item | Interchange home | Unit and frame | Notes |
|---|---|---|---|
| `payload.json` payload version | `Provenance` source schema or payload version | none | Source provenance only |
| `payload.json` `GeospatialMapTransform`, transform fields | `TerrainLayout.GeospatialTransform` and `Provenance.SourceRecord` | Per section 4 field units | Coordinate systems go to `SourceRecord`; metersPerGameUnit, origin, vertical fields stay in the transform |
| `payload.json` chunk layout | `TerrainLayout` core, apron, and chunk grid | `GameUnit` per section 5.1a | Chunk geometry section below |
| `payload.json` material palette | `BlendModel.MaterialPalette` | Palette indices | Index semantics in the masks and palette section |
| `payload.json` generated features | `Provenance.GeneratedFeature` | Source coordinates and attributes | Stable IDs retained per section 5.3. Provenance keeps one entry per source part |
| Generated line, polygon, and multi features | `VectorLayerSet` (`VectorFeature` entries) | Source coordinates and attributes | One entry per rule emission, keyed `(SourceStableId, Kind, RuleIndex)`, carrying passability, buildability, coverage, and attributes. Point features are not emitted. Package sidecar in the H3 section |
| `payload.json` provenance with SHA-256 hashes | `Provenance.SourceRecord` | none | Source-level digests; per-file digests are written by H3 |
| `terrain/<cx>_<cy>.bin`, 131 x 131 `float32` | `Chunk.HeightLayer` | `GameUnit`, chunk-local Z | Apron included |
| `imagery/<cx>_<cy>.png`, RGBA8 | `Chunk.ImageryLayer` | Pixels, chunk aligned | Optional; consistency rules in Validation and error behavior |
| `materials/<cx>_<cy>.bin`, 129 x 129 `byte` | `Chunk.MaterialLayer` | Palette index | Core only |
| `masks/<cx>_<cy>.bin`, 129 x 129 bit flags | `Chunk.MaskLayer` | Known flag bits | Core only |
| `report.json` diagnostics, kernel and sample-distance ratios, fill counts, control-point results | `ImportReport` | Per report field | Import result, not package content |

### Chunk geometry, ordering, and nodata

Geometry follows section 5.1a:

- Lattice spacing is 10 game units. A chunk spans 128 sample intervals, 1280 game units, per axis.
- The core has 129 lattice points per axis. Edge points are shared with the neighbouring chunk.
- `HeightLayer` stores 131 x 131 values: the core plus one read-only apron sample per side, used for normals.
- `MaterialLayer` and `MaskLayer` store 129 x 129 core values only.

Addressing and ordering:

- Chunk key `(cx, cy)` counts from the southwest origin. `+X` is east and `+Y` is north.
- The grid covers the extent rounded outward to whole chunks. The chunk inventory must match that grid exactly: every position present, none extra.
- Projected easting maps to `+X` and northing to `+Y`. Raster row order comes from the affine transform, so samples are stored in game order (section 4). The model indexes `(x, y)` with `x` increasing east and `y` increasing north. Serialized order is owned by [WI-H3-02](https://projects.reid-corp.com/work_packages/659).

Seam rules:

- A shared core edge point must be equal in both neighbouring chunks. Seam validation compares every shared edge point on both axes.
- Where a neighbour exists, each apron sample must equal the neighbour's core sample at the same lattice point. This is a design rule for the model, not a section 5.1a statement.

Nodata and edge policy:

- The model has no nodata sentinel. Source nodata resolves before the model is built, using the manifest policy `fail`, `nearest-valid`, or `constant` (section 4). Silent zero fill is not allowed.
- Coverage outside a source footprint uses the separate `edgePolicy` (`fail`, bounded nearest-edge, or constant) and is counted apart from in-raster nodata (section 4).
- Fill counts and affected bounds go to `ImportReport`. Heights in the model are finite.

Adapter rules for legacy maps, implemented behind the reader seam:

- The layout declares whole-map lattice dimensions; chunks tile that lattice, and edge chunks carry partial cores of `min(129, lattice - chunk * 128)` points per axis.
- A chunk stores its core plus one apron sample per side.
- Apron samples are compared by lattice point between real neighbours; map-edge aprons are the adapter's clamp policy and are not compared.
- Legacy maps carry heights-only chunks: materials and masks are absent from every chunk or from none.

### Masks and palette semantics

Palette index space:

- `MaterialLayer` stores `byte` palette indices. A valid index is less than the entry count of `BlendModel.MaterialPalette`. The count is at most 256.
- Every core cell carries a palette index. A source that leaves cells unmapped resolves them through its own rules before import; the model never contains an out-of-palette index.
- Palette entries keep their assigned indices across export and import.

Mask flags:

- The `Impassable` flag blocks movement. Legacy `Impassability = true` is blocked (section 6.1).
- The `Unbuildable` flag is the authoritative payload bit (section 6.1).
- Water sets both flags. Passability and buildability rules change only their own flag (section 5.3).
- Any bit outside the known set fails validation. Bit positions are copied from the B4b writer in [WI-H2-02](../agent/cards/WI-H2-02-interchange-types.md).

Buildability polarity gate:

- The later-format `BlendTileData.Buildability` field has unverified polarity and no runtime consumer. Generals version 8 does not serialize it (section 6.1).
- Legacy adapters never derive `Unbuildable` from that field. A source that carries it fails the import with a typed diagnostic, or defers the mapping, until its polarity is verified. Generals version 8 yields no buildability values, and the preview reports unrepresented buildability cells (section 6.1).

### Preservation per legacy section

Each audited section takes exactly one disposition:

- Typed: the section maps to interchange components.
- Retained opaque: the section name, section version, and original bytes are kept in `RetainedSection` and round-trip byte-exact. Import accepts this only for a known section version.
- Rejected: conversion would lose required semantics, so import fails with a typed diagnostic.

Rows follow the Section inventory in this document, in dispatch order.

| Section | Disposition | Home or handling | Rationale |
|---|---|---|---|
| AssetList | Retained opaque | `RetainedSection` | Cnc3 asset name index with no interchange home; object type references use `AssetReference` |
| GlobalVersion | Typed | `MapIdentity` source version | Single version integer, Ra3 gated |
| HeightMapData | Typed | `TerrainLayout` border and `HeightLayer` | Elevations and borders become `GameUnit` values through the adapter scale (`HeightMapData.cs:15-17`) |
| BlendTileData | Retained opaque | `RetainedSection` | Version-gated texture records with no palette mapping; generated maps write `MaterialLayer` and `BlendModel` |
| WorldInfo | Retained opaque | `RetainedSection` | No format-neutral home defined |
| MPPositionList | Retained opaque | `RetainedSection` | Multiplayer position records with no interchange home |
| SidesList | Rejected below version 2; retained opaque from version 2 | `RetainedSection`, import diagnostic below 2 | Round-trip cannot hold below version 2 (`SidesList.cs:58-60`) |
| LibraryMapLists | Retained opaque | `RetainedSection` | Library references with no interchange home |
| Teams | Retained opaque | `RetainedSection` | Team definitions referenced by sides and objects; owner IDs are mapped in WI-H2-03 |
| PlayerScriptsList | Retained opaque | `RetainedSection` | Nested `ScriptList` version handling is not audited, so bytes and section version are kept |
| BuildLists | Retained opaque | `RetainedSection` | Nested field set depends on version and asset-list presence (`BuildList.cs:66-74`) |
| ObjectsList | Typed | `PlacedObjectSet` | Stable IDs, positions, orientation, and type references; unmapped per-object fields stay on `PlacedObject` |
| PolygonTriggers | Retained opaque | `RetainedSection` | Trigger logic consumed by `GameLogic`; no interchange home |
| TriggerAreas | Retained opaque | `RetainedSection` | Alternative to `PolygonTriggers` per game family (`MapFile.cs:51`) |
| GlobalWaterSettings | Retained opaque | `RetainedSection` | Rendering settings with no interchange home |
| FogSettings | Retained opaque | `RetainedSection` | Rendering settings with no interchange home |
| MissionHotSpots | Retained opaque | `RetainedSection` | Mission data with no interchange home |
| MissionObjectives | Retained opaque | `RetainedSection` | Mission data with no interchange home |
| StandingWaterAreas | Retained opaque | `RetainedSection` | Read by Scene3D; generated water is carried in `MaskLayer` |
| RiverAreas | Retained opaque | `RetainedSection` | Element version 3 and above; no interchange home |
| StandingWaveAreas | Retained opaque | `RetainedSection` | Element versions 2 to 4; no interchange home |
| GlobalLighting | Retained opaque | `RetainedSection` | Opaque block sized 4 or 44 bytes by version (`GlobalLighting.cs:101-103`), kept byte-exact |
| PostEffectsChunk | Retained opaque | `RetainedSection` | Rendering settings with no interchange home |
| EnvironmentData | Retained opaque | `RetainedSection` | Environment settings with no interchange home |
| NamedCameras | Retained opaque | `RetainedSection` | Camera data with no interchange home |
| CameraAnimationList | Retained opaque | `RetainedSection` | Camera data with no interchange home |
| CastleTemplates | Retained opaque | `RetainedSection` | Read by `CastleBehavior`; no interchange home for castle templates |
| WaypointsList | Retained opaque | `RetainedSection` | Path records; named waypoint positions live in ObjectsList and map to `WaypointSet` |
| SkyboxSettings | Retained opaque | `RetainedSection` | Rendering settings with no interchange home |

### Validation and error behavior

Versioning:

- `MapInterchange` carries an interchange schema version that is independent of the source payload version and of every legacy section version.
- An unknown interchange schema version fails. An unknown source payload version fails with a typed diagnostic, because its field mapping is unknown.

Model-level checks, run before any runtime materialization:

- Exact chunk inventory for the rounded extent, with 131 x 131 heights and 129 x 129 core arrays. Byte lengths, safe paths, and per-file digests are H3 serialization checks.
- Finite height values.
- Seam equality for shared core edge points, and apron agreement with neighbouring core samples.
- Palette indices below the palette count, with the count at most 256.
- Known mask flags only.
- Imagery consistency: either every chunk carries imagery or none does, and each chunk's pixel dimensions match its declared pixels per sample.
- Unique stable IDs across placed objects, waypoints, and generated features.
- Each retained section carries a known version for its disposition.

Source digests are verified by the reader before the model is built, as part of source reading.

Failure policy: any failed check returns typed diagnostics and publishes no model content. Failed imports publish no partial content, per [`h2a-unit-content-import.md`](h2a-unit-content-import.md).

Package publication: the directory writer stages all files, verifies them, then replaces the target by two renames (existing target moved to a backup, staged directory moved into place). This is not an atomic exchange and gives no power-loss guarantee. A failed rename restores the backup; if restoration fails, both copies are preserved and `recovery-required` is reported.

### Runtime bridge responsibilities

`RuntimeBridge` (`src/Panopticon.Simulation/Content/Importing/MapSources/RuntimeBridge.cs`) materializes resident terrain, masks, and objects from a validated `MapInterchange`. Typed fields are populated by the adapter and reconstructed exactly by the materializer:

| Item | Rule |
|---|---|
| Elevations | `HeightSectionVersion` selects the scale: 5/128 (`0.0390625`) at version 5 and above, 5/8 (`0.625`) below |
| Borders and area | `Border`, `TerrainBorders`, and `MapArea` carry the legacy values; `MapArea` is checked against the lattice |
| `RoadType` | Raw bits copied to each `MapObject` |
| Map properties | Five-kind `MapPropertyValue` union: boolean, integer, real, ASCII string, Unicode string. Any other kind fails with the `property-type` diagnostic |
| Object order and IDs | `PlacedObjectSet` order and the `obj-` and `wp-` stable IDs |
| Waypoint positions | Engine XY positions on `PlacedObject` |

Derived fields are recomputed as `HeightMapData.Parse` computes them. `Area` is verified against the lattice, then `Width * Height` is used. `MinZ` and `MaxZ` are the minimum and maximum elevation multiplied by the scale.

Exactness: both scales are exact in float32 because the largest numerator is 65535 * 5 = 327675, below 2^24. The materializer rejects non-finite, out-of-range, and non-reproducible elevations with `height-representable`. Object positions and angles that do not survive float32 storage fail with `object-representable`. No value is silently quantized.

Waypoints: `PlacedObjectSet` is the runtime order source. `WaypointSet` is a semantic view only, so each waypoint spawns once.

Buildability: no polarity is inferred. The runtime applies only the `Impassable` bit, from chunk core masks. The `Unbuildable` bit is carried in the model but no runtime feed applies it. A source without masks yields no feed, and the caller falls back to `BlendTileData`.

Transitional backend: the H2 legacy bridge still reads these sections from the parsed `MapFile`, and the bridge does not materialize them: `BlendTileData`, standing and river water areas, `GlobalLighting`, `NamedCameras`, `WaypointsList` paths, and `SidesList`, `Teams`, and script data.

Transactional scope: validation and materialization complete before any mutation of `TerrainLogic`, `Scene3D`, or `PlayerManager`. Failures during scene construction after that gate keep the existing non-transactional behavior. No full-rollback guarantee is claimed.

H3 must-supply list: a future package reader ([WI-H3-01](https://projects.reid-corp.com/work_packages/658), [WI-H3-02](https://projects.reid-corp.com/work_packages/659)) must supply:

- Borders, area, and section version.
- `RoadType` per object.
- Typed map properties.
- Chunk mask layers for mask-carrying sources. Without them the bridge falls back to `BlendTileData` only where a legacy backend exists.

Runtime loading from a non-legacy (H3 package) source is not claimed as supported in H2.

### Implementation cards

Each card below is follow-on scope from this design:

- [WI-H2-02](../agent/cards/WI-H2-02-interchange-types.md): engine-owned interchange types and model-level validation, with no `MapFile` dependency.
- [WI-H2-03](../agent/cards/WI-H2-03-legacy-reader-seam.md): reader-source seam and legacy `MapFile` adapter, with no behavior change.
- [WI-H2-04](../agent/cards/WI-H2-04-runtime-bridge.md): runtime bridge from `MapInterchange` to resident terrain, with parity against the legacy load path.

## H3 map package format

```mermaid
classDiagram
    class MapPackageManifest
    class MapPackageIdentity
    class MapPackageTerrainLayout
    class MapPackageBlendModel
    class MapPackageMaterialPaletteEntry
    class MapPackagePlacedObject
    class MapPackageWaypoint
    class MapPackageProvenance
    class MapPackageSourceRecord
    class MapPackageGeneratedFeature
    class MapPackageLayerEntry
    class MapPackageRetainedEntry
    class InterchangeWriter
    class PackageReader
    MapPackageManifest *-- "1" MapPackageIdentity
    MapPackageManifest *-- "1" MapPackageTerrainLayout
    MapPackageManifest *-- "1" MapPackageBlendModel
    MapPackageManifest *-- "0..*" MapPackagePlacedObject
    MapPackageManifest *-- "0..*" MapPackageWaypoint
    MapPackageManifest *-- "1" MapPackageProvenance
    MapPackageManifest *-- "0..*" MapPackageLayerEntry
    MapPackageManifest *-- "0..*" MapPackageRetainedEntry
    MapPackageBlendModel *-- "0..*" MapPackageMaterialPaletteEntry
    MapPackageProvenance *-- "0..*" MapPackageSourceRecord
    MapPackageProvenance *-- "0..*" MapPackageGeneratedFeature
    InterchangeWriter ..> MapPackageManifest : writes
    PackageReader ..> MapPackageManifest : reads
```

The H3 map package format defines a loose directory container in version 1 with a root `manifest.json` document and manifest-controlled relative POSIX paths only. Three independent versions are tracked without conflation: package format version, interchange schema version, and source payload version. Every quantity-carrying field declares both unit and frame, with `GameUnit` and `Meters` both valid and never reinterpreted. Stored heights are preserved exactly in float32 little-endian format with byte lengths and SHA-256 digests. Retained sections are preserved as opaque binaries with declared section versions, byte lengths, and SHA-256 digests. Details live in the [H1-H3 map storage implementation plan](../implementation/track-h-h1-h3-map-storage.md).

The vector layer is an optional strict-JSON sidecar at `vectors/vector-features.json`. The manifest `vectorLayer` entry records its path, encoding (`json`), byte length, SHA-256, and feature count. The staged writer verifies the sidecar before publication, and the reader verifies it on read. Package version 2 is written only when a non-empty vector layer is present. The `vectorLayer` property is omitted when null, so vector-free packages stay at version 1 and serialize without it. Readers accept versions 1 and 2. A vector entry under version 1, an unsupported package version, unknown manifest or sidecar fields, digest, byte-length, or feature-count mismatches, and unsafe paths fail with typed diagnostics and publish or read nothing.

### Generated building layer

The optional building layer is the `buildings/` entry. `buildings/buildings.json` holds the building records. Document version 1 carries no ranges. Version 2 adds per-part `meshRanges`, the triangle runs of each part inside its chunk segments. Version 3 adds a `structure` reference to the binary sidecar `buildings/structure.pbs` (PBS1), which holds each building's storeys, sections (mesh ranges as segment, first index, and count; mask cells as a four-bit mask), and elements (support ids as deltas, strengths). Section ids are composed from the part list at decode, not stored. A layer without structure writes version 2, and a layer without ranges writes version 1. The statistics below describe the version 1 layer measured at the time.

The version 1 layer holds 1,676 building records (4,419,451 bytes, SHA-256 `f9c525b198de933cb0b0bd05697a194447f2bf91c0b7cbf66458694e0f599d2f`). The mesh is nine chunk files, `buildings/chunk-<x>-<y>.bin` for x and y from 0 to 2, in `pbm1` encoding, with 72 segments, 125,625 vertices, 125,625 indices, and 41,875 triangles in total. A package with this layer is version 3.

Generation from the Sedan payload (`r2-03-footprints-payload-v2`) turns 1,679 source parts into 1,676 buildings, reported as GEO-PKG-013. Heights come from source attributes for 1,662 buildings and from the usage median for 14; 0 use the global median. Roofs are 569 gabled and 1,107 flat.

Feature geometry reaches the builder already in game units, because `FeatureClipper` converts through `Grid.ProjectedToGame`. `GeneratedBuildingBuilder` consumes those coordinates directly. The previous build applied the map origin and scale again, which placed mesh coordinates near -2.1e6 game units, gave every building the same seat heights (supportMinZ and supportMaxZ both 20), and produced a single mesh chunk. With the fix, the same payload yields 1,639 distinct seat pairs, nine mesh chunks, and footprints within the 0 to 3,840 game unit map extent.

Load path: packages load through the real `Game.LoadMap` path. `GeneratedPackageInstalledLoadTests` runs the GeoImport `package` command and then loads the result. `SedanRawV3Payload_ConvertsAndLoadsWithFullBuildingLayer` covers the full building layer, and `OffGridPayloadWithoutSides_ConvertsAndLoadsWithQuantizedResidentHeights` covers quantized terrain. Both pass with `ConvertedMapLoadTests` (12 of 12 in the filtered run).

Render evidence: the `ScenarioCapture` profiles are render-only, with an empty `Players` list, hidden HUD, an explicit camera, and a 1024 by 768 viewport. Each profile captures frame 0 of its run, at logic frame 31. The on and off pairs use the same camera; their frame 0 view matrix elements differ by at most 0.0031. Pixels are counted as changed when the maximum channel difference exceeds 16.

| View | Changed pixels, on vs off | Buildings on screen | Changed inside building silhouettes | Changed outside |
| --- | --- | --- | --- | --- |
| Overview, look-at (1920, 1920), height 900 | 362,819 of 786,432 (46.1%) | 355 | 76.1% | 1.8% |
| Close-up, look-at (1700, 1700), height 220 | 684,894 of 786,432 (87.1%) | 121 | 87.6% | 32.4% of 7,250 pixels |

Silhouettes are convex hulls of each footprint projected at base and eave height. The four PNGs are `/mnt/pit2/Network Storage/temp/r3-g4-buildings-v3/r3-g4-buildings-v3-overview-on-v1.png`, `...-overview-off-v1.png`, `...-closeup-on-v1.png`, and `...-closeup-off-v1.png`. The close-up on frame shows roofs and walls over terrain, and the off frame shows terrain only. Per-run numbers are in `~/log/r3-g4-captures-v3/visibility-v3.json`. The camera view differs between frames 0 and 1 of one run by up to 17.1 matrix units, so frame-to-frame differences are not a noise baseline; the comparison uses frame 0 of each pair.

Timing: the time of the `game.Render()` call is measured in a throwaway probe that was not committed. Each run renders 205 frames, the first 20 samples are discarded as warmup, and 186 samples per run are measured. Two runs per package alternate, giving 372 measured samples per package. Packages with buildings have a median of 0.855 ms (mean 0.859 ms). Packages without buildings have a median of 0.501 ms (mean 0.507 ms). The probe brackets the CPU call and does not wait for GPU completion. The historical prototype frame time of 3.340 ms is HISTORICAL. It was not reproduced here and sets no threshold.

Off package: the same payload with the `cleabs` attribute removed from the building attribute tables, so the converter emits no buildings. The 36 layer files, the retained sections, and the vector geometry are byte-identical to the on package. The vector attributes differ for 3,358 features.

Residual limits:

- Terrain heights are quantized to the resident height grid. GEO-PKG-015 reports 154,427 of 154,449 samples quantized, with a maximum error of 0.01953125 game height units.
- Blend tiles materialize from the payload palette whenever every palette entry resolves through the texture map: the built-in default map (grass, dirt, rock, sand) when no `--textures` file is given, or the explicit file otherwise. A palette that is empty or has an entry without a resolvable binding fails conversion with GEO-PKG-016 and writes no package. The installed-load tests assert that the `BlendTileData` retained section is present.
- Buildability features are stored in the vector layer and are not painted into a mask.
- Global lighting uses the fixed converter defaults, time of day is Morning (following the 1-based `LegacyMapReader` precedent), and the waypoint path set is empty.
- Render-only captures use an empty `Players` list. Playable sides need WP1024 and are not part of this layer.

### Generated building integrity

Each generated building object carries a `GeneratedBuildingBody` with no health pool. `Health` and `MaxHealth` read 0. A load (`AttemptDamage`) is scaled by the damage-type and material-class table in `GeneratedBuildingDamageScale`, whose values are provisional tuning, then routed into the structure.

Routing: sections whose cell and storey volume lies within reach R of the impact share the load by proximity, with a larger share for sections facing the source. R is the shock wave radius when positive, otherwise half a structure cell. With no section in reach, the nearest standing section takes the load. Within a section, walls and roofs take weight 1, columns 0.5, and slabs 0.25. The package stores no wall edges, so facing applies per section, not per wall.

Collapse: an element fails at zero strength. An element is supported when it stands and at least one supporter is supported. The foundation supports storey 0. A storey section collapses when fewer than half of its walls and columns stand and are supported. A roof section collapses when none of its elements is supported. A collapse fails all elements of its section. The building is destroyed when its last section collapses. Buildings without a structure are indestructible.

Categorical state: `GeneratedBuildingState` is Standing (no element failed), Partial (some element failed, not every section collapsed), or Destroyed. `DamageState` maps these to Pristine, Damaged, and Rubble, because sound and model-condition consumers read that enum and need no number. Section states are exposed per index.

Propagation: `GeneratedBuildingIntegrityService` ticks from `GameLogic.Update`. Each frame spends at most 256 steps across buildings, in object order, and carries the rest over. Only buildings with pending work are queued, so idle buildings cost nothing per frame.

Events: `SectionCollapsed` is raised per collapse. `BuildingDestroyed` is raised once, before the object leaves the scene through `GameObject.Destroy`.

Visibility: `GeneratedBuildingRenderer` indexes each building's triangle ranges at construction: the part ranges and the range of each section, resolved through the section id to its part and chunk. A collapsed section or a destroyed building zeroes its ranges in the segment index buffer. Zero-index triangles are degenerate and rasterize nothing in the opaque and shadow passes. Each segment keeps one draw item per pass, and an update writes only the affected range. `Game` subscribes to `SectionCollapsed`, `BuildingDestroyed`, and object destruction, so buildings without a structure hide when their object is removed. After a save or checkpoint restore, `GeneratedBuildingVisibility.Synchronize` rebuilds visibility from the live objects and their section states; events are not replayed. On the Sedan package, one section update measured a median of 0.004 ms (Release probe, five runs), and the render median stayed within run-to-run noise of the base.
Damage levels: `BuildingIntegrityModel` derives each standing section's level from its load-bearing strength (walls and columns, or all elements when the section has none). Intact at or above 0.9 of the original strength, Weakened at or above 0.5 or after any load-bearing element fails, NearFailure below 0.5. Thresholds are the `IntactStrengthRatio` and `WeakenedStrengthRatio` constants. `GeneratedBuildingIntegrityService` raises `SectionDamageLevelChanged` once per change. Levels are derived from persisted strengths, so nothing else is stored.

Rendering: vertices are shared across sections in the structured layer. On the Sedan package, 253,797 of 339,443 vertices are referenced by more than one section, so a per-vertex level would tint neighbouring sections. The renderer splits each segment's vertices into one copy per section group and stores the section's level in `UV1.x` of its copies. The fixed-function fragment shader tints triangles whose render item sets the structural-damage override bit. Draw items and index ranges are unchanged. On the Sedan package the split raises uploaded vertices from 339,443 to 736,695 (about 48 MB of vertex and texture coordinate data). A segment whose split exceeds the 65,535-vertex index limit keeps its shared vertices and skips the tint, with one warning logged. A section whose id names no part is skipped with a warning. One level update writes one section's copies and measured a median of 0.005 ms. A per-triangle lookup by primitive ID was rejected: Veldrid's SPIRV-Cross path has no HLSL mapping for that builtin, so the shader does not compile on every backend.

Persistence: body version 2 stores element strengths, support flags, section states, and pending sections. Version 1 saves read the hit list and discard it, so their structures start at full strength.

Model: `BuildingIntegrityModel` has no engine dependency. Headless callers construct it from a `BuildingStructure` (see `GeneratedBuildingCollapseScenario` in ReplaySketch.Core).

### Generated building garrison

Every generated building object carries a `GeneratedBuildingGarrisonContain`, a subclass of `GarrisonContain`. The module is on the shared definition, so every building has one; sheds get zero slots.

Capacity: `GeneratedBuildingGarrisonPolicy.Capacity`. Storeys are `floor(height / 3.5 m)`, at least 1. Slots are `floor(footprint area m2 * storeys / 25)`, clamped to 3 through 20. Footprints under 40 m2 get 0 slots and are not garrisonable. These constants are local choices, not values taken from the engine INI.

Occupants: infantry only, through the `GarrisonContain` default `AllowInsideKindOf`.

Exit: the first of the four edge midpoints (+X, -X, +Y, -Y in the box's local frame), 1.5 m outside the footprint, that is on the map and passable. If none is, the +X midpoint is used. The height is the terrain height under the point. The building base is not used: outside the footprint it can sit about 0.7 m below the ground on the Sedan package. `Garrison_OccupantAfterExit_IsUncontained_OnTerrain_WithVisibleDrawable` covers this. Fire points: not derived. The engine reads garrison fire points from client bones (`FIREPOINT`) and has no consumer that takes points from the simulation, so generated buildings have none.

Ownership: the existing `GarrisonContain` path. While garrisoned, the building takes the first occupant's owner. When emptied, it reverts to civilian. Partial section collapse does not affect occupants; only destruction does.

Destruction: `BuildingDestroyed` is raised, then each occupant leaves through the parent-death removal path (`DamagePercentToUnits`, zero here) at the exit point, then the object is destroyed.

Capture: the Sedan garrison probe (`WP1162_PROBE_*`) views the building from its +X side, because a unit on the far side is hidden by the building. The debug overlay label that shows the owner is gated by `WP1162_PROBE_LABEL=1` and is off by default.

Sleep: the module returns `Forever` while empty and civilian-owned. It wakes when an occupant is added or queued to leave, so unoccupied buildings cost no update per frame.

Firing: an occupant's weapon fires from its own position, which is the building centre while inside. The engine reads no fire-point positions in simulation, so the garrison needs none. `Garrison_OccupantFiresAtEnemyInRangeFromInside` covers this headless. The infantry rifle range is 30.48 m, so targets must lie within that distance of the centre.

Persistence: slot count is stored in the module stream. Every generated building now has this module. A save written before this change has no garrison block for these objects. The object reader takes the stored module count and skips the missing block, so the save loads (`PreWp1162Save_WithoutGarrisonBlock_LoadsWithZeroSlots`). The garrison then keeps its default of zero slots, so those buildings cannot be garrisoned after such a load. Recomputing slots from the footprint on load is not implemented.

Sedan cost (Release, `GeneratedBuildingObjectSedanProbe`, 1,676 buildings, three runs each): the existing probe's logic tick median is 18.79, 18.87, 14.88 ms at base e943bf40c and 18.03, 18.08, 17.52 ms at head. The difference is within run-to-run noise. Sleepy update modules rise from 54,456 to 56,132 (one garrison module per building). With one occupied building, `GameLogic.Update` medians were 10.7 to 12.5 ms empty and 10.8 to 12.5 ms occupied across three runs.

Line of sight: no path exists. `AttackUsesLineOfSight` is parsed but never read, `ObjectKinds.NonOccluding` is defined but never tested, `FogOfWarOn` is parsed but unused, and `ShroudReveal` persists a radius only. Structures, INI or generated, neither block vision nor direct fire, so generated buildings do not either.

### Terrain overlay layer

The optional terrain overlay layer is the manifest `terrainOverlays` member, written after `buildings`. Each entry holds an `id`, a `sourceId`, a `material` naming a palette entry, an `outer` ring, optional `holes`, and a `texture` naming the canonical terrain texture in `BlendTileData.Textures`. Rings are in map-local game units. The member is omitted when no overlays exist. A package with this layer is version 4.

### Baseline masks and building claims (version 5)

The `baselineMasks` layer is one optional entry per chunk, written beside `masks`. Its encoding matches `masks` (`uint8`, core-only, 129 per axis). Bit 0 is Impassable and bit 1 is Unbuildable, the non-building state before building footprints were stamped. Forced playable-area bits are included. A package with this layer is version 5. Every chunk carries it or none does.

Each entry in `buildings.json` may carry `claimedCells`, a flat `[x0, y0, x1, y1, ...]` array of terrain lattice cells. The cells are the sample cells (point-in-polygon at the lattice node) of the building's footprint parts, the same rule that stamped the masks. The member is omitted when the building carries no claim data. Absent claims or absent baseline masks keep destroyed footprints blocked.

Payload masks hold the baseline in bits 2 and 3 beside the final bits in 0 and 1. The converter splits them into `masks` and `baselineMasks`.
