# Track R: Real-World Maps

> Part of the [Large-Scale RTS Roadmap](README.md). This track generates editable, playable
> Panopticon maps from openly licensed real-world geospatial data: KML/KMZ extents and features
> plus georeferenced elevation and imagery rasters, prepared by command-line scripts from
> per-provider profiles.
>
> Architecture context: see [`agent/current-state.md`](agent/current-state.md).
>
> Audience: human overview of the real-world maps track.
>
> Renamed from Real-World Terrain on 2026-12-09: scope now covers water, buildings, roads,
> bridges, and trees in addition to terrain.

## Track ordering rationale

The work started as Track B phase B4b and moved here on 2026-10-31 because it is a content and
authoring pipeline, not scale work, and its scope is expected to grow beyond one importer (see the
[track Decision](open-questions.md)). Card IDs (`WI-B4b-NN`), sub-phase labels (`B4b-1` to
`B4b-9`), the deep dive, and the implementation plan keep their B4b names.

R1 and R2 need neither B4a nor Track H: they produce a standalone chunked payload and a dev-only
preview on a legacy `MapFile`. R3 writes the H3 package through the H2 interchange once B4a-5 and
H3 exist, R4 adds the WorldBuilder workflow on H6, and R5 proves one operator-supplied area end to
end. Source boundary, coordinate contract, and generation rules live in the
[deep dive](deep-dives/r-real-world-maps.md).

New cards use `WI-R<phase>-NN` IDs, starting with `WI-R2-01`. New source types or generation stages (for example other vector sources, point clouds,
bathymetry, or scanned historical maps) take the next phase number.

> The Milestone column states the demonstrable outcome that marks each phase done. Granular steps
> live in [`implementation-checklist.md`](implementation-checklist.md).

| Phase | Goal | Milestone | Status | Depends on |
|---|---|---|---|---|
| R1. Geospatial import core | Build the CPU-only `Panopticon.Geospatial` project: manifest and limits, interchange values, KML/KMZ and GeoTIFF readers, Transverse Mercator and local map grid, terrain, imagery, and material chunks, feature clipping and mapping, passability and buildability masks (sub-phases `B4b-1` to `B4b-6`). | Synthetic fixtures read, project within 1 mm, and generate bit-identical shared chunk edges and identical chunk hashes on repeated runs. | Done | None |
| R2. Standalone payload and dev preview | Run the pipeline into a transactional standalone payload with a `GeoImport` CLI and control-point validation, then convert a payload into a resident legacy `MapFile` for play testing (sub-phases `B4b-6a`, `B4b-6b`). | A synthetic import passes its control points, and the generated map loads in Generals and runs 300 logic frames; a Sedan IGN import passes its ground-truth checks and plays the same way. | Done | R1 |
| R3. Map package output | Populate the H2 map interchange and write chunked terrain, generated assets, vector-derived layers, provenance, and diagnostics through H3 (sub-phase `B4b-7`). Also owns the deferred structure object placement, bridges, and building heights ([§5.4](deep-dives/r-real-world-maps.md#54-real-world-structures)). | A generated map writes and reloads as an H3 package with its provenance and layers intact. | In progress (WI-R3-01 done; B4b-7 blocked on H2/H3/B4a-5) | R2, B4a, H3 |
| R4. WorldBuilder import workflow | Add transactional import, preview, cancellation, report display, and edit/save/reload in WorldBuilder on H6 (sub-phase `B4b-8`). | An import is one undoable transaction, cancellation leaves the session unchanged, and the result saves and reloads. | Done | R3, H6 |
| R5. Validation and scale proof | Package and engine round-trips, one operator-supplied control-point proof, and B1 measurements (sub-phase `B4b-9`). | One operator-supplied area matches its control points within declared tolerances, round-trips through WorldBuilder, and plays; B1 records import time and peak memory. | Not started | R4 |
| R6. Real-world map detail | Bring generated real-world maps to visual parity with the source area on the pinned Sedan proof: water, vegetation, native roads, sidewalks, paved areas (parking lots and squares), bridges, textured and detailed buildings, and shadows. | The Sedan package shows each feature class in the installed engine with independently reviewed captures against the pinned 2022 ortho. Every feature is opt-in, and packages without it stay byte-identical. | In progress | R5 |
| R7. Earth curvature | Later goal: observer-relative curvature drop with atmospheric refraction for line of sight and detection, then camera-relative terrain and object rendering and long-range ballistics; terrain and payload stay planar ([§4.1](deep-dives/r-real-world-maps.md#41-earth-curvature-r7-later-goal)). | On a map spanning tens of kilometres, line of sight between two points matches the curved-Earth answer within tolerance, and the rendered horizon agrees with it; with the option off, behaviour is unchanged. | Not started | R6 |

## Phase resources

| Phase | Deep dive | Diagrams | Agent cards |
|---|---|---|---|
| R1 | [Geospatial map generation](deep-dives/r-real-world-maps.md) | [§10](deep-dives/r-real-world-maps.md#10-architecture-diagrams) | `WI-B4b-01..17` ([plan](implementation/track-b-b4b-geospatial.md)) |
| R2 | [§6.1](deep-dives/r-real-world-maps.md#61-standalone-payload-and-dev-preview); [Sedan ground-truth protocol](deep-dives/r2-sedan-ground-truth.md) | [§10.3, §10.4](deep-dives/r-real-world-maps.md#10-architecture-diagrams) | `WI-B4b-18..24` ([plan](implementation/track-b-b4b-geospatial.md)); Sedan real-data proof [`WI-R2-01`](https://projects.reid-corp.com/work_packages/839); provider source profiles [`WI-R2-02`](https://projects.reid-corp.com/work_packages/840); building footprint masks [`WI-R2-03`](https://projects.reid-corp.com/work_packages/841) |
| R3 | [§6](deep-dives/r-real-world-maps.md#6-h2h3-and-worldbuilder-boundary) | [§10.1](deep-dives/r-real-world-maps.md#10-architecture-diagrams) | procedural building investigation [`WI-R3-01`](https://projects.reid-corp.com/work_packages/842); other cards wait for H2/H3 and B4a-5; [generated buildings](#generated-buildings) |
| R4 | [§6](deep-dives/r-real-world-maps.md#6-h2h3-and-worldbuilder-boundary) | [§10.2](deep-dives/r-real-world-maps.md#10-architecture-diagrams) | none until H6 |
| R5 | [§8](deep-dives/r-real-world-maps.md#8-determinism-and-validation) | none | none until R4 |
| R6 | Track phase definition | none yet | R5 |
| R7 | [§4.1](deep-dives/r-real-world-maps.md#41-earth-curvature-r7-later-goal) | none yet | none until R6 |

## R6 split and tickets

R6 was split from R5 on 2026-12-09. Groups merged before the split carry “R5 group 6” to “R5 group 15” PR titles; new R6 groups number from group 1.

R6 OpenProject tickets: #1072, #1073, #1074, #1075, #1076, #1080, #1081, #1082, #1096, #1097, #1143, #1146, #1147, #1149, #1150, #1151, #1191, #1231 (WP1231, large-building edge extension, [§5.5](deep-dives/r-real-world-maps.md#55-edge-extension-for-large-buildings-wp1231)). R6 is phase #1152; R7 is phase #1153.

## Generated buildings

R3 owns generated buildings as game objects: the per-building object, its mesh ranges, internal
structure, death visuals, damage tint, footprint clearing, and occupancy. Track F owns their
structural failure model and the physics follow-ups. Each area is listed below with its ticket.

| Owner | Area | Ticket |
|---|---|---|
| R3 | Game objects: one neutral civilian structure object per building, with stable identity, oriented box geometry, force-fire targeting, and no health pool | [WP1098](https://projects.reid-corp.com/work_packages/1098) |
| R3 | Per-building mesh ranges: each part's triangle runs in `buildings.json` document version 2 ([layer](deep-dives/h1-h2-map-storage.md#generated-building-layer)) | [WP1099](https://projects.reid-corp.com/work_packages/1099) |
| R3 | Internal structure: sections per part cell and storey, plus roofs; elements Foundation, Wall, Column, Slab, and Roof with a support graph and material classes; stored in the PBS1 sidecar `buildings/structure.pbs`, referenced by `buildings.json` version 3 ([decision](open-questions.md)) | [WP1165](https://projects.reid-corp.com/work_packages/1165) |
| R3 | Death visuals: collapsed sections are hidden, and destroyed buildings leave the renderer | [WP1100](https://projects.reid-corp.com/work_packages/1100) |
| R3 | Damage tint per section: Intact, Weakened, NearFailure ([integrity](deep-dives/h1-h2-map-storage.md#generated-building-integrity)) | [WP1161](https://projects.reid-corp.com/work_packages/1161) |
| R3 | Footprint clearing: destroyed footprints leave the passability and buildability masks through the `baselineMasks` layer (package version 5) and `claimedCells` ([baseline masks](deep-dives/h1-h2-map-storage.md#baseline-masks-and-building-claims-version-5)) | [WP1101](https://projects.reid-corp.com/work_packages/1101) |
| R3 | Occupancy: garrison, capture, and ownership of generated buildings; the line-of-sight audit found no occlusion path in the engine ([garrison](deep-dives/h1-h2-map-storage.md#generated-building-garrison)) | [WP1162](https://projects.reid-corp.com/work_packages/1162) |
| Track F (F5) | Structural integrity replaces hit points: sections collapse when unsupported, and a building is destroyed when no section stands; `SectionCollapsed` and `BuildingDestroyed` events | [WP1166](https://projects.reid-corp.com/work_packages/1166) |
| Track F (F5, F6) | Deformation and debris, a follow-up to WP1139 | [WP1163](https://projects.reid-corp.com/work_packages/1163) |
| Track F (F5, F6) | F5/F6 deep dive | [WP1139](https://projects.reid-corp.com/work_packages/1139) |

Track F's phase definitions are in [Track F](track-f-terrain-destruction.md).

## Cross-track dependencies

- R3 consumes B4a-5's runtime chunk model and H3's versioned map container through the H2
  interchange; R4 builds on H6's WorldBuilder read/write integration. The importer targets the
  interchange boundary instead of either storage implementation.
- R5 records its import time and peak memory through [B1](track-b-scale.md).
- R7 changes line of sight and detection that [Track W](track-w-western-front.md) W3a uses for
  multi-kilometre observation and artillery.
- [Track W](track-w-western-front.md) W3a (Sedan 1870) and W3b (Somme sector) consume the R2
  payload (`WI-B4b-18`) and R1 types (`WI-B4b-06`, `WI-B4b-16`); W3a owns the topology builder.
