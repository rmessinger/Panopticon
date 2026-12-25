# Deep Dive: Terrain Deformation (F1/F2/F3)

> Expands phases F1, F2, and F3 of
> [Track F: Object Physics, Deformable Terrain & Destruction](../track-f-terrain-destruction.md).
> Part of the [Large-Scale Simulation Roadmap](../README.md).
>
> Audience: human + agent. Sections 1 to 6 are the design; the appendix carries `file:line`
> grounding for agents writing or executing source tickets.

## Purpose

F1 to F3 make explosive weapon impacts lower the terrain: a data model for height deltas (F1), a
bounded render update (F2), and the weapon hook that sizes and places a crater (F3). This document
audits what `main` already provides, fixes the design choices, and lists the source tickets. It
changes four assumptions in the earlier track wording; section 1 states them.

## 1. Audit summary and corrections

| Earlier assumption | Finding on `main` | Consequence |
|---|---|---|
| F1 composes with B4a region deltas. | A B4a region delta is the WorldBuilder undo and redo contract (`HeightMapEdit : IMapEdit`, dense before and after rectangles). It is not a runtime structure and is not persisted as a delta. | F1 defines its own runtime delta layer. It shares the chunk addressing of B4a-5 and nothing else. |
| Deformation lands on the chunked heightmap. | `RuntimeTerrainChunkStore` has no production consumer. Simulation, navigation, and rendering all read the whole-grid `HeightMap` over `HeightMapData.Elevations`. | The delta layer writes through one small height-target interface implemented by both `HeightMap` and `RuntimeTerrainChunkStore`. |
| F1 and F3 cover crater and scorch profiles. | Scorch marks are [G11](g11-terrain-impact-decals.md) decals: client state, presentation only. | F owns height change only. Scorch is removed from the F1 and F3 wording. |
| F2 reuses B5 streaming and LOD. | Terrain streaming and LOD are the B4a-4 CDLOD path (`Panopticon.Terrain.Cdlod`). B5 has no terrain content. | F2 depends on B4a-4. B5 supplies only the 30 fps frame anchor. |
| F2 is a new rebuild pipeline. | `Terrain.OnHeightMapChanged(in RectangleF bounds)` already rebuilds only intersecting patches in both resident and streamed modes, synchronously and with no budget. | F2 is a queue, a budget, and three defect fixes around the existing hook. |
| F3 hooks `DamageModule`. | Damage is per object. `DamageInfoInput` carries no impact position or radius, and a blast with no victims makes no `AttemptDamage` call. | F3 hooks the weapon effect path as a nugget beside `DamageNugget`. |

## 2. Scope and non-goals

In scope: crater height deltas, their storage and query, the render update for changed heights,
and the weapon hook with its sizing parameters.

Out of scope, with the owning phase:

| Item | Owner |
|---|---|
| Scorch marks and other impact decals | [G11](g11-terrain-impact-decals.md). Crater dirt is an exposure mask in the deformation layer (section 5.3), not a decal. |
| Passability from crater slope, placement blocking, structure footprints | F6 |
| Physics terrain collider refresh | F4a |
| Saving and loading deltas, replay capture | F7 |
| Raised terrain other than crater rims and ejecta (berms, debris mounds) | Not planned; rims and ejecta are section 5.4. |
| Tile repainting of cratered cells | Not planned; no partial update path exists for the tile data texture. Crater dirt uses the separate exposure mask texture (section 5.3). |
| Structural destruction | F5 |

## 3. F1: deformation data model

### 3.1 Stamp

A deformation is a stamp: `TerrainDeformationStamp(Vector2 Center, float Radius, float Depth)` in
world metres. The profile is a paraboloid bowl:

```
delta(r) = -Depth * (1 - (r / Radius)^2)    for r < Radius, else 0
```

The steepest slope is `2 * Depth / Radius`, at the lip. One profile exists in F1. A stamp is
evaluated at lattice vertices only; the lattice spacing is 3.048 m, so a stamp of radius 3.048 m
moves about three vertices and one of radius 10 m about thirty-four. Stamps are clipped to the
lattice.

### 3.2 Composition

Each vertex stores an excavation depth `E` below its base height and a delta. A stamp with bowl
depth `p` at the vertex sets:

```
E' = min((E^k + p^k)^(1/k), MaxExcavation)
```

`k` is `TerrainExcavationRules.CompositionExponent`, default 2. `k = 1` sums stamp depths and
`k = infinity` keeps the deepest stamp. With `k = 2`, repeat hits on one spot reach 1.41, 1.73,
and 2.0 times the single-hit depth, and a glancing overlap adds little depth at the seam. The rule
models earth falling back into a deepening bowl. `E` is commutative and associative in the stamps;
the composed surface is not, because excavated earth is deposited as rim and ejecta (section
5.4).

A vertex inside a stamp is lowered to `base - E'` when it is above that surface; a vertex already
lower keeps its height. The composed height is always recomputed as `base + delta` from the stored
base, never accumulated on the previous composed value, so quantization does not drift.

Composition before 2026-12-16 was the lower envelope (`delta = min(delta, stampDelta)`). It was
replaced so that repeated shelling deepens a crater with diminishing returns and displaced earth
is conserved instead of erased.

### 3.3 Storage

`TerrainDeformationLayer` holds a sparse dictionary of `TerrainDeltaTile`, keyed by
`TerrainDeltaTileKey(int Tx, int Ty)`. A tile covers 16 by 16 lattice points with no shared edge,
aligned to the `TerrainPatch` grid and nested eight to a side inside a B4a `ChunkKey`
(`ChunkKey` = tile key divided by 8). A tile is allocated on first touch and holds:

- `float[] BaseHeights`: heights copied from the target at allocation (copy on write).
- `short[] DeltaCm`: delta in whole centimetres, signed: negative in bowls, positive under ejecta.
- `short[] ExcavationCm`: accumulated excavation `E` in whole centimetres, 0 to 32767.

A tile costs 2 KB. The worst case, every vertex of a map touched, is 8 bytes per vertex (8.4 MB
on a 1024 by 1024 map), so the layer needs no cap or eviction. Depth is bounded per stamp by
`TerrainDeformationSettings.MaxDepth` and per vertex by `TerrainExcavationRules.MaxExcavation`.

The layer does not own heights. It writes composed heights through `ITerrainHeightTarget`
(`GetHeight(int, int)`, `SetHeight(int, int, float)`):

| Target | Behaviour |
|---|---|
| `HeightMap` | New `SetHeight` rounds to the nearest elevation step (0.1905 m on 8-bit maps, about 0.012 m on 16-bit maps). Every existing reader sees the change with no code change. |
| `RuntimeTerrainChunkStore` | Existing `GetHeight` and `SetHeight` satisfy the interface. `SetHeight` already writes apron copies and marks chunks dirty. A deformed chunk stays resident until WP1018 adds a flush. |

The B4a editor contract and this layer do not interact at runtime. An editor session has no
deformation layer; a game session has no undo stack.

### 3.4 Query API

Height with deltas applied is the target's own height query: `HeightMap.GetHeight` or
`RuntimeTerrainChunkStore.GetHeight`. No caller changes. The layer adds:

| Member | Use |
|---|---|
| `Apply(in TerrainDeformationStamp)` returning `TerrainDeformationResult(Rectangle LatticeBounds, int ChangedVertices)` | The only mutator. |
| `GetDelta(int, int)`, `GetExcavation(int, int)`, `GetBaseHeight(int, int)` | Tests, F6 slope derivation, debugging. |
| `Tiles`, `Version` | F7 persistence payload and change detection. |

`TerrainLogic` owns the layer and is the simulation entry point:
`TerrainLogic.ApplyDeformation(in TerrainDeformationStamp)` applies the stamp, refreshes normals
once over the changed bounds (`HeightMap.RefreshNormalsInBoundedArea`), and raises
`HeightsChanged(Rectangle latticeBounds)` when at least one vertex changed. This follows the batch
pattern of the existing bounded writers: write, one normals refresh, one notification.

### 3.5 Determinism and consumers

Determinism is not a roadmap requirement. The design still avoids needless divergence: deltas are
integers, stamps apply in fixed logic frame order, and no random draw is involved.

| Consumer of height | F1 to F3 state | Owner of the rest |
|---|---|---|
| Height and normal queries (unit Z, projectile ground hit, waypoint Z) | Updated immediately; they read `HeightMap`. | Done in F1. |
| Passability masks (`Navigation` graph, `BlendTileData.Impassability`) | Unchanged. Passability on `main` is never derived from height at runtime. Default craters stay below the 45 degree impassable threshold (section 5.2), so this is consistent. | F6 subscribes to `HeightsChanged` and derives passability and placement blocking. |
| Physics terrain collider | Unchanged. The legacy backend queries terrain height directly and is correct. Bepu terrain chunks have no production registration yet. | F4a registers terrain and calls `IPhysicsWorld.SetTerrainChunk` for the 16-cell chunks intersecting `HeightsChanged` bounds. |
| Save games | Not saved. `TerrainVisual.Persist` writes whole-grid elevations as bytes and truncates 16-bit maps. | F7 persists `Tiles` and retires the byte path. |

## 4. F2: runtime mesh and rendering update

### 4.1 What is rebuilt

A height change alters, per affected `TerrainPatch`: the vertex buffer (position and normal),
`BoundingBox`, and the CPU `Triangles` used for picking. The index buffer is reused on the
resident path. No terrain material resource depends on height, so the tile data texture, blend
data, cliff details, and macro texture are not rebuilt.

Other height-derived presentation data:

| Data | State on `main` | F2 action |
|---|---|---|
| `CachedHeightRangeProvider` | Invalidated by bounds. | Keep. |
| Terrain decal meshes | Invalidated by bounds. | Keep. |
| Shadow decal meshes (`ShadowDecalRenderer`) | Not invalidated. | Invalidate by bounds. |
| Road meshes (`RoadCollection`) | Built once at load. | Rebuild road segments intersecting the bounds. |

### 4.2 Dirty tracking and budget

`Terrain` subscribes to `TerrainLogic.HeightsChanged`. `OnHeightMapChanged(bounds)` no longer
rebuilds inline; it invalidates decals and height ranges as today and adds the intersecting patch
coordinates to `TerrainDirtyRegionQueue`, a set keyed by level-0 patch coordinate. Duplicate
changes to one patch within a frame collapse to one rebuild.

`Terrain.Update` drains the queue nearest the camera first, at most
`TerrainDirtyRegionQueue.MaxRebuildsPerFrame` patches per frame (default 8). The remainder carries
over. A single crater touches one to four patches and is therefore drawn on the first rendered
frame after the impact. The frame anchor is the roadmap's 30 fps, 33.3 ms; the default is
confirmed by measuring patch build cost in the first F2 ticket and recorded there.

`Terrain.FlushDirtyRegions()` drains without a budget for load-time writers (bridge clearance,
path decisions, building placement during load) and for tests.

Headless hosts do not call `Terrain.Update`. The queue then only accumulates patch keys, bounded by
the patch count, and no GPU work runs in the logic tick. This removes the synchronous vertex buffer
rebuild that resident mode performs inside the logic tick today.

### 4.3 LOD interaction

In streamed mode a drained patch coordinate maps to lattice bounds, and every selected CDLOD node
at any level whose footprint intersects is rebuilt. Height range invalidation happens at enqueue
time, so the next `CdlodQuadtree.Select` sees the new error and may refine around a crater. Morph
is baked on the CPU, so a rebuilt node takes the current morph factor.

`TerrainPatchStreamer.ForgetIntersecting` drops patches from the render bucket at once, which can
leave a one-frame hole. F2 replaces this with mark-stale: the old patch stays drawn until its
replacement is built in the same or a later `Update`.

### 4.4 Defects fixed in passing

- The resident replacement patch is not registered for disposal.
- `HeightMap.LowerHeight` refreshes only the written vertex normal; neighbours go stale. Callers
  move to the bounded refresh.
- The streamed-mode hole above.

## 5. F3: weapon-driven deformation

### 5.1 Hook point

A new `CraterNugget : WeaponEffectNugget` is appended to `WeaponTemplate.Nuggets` when the
template resolves a crater (section 5.2). It runs once per fire, which avoids the double
application a hook inside `DamageNugget.Execute` would get from two-ring weapons.
`FiringWeaponState` skips it at launch under the same `DeliversDamageViaProjectile` rule as
`DamageNugget`, so for projectile weapons it runs when the warhead fires at detonation.

The blast centre follows the `DamageNugget` rule: the direct target position, else the projectile
position, else the target position. The nugget calls `TerrainLogic.ApplyDeformation` when all
guards pass:

- `Configuration.TerrainDeformation` is true (the default). Navigation and the physics terrain
  collider ignore crater slopes until F6 and F4a.
- The centre is within half the crater radius above the terrain height. Air bursts and hits on
  aircraft leave no crater.
- The centre is not on a bridge layer and not under water.

Not covered in F3: `FireWeaponUpdate.FireAreaWeapon`, which bypasses weapon nuggets, and explosion
sources not yet implemented on `main` (OCL payloads, mines, demo traps). They gain craters when
they route through `Weapon.Fire`.

The crater is simulation state and must not be applied from an `FXList` nugget, which is a
one-way presentation command.

### 5.2 Which weapons and how large

Engine defaults, in `TerrainDeformationSettings`, apply to unmodified content:

| Rule | Default |
|---|---|
| Explosive damage types | `Explosion`, `InfantryMissile`, `JetMissiles`, `StealthjetMissiles`, `AuroraBomb`, `LandMine` |
| Crater radius | `0.5 * LargestRingRadius`, at most 15 m. `LargestRingRadius` is the largest `DamageNugget` radius on the weapon, primary or secondary. |
| Minimum crater radius | 3.048 m (one lattice cell); a smaller default radius gives no crater |
| Crater depth | `0.25 * radius`, at most `MaxDepth` = 3 m |

With depth at a quarter of the radius the lip slope is 0.5, about 27 degrees, below the 45 degree
impassable threshold used by the offline mask generator. Small arms, flame, poison, radiation,
armour piercing, and beam weapons never deform.

`TerrainDeformationSettings.Resolve(WeaponTemplate)` returns `CraterSize?` (radius and depth in
metres, null for no crater). The explosive type check uses the primary damage ring. An explicit
override is used as written and bypasses `MinRadius`.

Overrides, in the order the content conventions require:

1. `WeaponTemplate.CraterRadius` and `WeaponTemplate.CraterDepth` (`float?`, metres, internal
   setter). Null means the default rule; zero disables the crater for that weapon.
2. Optional `Authored<T>` fields of the same names on `WeaponRecord`, applied by
   `UnitCombatMaterializer.Materialize`. Additive optional fields keep the H4 schema major version.
3. Optional INI keys `CraterRadius` and `CraterDepth` in the weapon parse table for mod content.
   Shipped INI is not edited.

The first F3 ticket records which stock Generals weapons qualify under the defaults.

### 5.3 Crater dirt exposure mask

Crater dirt is a per-texel exposure mask stored in the F1 deformation layer, not a decal. Each
`TerrainDeltaTile` holds a lazily allocated 64 by 64 byte mask: 4 texels per lattice cell per axis,
about 0.76 m per texel, 4 KB per touched tile. Only tiles the disc intersects allocate a tile or a
mask. `TerrainDeformationLayer.Apply` writes a soft disc of radius `1.2 * stamp.Radius` with a noisy
edge. The edge noise comes from `TerrainNoise` (value noise seeded by the stamp centre), so it is
stable for a given impact point and uses no logic random draws. Disc texels compose by max: order
independent and idempotent. Ejecta exposure (section 5.4) follows the ground's total rise, which
depends on impact order. A stamp that changes no height writes no exposure. The read API is
`GetExposure(texelX, texelY)` and `CopyExposure(bounds, destination)`;
`TerrainDeformationResult.ExposureTexelBounds` is the changed texel rectangle.

`TerrainLogic` raises `ExposureChanged(Rectangle)` after `HeightsChanged`; `CraterApplied` stays
as the stamp-level event. `Terrain` owns a whole-map R8 texture sized lattice width x 4 by
lattice height x 4, zero-initialised, bound as the exposure mask in the terrain material set. On
`ExposureChanged` only the changed rectangle is uploaded with a partial `UpdateTexture`. The
texture is resident for the map lifetime and is not streamed; the known B4a streaming cost is
`16 * latticeWidth * latticeHeight` bytes (about 4 MB on a 513 by 513 lattice, about 17 MB on
1025 by 1025).

`Terrain.frag` samples the mask at the lattice position and lerps the base albedo toward the dirt
texture before lighting and macro texture. The dirt texture is the map's own: the first entry of
`BlendTileData.Textures` whose name contains `dirt` (case-insensitive), else the stock
`DirtType1` tile (`TXDirt01a.tga`) appended to the terrain texture array, sampled with the same
lattice tiling as the base textures. `Road.frag` samples the same mask from the world position
and fades the road alpha out where exposure is high, so roads break up inside craters and the
dirt beneath shows through.

Scorch marks remain G11 decals drawn on top. Craters add no `TerrainDecalStore` entries and do
not count against the decal limit (`GraphicsSettings.TerrainDecalLimit`). Persisting the mask in
saves is F7: the mask lives in the layer, so saving the deltas saves it. A per-map dirt texture
override is deferred.

### 5.4 Excavation and ejecta

A crater displaces earth instead of erasing it. `TerrainDeformationLayer.Apply` runs in two
steps per stamp:

1. Excavate. Each vertex inside the radius updates `E` by the section 3.2 rule and is lowered to
   `base - E` if above it. The removed volume is the sum of the actual height drops, so ejecta from
   an earlier crater that fell into the bowl is dug out again, and a partly overlapping stamp
   counts only its new part. A zero-depth stamp changes nothing.
2. Deposit. The removed volume times `EjectaFactor` is spread over vertices between
   `RimInnerRadiusFactor * Radius` and `EjectaOuterRadiusFactor * Radius` that this stamp did not
   lower. Weight per vertex is `(Radius / r)^3` scaled by `1 + EdgeNoise * n`, where `n` is
   `TerrainNoise` in -1 to 1 seeded by the stamp centre. Most volume lands on the rim and thins
   outward; ejecta landing in an older bowl partly fills it.

`TerrainExcavationRules` is a record passed to the layer constructor:

| Rule | Default |
|---|---|
| `CompositionExponent` | 2 |
| `MaxExcavation` | 7.5 m (2.5 times `TerrainDeformationSettings.MaxDepth`) |
| `EjectaFactor` | 1.0 (volume conserved; above 1 models loosened earth, below 1 compaction) |
| `RimInnerRadiusFactor` | 0.85 |
| `EjectaOuterRadiusFactor` | 2.5 |
| `EdgeNoise` | 0.25 |
| `EjectaExposureThickness` | 0.25 m |

Volume is balanced in layer units: centimetres of delta times lattice cell area. The deposit
total is `removed - round(removed x (1 - EjectaFactor))` centimetres, which equals the rounded
removed total times `EjectaFactor` away from half-centimetre ties and keeps the layer-wide delta
sum at exactly `-round(removed x (1 - EjectaFactor))`. Largest remainder distribution makes the
integer sum exact. A `HeightMap` target rounds to its elevation step (0.1905 m on 8-bit maps),
so thin outer ejecta is invisible there while the layer still records it.

Deposit exclusions come from `ITerrainDepositFilter.CanDeposit(int x, int y)`, an optional
argument to `Apply`:

| Excluded vertex | Handling |
|---|---|
| Outside the lattice | Weight is kept in the normalisation and its share is dropped. |
| Under a structure footprint, a generated bridge deck, or water | Weight is removed from the normalisation, so the share goes to the remaining vertices. If none remain, the volume is dropped. |

`CraterNugget` supplies `CraterDepositFilter`, built once per stamp from structure colliders
returned by `PartitionCellManager.QueryObjects` over the ejecta bounds,
`TerrainLogic.GetGeneratedBridgeSurfaceHeight`, and `TerrainLogic.IsUnderwater`. Scripted stamps
(capture profiles, tests) pass no filter. Excavation inside the bowl is unchanged by the filter;
the section 5.1 guards already reject bridge and water centres.

`TerrainDeformationResult.LatticeBounds` and `HeightsChanged` cover the ejecta extent,
`EjectaOuterRadiusFactor * Radius`, so normals, patches (section 4), shadow decals, and roads
refresh over the rim. A 15 m crater changes heights over a 75 m wide square.

The exposure mask (section 5.3) also covers ejecta: outside the bowl disc a texel takes `clamp(rise
/ EjectaExposureThickness, 0, 1)`, where `rise` is the texel's interpolated height above the base
ground after the stamp, so thin deposits from repeated impacts add up to full dirt. Composition
stays per-texel max. A texel takes the max of the disc value and the ejecta value, and the bilinear
interpolation carries a thin tail up to about one cell beyond the ring.

Slopes: a single default crater keeps the 27 degree lip slope of section 5.2 plus a rim of about
a third of the depth. Repeat hits deepen a bowl toward `MaxExcavation` and can exceed the 45
degree threshold. Passability from slope remains F6.

Units are not moved to the new surface. Units over a bowl keep their height and units on a rim
are partly buried until knock-back exists. Knock-back of units standing inside the crater radius,
scaled by the strength of the weapon, is a follow-up outside Track F.

### 5.5 Crater ejecta burst

`CraterEjectaBurst` subscribes to `TerrainLogic.CraterApplied`, the stamp-level event raised last by
`ApplyDeformation`, after heights, normals, and the exposure mask are updated. Weapon craters and
scripted stamps play alike. Weapon detonation FX (the scorch decal through G11) are unchanged. The
burst is created in the `Scene3D` constructor after `ParticleSystemManager`.

For each stamp, the burst looks up the stock `MortarDebris` and `MortarDust` templates by name
through `AssetStore.FXParticleSystemTemplates`. A missing template (mods, other games) is skipped
silently; shipped INI is not edited. Both systems are created at the crater centre at the deformed
surface height (`HeightMap.GetHeight` at the stamp centre) through `ParticleSystemManager.Create`.
The scale is `clamp(SizeFactor * radius / ReferenceRadius, MinScale, MaxScale)`, applied as a per-instance
`ParticleSystem.BurstScale` multiplier on particle size, size growth rate, and emission velocity.
Burst count, lifetime, gravity, drift, and damping stay stock, and the shared template is never
changed.

The burst holds no simulation state and draws no logic random numbers. Particle randomness comes
from the engine's particle generator, so same-seed runs are unchanged. `ParticleSystemManager`
exists only with a `Scene3D`, so mocked and headless hosts create no system. The scale is not
written to saves, so a system restored from a save plays at scale 1 for its remaining life.

| Rule | Default |
|---|---|
| `DebrisTemplateName` | `MortarDebris` |
| `DustTemplateName` | `MortarDust` |
| `ReferenceRadius` | 15 m, the default maximum crater radius (`TerrainDeformationSettings.MaxRadius`). The stock list `WeaponFX_BattleshipTargetExplode` pairs the burst with a `TerrainScorch` `Radius` of 15 legacy units, 4.57 m in original scale (WP1185 converts that nugget), not a 15 m blast. |
| `SizeFactor` | 1.0 (the stock size; particle templates convert to metres at parse time) |
| `MinScale` | 0.35 (about a third of the stock size, for craters of 5.25 m and below) |
| `MaxScale` | 1.5 (reached at 22.5 m; above it the fastest stock debris is still airborne when its 100-frame lifetime ends, because the burst scale leaves gravity unchanged) |

## 6. Decisions and source tickets

Decisions are recorded in [open-questions.md](../open-questions.md) under "Terrain deformation
model", "Terrain deformation rendering", "Weapon craters", "Crater dirt", and "Crater excavation
and ejecta".

| Phase | OpenProject | Ticket | Follows |
|---|---|---|---|
| F1 | 1167 | Delta layer, stamp, tiles, and `ITerrainHeightTarget`, tested against `RuntimeTerrainChunkStore` with no renderer | this deep dive |
| F1 | 1168 | `HeightMap.SetHeight`, `TerrainLogic.ApplyDeformation`, bounded normals refresh, `HeightsChanged` | 1167 |
| F2 | 1169 | `TerrainDirtyRegionQueue`, budgeted drain in `Terrain.Update`, `FlushDirtyRegions`, resident path | 1168 |
| F2 | 1170 | Streamed path: mark-stale replacement instead of forget, LOD refinement check | 1169 |
| F2 | 1171 | Shadow decal and road mesh refresh over changed bounds | 1169 |
| F3 | 1172 | Crater parameters on `WeaponTemplate`, defaults, `WeaponRecord` and INI overrides, stock weapon table | 1167 |
| F3 | 1173 | `CraterNugget`, guards, `Configuration.TerrainDeformation`, impact tests | 1172, 1168 |
| F3 | 1174 | Crater dirt exposure mask: layer mask, whole-map exposure texture, terrain and road shader dirt, installed tests | 1168 |
| F3 | 1179 | Excavation accumulation with `CompositionExponent`, ejecta deposit with exact volume balance, `ITerrainDepositFilter`, exposure over ejecta | 1174 |
| F3 | 1180 | `CraterDepositFilter` for structures, bridge decks, and water; ejecta bounds in `HeightsChanged`; rim evidence | 1179 |
| F3 | 1181 | `CraterEjectaBurst`: stock `MortarDebris` and `MortarDust` at each new crater's centre, per-instance radius scaling | 1174 |

## Architecture Diagrams

Types marked `<<F1>>`, `<<F2>>`, or `<<F3>>` are new in that phase. Members marked `+new` are
added to existing types. Everything else exists on `main` in `src/Panopticon.Simulation`.

### F1 class diagram

```mermaid
classDiagram
    class TerrainDeformationStamp {
        <<F1>>
        +Vector2 Center
        +float Radius
        +float Depth
    }
    class TerrainDeformationResult {
        <<F1>>
        +Rectangle LatticeBounds
        +int ChangedVertices
        +Rectangle ExposureTexelBounds
    }
    class TerrainDeltaTile {
        <<F1>>
        +float[] BaseHeights
        +short[] DeltaCm
        +short[] ExcavationCm
        +byte[] Exposure
        +ExposureTexelsPerCell int
    }
    class TerrainExcavationRules {
        <<F3>>
        +float CompositionExponent
        +float MaxExcavation
        +float EjectaFactor
        +float RimInnerRadiusFactor
        +float EjectaOuterRadiusFactor
        +float EdgeNoise
        +float EjectaExposureThickness
    }
    class ITerrainDepositFilter {
        <<F3>>
        +CanDeposit(int x, int y) bool
    }
    class TerrainDeformationLayer {
        <<F1>>
        +Apply(TerrainDeformationStamp, ITerrainDepositFilter filter) TerrainDeformationResult
        +GetDelta(int x, int y) float
        +GetExcavation(int x, int y) float
        +GetBaseHeight(int x, int y) float
        +GetExposure(int texelX, int texelY) byte
        +CopyExposure(Rectangle bounds, byte[] destination)
        +Tiles
        +Version int
    }
    class ITerrainHeightTarget {
        <<F1>>
        +GetHeight(int x, int y) float
        +SetHeight(int x, int y, float value)
    }
    class ITerrainLatticeSampler {
        <<interface>>
        +GetHeight(int latticeX, int latticeY) float
    }
    class HeightMap {
        +GetHeight(int x, int y) float
        +GetHeight(float x, float y) float
        +GetNormal(float x, float y) Vector3
        +RefreshNormalsInBoundedArea(int firstX, int firstY, int lastX, int lastY)
        +SetHeight(int x, int y, float value) +new
    }
    class HeightMapData {
        +ushort[,] Elevations
        +float VerticalScale
    }
    class RuntimeTerrainChunkStore {
        +GetHeight(int latticeX, int latticeY) float
        +SetHeight(int latticeX, int latticeY, float value)
        +DirtyKeys
    }
    class TerrainLogic {
        +HeightMap HeightMap
        +Deformation TerrainDeformationLayer +new
        +ApplyDeformation(TerrainDeformationStamp) +new
        +HeightsChanged event +new
    }

    TerrainLogic --> HeightMap
    TerrainLogic --> TerrainDeformationLayer
    TerrainDeformationLayer --> ITerrainHeightTarget : writes composed height
    TerrainDeformationLayer o-- TerrainDeltaTile : sparse by tile key
    TerrainDeformationLayer ..> TerrainDeformationStamp
    TerrainDeformationLayer ..> TerrainDeformationResult
    TerrainDeformationLayer --> TerrainExcavationRules
    TerrainDeformationLayer ..> ITerrainDepositFilter : ejecta exclusions
    ITerrainHeightTarget <|.. HeightMap
    ITerrainHeightTarget <|.. RuntimeTerrainChunkStore
    ITerrainLatticeSampler <|.. HeightMap
    HeightMap --> HeightMapData
```

### F1 sequence: apply and query

```mermaid
sequenceDiagram
    participant Caller as Sim caller
    participant TL as TerrainLogic
    participant Layer as TerrainDeformationLayer
    participant Tile as TerrainDeltaTile
    participant HM as HeightMap

    Caller->>TL: ApplyDeformation(stamp)
    TL->>Layer: Apply(stamp)
    loop each lattice vertex inside the radius
        Layer->>Tile: allocate on first touch, copy base from HM.GetHeight
        Layer->>Tile: ExcavationCm = min((E^k + p^k)^(1/k), MaxExcavation)
        opt composed height above base - E
            Layer->>Tile: DeltaCm = -E, add drop to removed volume
        end
    end
    loop each vertex in the ejecta ring not lowered by this stamp
        Layer->>Layer: weight (R / r)^3 with edge noise, skip if filter rejects
    end
    Layer->>Tile: DeltaCm += share of removed volume x EjectaFactor (largest remainder)
    loop each changed vertex
        Layer->>HM: SetHeight(x, y, base + delta)
    end
    loop each exposure texel in the bowl disc or under ejecta
        Layer->>Tile: allocate mask on first touch, Exposure = max(Exposure, stampExposure)
    end
    Layer-->>TL: TerrainDeformationResult with ExposureTexelBounds
    opt ChangedVertices > 0
        TL->>HM: RefreshNormalsInBoundedArea(bounds)
        TL-->>Caller: HeightsChanged(latticeBounds) to subscribers
        TL-->>Caller: ExposureChanged(texelBounds) to subscribers
    end
    Caller->>HM: GetHeight(x, y)
    HM-->>Caller: deformed height
```

### F2 class diagram

```mermaid
classDiagram
    class Terrain {
        +HeightMap HeightMap
        +Update(...)
        ~OnHeightMapChanged(RectangleF bounds)
        +FlushDirtyRegions() +new
    }
    class TerrainDirtyRegionQueue {
        <<F2>>
        +int MaxRebuildsPerFrame
        +Enqueue(Rectangle latticeBounds)
        +Drain(Vector3 cameraPosition, int budget)
        +Count int
    }
    class TerrainPatch {
        +BoundingBox
        +Triangles
        +Bounds
    }
    class TerrainPatchStreamer {
        +Update(CdlodSelection)
        +ForgetIntersecting(Rectangle, int, int)
        +MarkStaleIntersecting(Rectangle, int, int) +new
    }
    class CachedHeightRangeProvider {
        +GetHeightRange(CdlodNode)
        +Invalidate(Rectangle)
    }
    class CdlodQuadtree {
        +Select(CdlodCamera, CdlodSelection previous)
    }
    class TerrainPatchGeometry {
        +Build(HeightMap, CdlodNode, float morph, CdlodEdges)
    }
    class TerrainDecalRenderer {
        +Invalidate(RectangleF bounds)
    }
    class ShadowDecalRenderer {
        +Invalidate(RectangleF bounds) +new
    }
    class TerrainLogic {
        +HeightsChanged event
    }

    TerrainLogic ..> Terrain : HeightsChanged
    Terrain --> TerrainDirtyRegionQueue
    Terrain --> TerrainPatch : rebuilds resident
    Terrain --> TerrainPatchStreamer : streamed
    Terrain --> CachedHeightRangeProvider
    Terrain --> CdlodQuadtree
    Terrain --> TerrainDecalRenderer
    Terrain --> ShadowDecalRenderer
    TerrainPatchStreamer ..> TerrainPatchGeometry
    CdlodQuadtree ..> CachedHeightRangeProvider
```

### F2 sequence: change to drawn patch

```mermaid
sequenceDiagram
    participant TL as TerrainLogic
    participant T as Terrain
    participant Q as TerrainDirtyRegionQueue
    participant HR as CachedHeightRangeProvider
    participant D as TerrainDecalRenderer
    participant S as TerrainPatchStreamer
    participant P as TerrainPatch

    TL-->>T: HeightsChanged(latticeBounds)
    T->>D: Invalidate(bounds)
    T->>HR: Invalidate(latticeBounds)
    T->>Q: Enqueue(latticeBounds)
    Note over T,Q: logic tick ends, no GPU work
    T->>T: Update (render frame)
    T->>Q: Drain(camera, MaxRebuildsPerFrame)
    alt resident mode
        T->>P: recreate patch from HeightMap, swap in bucket, dispose old
    else streamed mode
        T->>S: MarkStaleIntersecting(latticeBounds)
        T->>S: Update(selection)
        S->>P: build replacement, then retire stale patch
    end
    Note over Q: patches over budget stay queued for the next frame
```

### F3 class diagram

```mermaid
classDiagram
    class WeaponEffectNugget {
        <<abstract>>
        ~Execute(WeaponEffectExecutionContext context)
    }
    class DamageNugget {
        +Damage
        +Radius
        +DamageType
    }
    class ProjectileNugget
    class CraterNugget {
        <<F3>>
        ~Execute(WeaponEffectExecutionContext context)
    }
    class WeaponTemplate {
        +Nuggets
        +DeliversDamageViaProjectile bool
        +CraterRadius float? +new
        +CraterDepth float? +new
    }
    class TerrainDeformationSettings {
        <<F3>>
        +ExplosiveDamageTypes
        +RadiusFactor
        +DepthFactor
        +MinRadius
        +MaxRadius
        +MaxDepth
        +Resolve(WeaponTemplate) CraterSize?
    }
    class WeaponRecord {
        +CraterRadius Authored +new
        +CraterDepth Authored +new
    }
    class UnitCombatMaterializer {
        +Materialize(WeaponRecord, UnitImportResolution, UnitMaterializationContext)
    }
    class FiringWeaponState
    class BezierProjectileBehavior {
        +CheckForHit(...)
        +FireWarhead(...)
    }
    class Configuration {
        +TerrainDeformation bool +new
    }
    class TerrainLogic {
        +ApplyDeformation(TerrainDeformationStamp)
        +CraterApplied event +new
        +ExposureChanged event +new
    }
    class Terrain {
        ~OnExposureChanged(Rectangle) +new
        +Texture ExposureMask +new
    }
    class TerrainDeformationLayer {
        <<F1>>
        +CopyExposure(Rectangle bounds, byte[] destination)
    }

    WeaponEffectNugget <|-- DamageNugget
    WeaponEffectNugget <|-- ProjectileNugget
    WeaponEffectNugget <|-- CraterNugget
    class CraterDepositFilter {
        <<F3>>
        +CanDeposit(int x, int y) bool
    }
    class ITerrainDepositFilter {
        <<F3>>
    }
    class CraterEjectaBurst {
        <<F3>>
        +OnCraterApplied(TerrainDeformationStamp)
    }
    class CraterEjectaBurstSettings {
        <<F3>>
        +ScaleFor(radius) float
    }
    class ParticleSystem {
        +BurstScale float +new
    }
    ITerrainDepositFilter <|.. CraterDepositFilter
    CraterNugget ..> CraterDepositFilter : structures, bridges, water
    WeaponTemplate o-- WeaponEffectNugget
    UnitCombatMaterializer ..> WeaponRecord
    UnitCombatMaterializer ..> WeaponTemplate : sets crater overrides
    FiringWeaponState ..> WeaponEffectNugget : Execute
    BezierProjectileBehavior ..> FiringWeaponState : warhead Fire
    CraterNugget ..> TerrainDeformationSettings : Resolve
    CraterNugget ..> Configuration
    CraterNugget ..> TerrainLogic : ApplyDeformation
    TerrainLogic ..> Terrain : ExposureChanged
    Terrain ..> TerrainDeformationLayer : CopyExposure
    TerrainLogic ..> CraterEjectaBurst : CraterApplied
    CraterEjectaBurst ..> CraterEjectaBurstSettings : ScaleFor
    CraterEjectaBurst ..> ParticleSystem : Create at crater centre
```

### F3 sequence: projectile impact to crater

```mermaid
sequenceDiagram
    participant B as BezierProjectileBehavior
    participant W as Weapon (warhead)
    participant F as FiringWeaponState
    participant DN as DamageNugget
    participant CN as CraterNugget
    participant S as TerrainDeformationSettings
    participant TL as TerrainLogic
    participant T as Terrain
    participant CEB as CraterEjectaBurst

    B->>B: CheckForHit, Detonate
    B->>W: FireWarhead: SetTarget, Fire
    W->>F: OnEnterStateImpl
    F->>DN: Execute(context) for each damage ring
    DN->>DN: AttemptDamage on victims
    F->>CN: Execute(context) once
    CN->>S: Resolve(template)
    alt crater resolved and guards pass
        CN->>TL: ApplyDeformation(stamp at blast centre)
        TL-->>T: ExposureChanged(texel rect)
        T->>T: UpdateTexture(exposure mask rect)
        TL-->>CEB: CraterApplied(stamp)
        CEB->>CEB: Create MortarDebris and MortarDust at the crater centre, scaled by radius
    else no crater
        Note over CN: non-explosive type, radius below one cell, air burst, bridge, water, or flag off
    end
    B->>B: detonationFX.Execute (scorch decal through G11)
```

## Appendix: Current code (agent context)

Paths are under `src/Panopticon.Simulation` unless stated. Line numbers are from `main` at
`21e6f24c1`.

| Fact | Location |
|---|---|
| Whole-grid elevations, vertical scale | `Data/Map/HeightMapData.cs:8`, `:33` |
| Height queries, `LowerHeight`, `SetElevation`, bounded normals refresh | `Terrain/HeightMap.cs:45`, `:58`, `:67`, `:93`, `:127`, `:231` |
| Lattice sampler interface | `Terrain/ITerrainLatticeSampler.cs:5` |
| `TerrainLogic` owns `HeightMap`; persists no heights | `Terrain/TerrainLogic.cs:18`, `:151`, `:236` |
| Whole-grid byte persistence | `Terrain/TerrainVisual.cs:53` |
| Bounded writers to copy | `Terrain/Terrain.cs:325` (`SetMaxHeight`); `BridgeSurface.cs:810` (`MergeAndApply`); `Scene3D.cs:366` (`ApplyPathDecisions`) |
| Chunk store height get and set | `Terrain/RuntimeTerrainChunkStore.cs:130`, `:177` |
| Chunk key and geometry | `Content/Importing/Maps/Types/ChunkKey.cs:6`; `MapChunkGeometry` |
| Editor region delta | `src/Panopticon.Tools.WorldBuilder.Core/HeightMapEdit.cs:8`; [B4a contract](b4a-larger-maps.md) |
| Patch size, bounded change hook, patch creation | `Terrain/Terrain.cs:65`, `:361`, `:416`, `:496` |
| Patch buffers and pick triangles | `Terrain/TerrainPatch.cs:11`, `:123` |
| CDLOD selection, streamer, geometry build | `Terrain/Cdlod/` (`CdlodQuadtree`, `TerrainPatchStreamer`, `TerrainPatchGeometry`, `CachedHeightRangeProvider`) |
| Per-frame terrain update | `Scene3D.cs:559` |
| Decal store and bounded invalidation | `Terrain/Decals/TerrainDecalStore.cs:7`; `TerrainDecalRenderer` |
| Navigation passability, collider-driven update | `Navigation/Navigation.cs:14`, `:319` |
| Offline slope thresholds | `Panopticon.Geospatial.Generation.TerrainMaskGenerator` (`SlopeThresholds`) |
| Physics terrain chunk API | `src/Panopticon.Physics/IPhysicsWorld.cs:6`; [terrain colliders](../plans/physics-seam.md#terrain-colliders) |
| Nugget base and firing loop skip rule | `Logic/Object/Weapon/WeaponEffects/WeaponEffectNugget.cs:5`; `Logic/Object/Weapon/WeaponStates/FiringWeaponState.cs:43` |
| Blast centre rule | `Logic/Object/Weapon/WeaponEffects/DamageNugget.cs:126`, `:168` |
| Exposure event and mask upload | `Terrain/TerrainLogic.cs` (`ExposureChanged`), `Terrain/Terrain.cs` (`OnExposureChanged`), `Terrain/Deformation/TerrainDeformationLayer.cs` (`Apply` exposure disc), `Terrain/Deformation/TerrainNoise.cs` |
| Ground hit, warhead fire | `Logic/Object/Behaviors/BezierProjectileBehavior.cs:146` (`CheckForHit`), `:297` (`FireWarhead`) |
| Weapon template, engine-only field precedent | `Logic/Object/Weapon/WeaponTemplate.cs:13`, `:294` (`MeasuresRangeOnGround`) |
| Weapon record | `Content/Importing/Units/WeaponRecord.cs:9` |
| Damage types | `Logic/Object/Damage/DamageType.cs:7` |
| Game configuration | `Configuration.cs:11` |
| Impact test template | `test/Panopticon.Simulation.Tests/Logic/Object/Weapon/ProjectileDamageTimingTests.cs` |
| Chunk store and streaming tests | `test/Panopticon.Simulation.Tests/Terrain/RuntimeTerrainChunkStoreTests.cs`, `TerrainStreamingTests.cs` |
