# Deep Dive: W3a Sedan 1870

> Expands phase W3a of [Track W: Western Front Simulation](../track-w-western-front.md).
> Builds on [W2](w2-fidelity-promotion.md) and [B4b](r-real-world-maps.md). Precedes
> [W3b](w3b-somme-sector.md).
>
> Audience: human + agent design for `WI-W3a-01..31`.

Purpose: simulate the Battle of Sedan (Franco-Prussian War, 31 August to 2 September 1870) as the
first geospatial battle of Track W. It is a large-scale proof of concept before the Somme: about
320,000 soldiers, each one `GameObject`, on real terrain, driven by a historical order of battle
and a historical orders timeline, with the outcome left to emerge. W3a also owns the generic
geospatial topology builder that [W3b](w3b-somme-sector.md) reuses.

---

## 1. Decisions applied

| Decision | W3a application |
|---|---|
| Placement | W3a is the first geospatial battle. The former W3 Somme sector becomes W3b and depends on W3a. |
| Representation | All-tactical reference, one `GameObject` per soldier, plus W2 aggregate and mixed-fidelity comparison arms. |
| Forces | Historical order of battle to battalion, battery, and squadron, with provenance per entry. Lower echelons expand from period organization templates to the platoon floor. |
| Command | Historical orders timeline, delivered by mounted courier or field telegraph with simulated latency. Recipient policies execute, adapt, or reject on arrival. Outcome emerges. |
| Content | Period weapons and unit kinds as domain-shipped definitions. Generals models are visual placeholders. |
| Time span | 31 August 00:00 to 2 September 12:00 local mean time, 60 h. |
| Acceptance | Measure only. Historical figures are a reference, never a threshold. |
| Extent | Lat 49.58-49.82 N, lon 4.72-5.20 E, about 27 km north-south by 35 km east-west. Includes Mézières, Donchery, Carignan, Mouzon, and a Belgian strip north of Fleigneux. |
| Projection and scale | UTM 31N, EPSG:32631, `metersPerGameUnit` 0.3048, B4b lattice spacing 3.048 m. About 89 x 69 chunks. |
| DEM | IGN RGE ALTI 1 m for France and the Wallonia 1 m DTM for the Belgian strip, both reprojected and mosaicked by the operator with `gdalwarp`. About 924M samples, about 3.7 GB float32. |
| Vertical datum | `NGF-IGN69`. The operator shifts Belgian heights from Ostend (TAW) by a constant offset, recorded in the manifest. |
| Vectors | Modern OSM-derived roads, rivers, woods, and villages. Operator-digitized 1870 features from public-domain staff maps: rail as of 1870, bridges, pontoon crossings, the Sedan fortress, inundations, and the 1870 border. |
| Grid | 1000 m regions of 8 x 8 cells of 125 m, as in W3b. |
| Artillery | Tactical: each gun is a crew-served direct-fire `GameObject` with line of sight. Differs from W2, where artillery stays operational. |
| Fire resolution | Seeded per-shot hit probability from a range table behind a new weapon hit-resolution seam. Shells burst with a lethal radius. |
| Save/load | None. W6 owns snapshots. The scale probe gates the reference run's wall-clock budget. |

## 2. Relationship to W1, W2, and W3b

- W1 supplies formations, headquarters, `FormationOrder`, `CommLink`, `CommandSystem`, movement,
  logistics, aggregate combat, and morale. W3a adds comm types, order kinds, and 1870 parameters.
- W2 supplies activation policies, promotion, soldier placement, casualty classification,
  `SoldierAmmoModule`, demotion, and the reference/mixed/aggregate run families. W3a widens the
  tactical layer with period weapons, artillery, cavalry, line of sight, and surrender.
- W3b reuses the W3a topology builder, grid, feature mapping, and A5 geospatial rendering, and
  adds only Somme inputs, validation, and front-line bands.

## 3. Input package

W3a consumes the B4b standalone payload until H3 exists. The payload is the boundary, not the
operator's raw data. This contract applies to W3b unchanged.

Required payload metadata:

- `GeospatialMapTransform` with EPSG code, `metersPerGameUnit`, and `verticalDatum`;
- `LocalMapGrid` chunk layout and projected bounds;
- generated terrain chunks, material chunks, masks, and generated features;
- generated features with stable `SourceId`, geometry kind, source layer, source attributes, and
  payload-local coordinates;
- report entries for control points, source hashes, sample spacing, no-data handling, and
  chunk-count summary.

Operator-local acquisition, digitizing, and reprojection steps stay in investigation cards. No IGN,
NGI, or OSM extract, digitized vector, generated payload, or reprojected raster is committed.

## 4. Topology derivation

`WesternFrontTopologyBuilder` reads `GeneratedMapPayload` and produces the W0/W1 topology model.
The builder is generic; per-scenario options select layers and band rules.

Rules:

1. The selected extent becomes one sector group. An optional band layer splits it into bands:
   W3b uses 1916 front-line polylines; W3a uses none and starts with one band per side's initial
   assembly areas.
2. A regular 1000 m projected grid creates `region:` keys. Grid cells that intersect the playable
   extent are retained.
3. Each region creates 8 x 8 `cell:` keys. Cell edges are 125 m, or 410.104987 game units at true
   scale.
4. Roads, rail, rivers, villages, and woods remain attached as source features. Roads and rail
   become movement and logistics candidates.
5. Depot nodes are seeded from rail and road junctions near rear-area features, or from dataset
   supply points when a scenario supplies them.
6. Transport links follow road and rail feature lines. Each link records the feature `SourceId`
   and tail-region ownership, matching W0 and W1.
7. Every region, cell, node, and link records its source feature keys or the grid derivation record
   that created it.

The builder is deterministic for one payload. Source features are sorted by `SourceId`, then
geometry order, then coordinate order.

W3a feature layers:

| Layer | Topology effect |
|---|---|
| `bridge` | River-crossing link with capacity; initial state from the scenario dataset. |
| `pontoon` | River-crossing link added at its dataset time, for example the Donchery and Bazeilles crossings. |
| `fortress` | Sedan fortress node: refuge region set, fortress gun holdings, cover class. |
| `inundation` | Cells impassable or slowed by parameter. |
| `village`, `woods` | Cell cover class for fire resolution and line of sight. |
| `border` | Cells north of the 1870 border are neutral territory (see §7.6). |

## 5. Forces and order of battle

### 5.1 Sources

The dataset derives from public-domain primary sources only:

- Moltke, The Franco-German War of 1870-71 (Forbes translation, 1893), Orders of Battle appendix;
- Clarke's translation of the Prussian General Staff history, The Franco-German War 1870-71, with
  its map volume;
- Hooper, The Campaign of Sedan (1887), for dispositions and times.

Modern secondary summaries serve only as cross-checks and are cited as such. Every entry carries a
`source` field (work, page or section) and a `confidence` of `stated`, `derived`, or `estimated`.

### 5.2 Scale

| Side | Formations | Guns | Personnel |
|---|---|---|---|
| German: Third Army (V, XI, I Bavarian, II Bavarian corps, Württemberg Division, 4th Cavalry Division) and Army of the Meuse (Guard, IV, XII Saxon corps, cavalry) | 222 battalions, 186 squadrons | 774 | about 200,000 |
| French: Army of Châlons (I, V, VII, XII corps, reserve cavalry, army reserve artillery), Sedan garrison | 202 battalions, 80 squadrons | 564 including about 70 mitrailleuses, plus fortress pieces | about 120,000 |

### 5.3 Dataset and expansion

`SedanOrderOfBattle` is committed JSON under the domain project:

- one entry per formation from army down to battalion, battery, and squadron: stable key
  `formation:<side>/<path>`, echelon, kind, commander, parent, nominal strength, estimated field
  strength on 31 August, weapon set, source, confidence;
- initial assembly area per division or brigade as a lat/lon polygon with source;
- organization templates per side and kind: Prussian battalion of 4 companies of 3 Züge; French
  battalion of 6 companies of 2 sections; chasseur and Jäger battalions; cavalry regiment of 4 to 5
  squadrons; battery of 6 guns with crews, limbers, caissons, and horse teams.

`OrderOfBattleExpander` expands battalions, squadrons, and batteries through the templates to the
platoon floor (Zug, section, cavalry troop, gun section). Generated keys append template paths, so
keys are stable across runs. French field strengths start below nominal to reflect Beaumont
losses and straggling; the dataset records both values.

The schema is generic. W6 evaluates it for 1916 (`WI-W6-02`).

## 6. Period content

Definitions ship as INI files in the domain project, loaded into an `AssetStore` scope above
Generals. Period values with units and provenance live in parameters JSON (W1 format); INI holds
engine-facing fields derived from them.

| Kind | Placeholder model | Notes |
|---|---|---|
| French line, chasseur, Zouave, Turco, and Marine infantry | `ChinaInfantryRedguard` | Chassepot. |
| German line, Jäger, and Guard infantry | `AmericaInfantryRanger` | Dreyse. |
| Cavalry trooper (cuirassier, dragoon, hussar, uhlan, lancer, chasseur d'Afrique) | Generals mounted or fast infantry placeholder | Sabre, lance, or carbine by kind; carries one `horse` holding. |
| Field gun and mitrailleuse | Generals towed or light vehicle placeholder | Crewed; see §7.4. |
| Limber and caisson | Generals supply-truck placeholder | Hold `artillery_ammo`; drawn by `horse` holdings. |
| Headquarters | Generals command placeholder | Issues and receives orders; courier origin. |

Initial weapon values, to be verified with sources in `WI-W3a-13`:

| Weapon | Effective range | Maximum or sighted range | Rate of fire | Carried load |
|---|---|---|---|---|
| Chassepot Mle 1866 | 1,200 m (3,937 u) | 1,600 m (5,249 u) | about 10 rounds/min sustained | about 90 rounds |
| Dreyse needle gun | 400 m (1,312 u) | 600 m (1,969 u) | about 6 rounds/min | about 70 rounds |
| Krupp 4-pdr C/64 | direct-fire table | 3,500 m (11,483 u) | 6-8 rounds/min | limber plus caisson |
| Prussian 6-pdr | direct-fire table | about 3,500 m, approximate | 6-8 rounds/min | limber plus caisson |
| La Hitte 4-pdr and 12-pdr | direct-fire table | about 3,000 m (9,843 u) | about 2 rounds/min | limber plus caisson |
| Reffye mitrailleuse | 1,800 m (5,906 u) | 3,400 m | about 100 rounds/min | 25-round plates |

Ranges are one to two orders of magnitude beyond Generals weapons, and `VisionRange` must match.
Target acquisition cost grows with range, so the scale probe measures it explicitly.

## 7. Tactical combat

### 7.1 Fire resolution

Stock Generals direct-fire weapons always hit. W3a adds a weapon hit-resolution seam
(`IWeaponHitResolver`, see [seams](../seams.md)) consulted in the `Weapon` fire path before
`WeaponTarget.DoDamage`. The resolver is null by default, so RTS behavior is unchanged.

`PeriodHitResolver` is used when a weapon template names a hit table:

- probability from range band, target posture (standing, kneeling, prone), target cell cover class
  (open, village, woods, fortress), visibility multiplier (§8.3), and fire mode (aimed or volley);
- one draw per shot on the W1 seeded stream keyed `runSeed|cellKey|frameIndex|fire`, consumed in
  ascending shooter object id order;
- a miss spends the round and applies no damage.

### 7.2 Shells and fuzes

- Percussion shell: impact point is the aim point plus seeded dispersion growing with range; damage
  applies within a lethal radius through `DamageInfoInput`.
- Shrapnel and case: burst at the fuze range; case shot is a short-range cone.
- La Hitte time fuzes allow only two preset shell burst ranges. A shell fired at another range
  bursts at the nearer preset or acts as percussion, per the parameter table.

### 7.3 Line of sight

Direct fire and detection need line of sight over generated terrain heights plus feature
occluders: woods and villages block beyond a cover-dependent depth. Checks run against the B4b
height lattice at cell resolution first, then sample resolution for pairs that pass. Visibility
range is capped by the environment schedule (§8.3).

### 7.4 Artillery

A battery is 6 gun objects, each with a crew of soldier objects, a limber, and a caisson.

- A gun fires only when crewed at or above a parameter minimum and unlimbered.
- Limbering and unlimbering take parameter time; guns move only limbered with horse teams.
- Rounds move from caisson to limber to gun through the ledger; ammunition columns resupply
  caissons through W1 logistics links.
- All fire is direct. Indirect fire is out of scope.
- An uncrewed gun left in enemy-held cells changes owner as a `field_gun` holding transfer, not a
  sink. The same applies to mitrailleuses, limbers, and caissons.

### 7.5 Cavalry

A trooper is one soldier object carrying one `horse` holding. Horse loss dismounts the trooper,
who continues with reduced speed and carbine only. Charges use a melee weapon with a shock bonus
parameter against unformed or disordered targets. Horse casualties are drawn per hit by parameter
fraction.

### 7.6 Casualty classes, families, and neutral territory

- Classes: killed, wounded, and missing (W2), plus `captured` (by captor side) and `interned`.
- Families: `personnel`, `horse`, `field_gun`, `mitrailleuse`, `artillery_ammo`, `saa`. `mg` and
  `heavy_gun` stay in the schema at zero. Fortress pieces are `field_gun` holdings on the fortress
  node. The W0 schema version increases for the new families and sinks.
- Neutral territory: German movement into border cells is forbidden. French soldiers, horses, and
  guns entering them move to the `interned` sink.

## 8. Command, orders, and environment

### 8.1 Communication

| Type | Base latency | Disruption | Availability |
|---|---|---|---|
| Mounted courier | path length on links / courier speed (road or cross-country) plus staff delay | loss chance per region crossed with enemy presence | all headquarters |
| Field telegraph | fixed short delay | cut when either endpoint region is enemy-held | German royal and army headquarters on dataset lines |
| Runner | W1 rule | W1 rule | battalion and below |

Telephone and wireless are disabled by the 1870 parameter set.

### 8.2 Orders timeline

`SedanOrdersTimeline` is committed JSON beside the order of battle. Entries:

- order: id, reported time, issuer key, recipient key, W1 objective or a new kind (`retire-on`,
  `cross-at`, `assemble`), target (region, feature `SourceId`, or lat/lon), method, source,
  confidence;
- command change: effective time, formation key, new commander, source. MacMahon to Ducrot and
  Ducrot to Wimpffen on 1 September are command-change entries, not emergent wounding.

Rules:

- An order is issued at its reported time from the issuer headquarters' simulated position and
  travels through §8.1 links. Arrival time is simulated.
- On arrival the recipient policy classifies the order `executed`, `adapted` (nearest valid
  equivalent objective), or `rejected` (with reason) from its `EchelonView`.
- Echelons without dataset orders use W1 reactive policies.
- Capitulation and ceasefire orders are excluded; §9 decides them.

Metrics: `order-latency` and `order-loss` (W1), `order-applicability` by class, and
`order-arrival-offset` (simulated minus historical arrival, where the source states one).

### 8.3 Clock and environment

- Time basis: Sedan local mean time, UTC+00:19:48. Dataset times record the reported time and the
  source's basis note.
- Clock cadences and compression follow W0.
- Environment schedule sets light and visibility per operational tick:

| Date | Sunrise | Sunset | Moon |
|---|---|---|---|
| 31 Aug 1870 | 05:17 | 18:43 | waxing crescent, 27%, sets 21:15 |
| 1 Sep 1870 | 05:18 | 18:40 | waxing crescent, 38%, sets 21:45 |
| 2 Sep 1870 | 05:20 | 18:38 | waxing crescent, 49%, sets 22:22 |

Times are local mean time, computed from standard ephemeris for 49.70 N, 4.95 E.

- Weather: dense Meuse valley fog on 1 September until about 07:00, applied to cells below a
  parameter elevation; clear the rest of 1 September; rain on 2 September. Rain on the night of
  30-31 August slows cross-country movement by a parameter mud factor on 31 August.
- Night reduces detection range and march speed by parameter.

## 9. Surrender and capitulation

- Encirclement: a formation is encircled when no path through regions not held by the enemy
  connects it to an exit. Exits are the western extent edge toward Mézières and neutral territory.
- Local surrender: a platoon that is encircled, below a cohesion threshold, and within a parameter
  distance of enemy soldiers surrenders. Its soldiers move to `captured` and its equipment
  transfers to the captor.
- Army capitulation: the French army policy capitulates when the encircled fraction of army
  personnel, army cohesion, and breakout feasibility cross parameter thresholds. After a
  negotiation delay, every French formation in the encirclement moves to `captured`, and the P3
  `GameOutcome` becomes `Decided` with `OutcomeReason.Surrendered`.
- A run reaching 2 September 12:00 without capitulation ends `InProgress` with its final state.
  No score decision applies.

The historical white flag (1 September about 16:30) and signing (2 September late morning) are
reference points only.

## 10. Scale and run families

| Quantity | Estimate |
|---|---|
| Soldier objects, all-tactical | about 320,000 |
| Guns, limbers, caissons | about 1,340 guns plus about 2,700 limbers and caissons |
| Platoon-floor formations | about 6,400 |
| Regions and cells | about 945 regions, about 60,000 cells |
| Logic frames | 60 h at 30 Hz, about 6.48M |
| Operational ticks | 3,600 |

The single-process budget is 186.67 ms per frame for 14 days per seed.
See [Scale probe results](#scale-probe-results) for the measured baseline. W5 sharding comes later.

All arms record in the [A1-6](a1-6-operational-recording.md) `Operational` mode: operational
records every operational tick (3,600) and engine checkpoints at frame zero and every 6 theater
hours (11). Tactical frames are rebuilt on demand. Estimated bundle size per reference seed is
about 7-10 GB ([A1-6 §7](a1-6-operational-recording.md#7-size-and-latency));
The scale probe measures raw save size. Operational checkpoint compression and stream overhead
require separate measurements.

Run families (W2):

| Arm | Activation | Seeds |
|---|---|---|
| Reference | `AllTacticalActivationPolicy` from frame zero | 4 |
| Mixed | `ContactActivationPolicy` | 64 |
| Aggregate | W1 aggregate combat only | 64 |

`WI-W3a-01` probes spawning 320,000 soldier objects with long-range acquisition and reports
per-frame cost and peak memory. If the projected reference run exceeds 14 days of wall-clock per
seed, the card stops and escalates to the operator. Options then include pulling the W6 domain
snapshot forward or reducing reference seeds; modelled detail is not reduced by default.

## 11. Evidence

Milestone evidence, all measured:

- every family conserves exactly, including `horse`, `mitrailleuse`, `captured`, and `interned`;
- recording reconstructs each layer at selected frames, including tactical frames rebuilt from
  checkpoints, with each checkpoint restoring exactly;
- order metrics from §8.2;
- aggregate and mixed error distributions against the reference;
- a divergence table against the historical reference below.

| Reference | Historical figure |
|---|---|
| German casualties, 1 September | about 9,000 to 9,900 killed, wounded, and missing |
| French killed and wounded, 1 September | about 17,000 to 18,000 |
| French captured during the battle | 21,000 |
| French captured at capitulation | 83,000 |
| French interned in Belgium | about 3,000 |
| Guns captured | 419 field pieces plus 139 fortress guns |
| Bazeilles in German hands | 1 September, late morning |
| Ring closed near Illy | 1 September, about 12:00 |
| Bois de la Garenne taken | 1 September, about 14:30 |
| White flag | 1 September, about 16:30 |
| Capitulation signed | 2 September, late morning |

## 12. Sub-items and cards

| Item | Card | Deliverable | Acceptance criteria |
|---|---|---|---|
| W3a-1 | [`WI-W3a-01`](https://projects.reid-corp.com/work_packages/883) | Scale probe report. | Per-frame cost and peak memory at 320,000 soldier objects with long-range acquisition; projected reference wall-clock. |
| W3a-2 | [`WI-W3a-02`](https://projects.reid-corp.com/work_packages/884) | Operator-local input manifest. | Manifest names DEM, vector, and digitized 1870 sources, CRS, datum offset, and non-committed paths. |
| W3a-3 | [`WI-W3a-03`](https://projects.reid-corp.com/work_packages/885) | Payload validation. | Rejects wrong CRS, scale, datum, bounds, or missing W3a layers. |
| W3a-4 | [`WI-W3a-04`](https://projects.reid-corp.com/work_packages/886) | `WesternFrontTopologyBuilder` contract. | Topology derives from payload values with stable source references. |
| W3a-5 | [`WI-W3a-05`](https://projects.reid-corp.com/work_packages/887) | Region and cell grid. | 1000 m regions and 125 m cells cover the extent without duplicates. |
| W3a-6 | [`WI-W3a-06`](https://projects.reid-corp.com/work_packages/888) | Feature-to-topology mapping. | Every link and annotation carries source ids; W3a layers apply their §4 effects. |
| W3a-7 | [`WI-W3a-07`](https://projects.reid-corp.com/work_packages/889) | Neutral territory. | German entry is blocked; French entry moves holdings to `interned`. |
| W3a-8 | [`WI-W3a-08`](https://projects.reid-corp.com/work_packages/890) | Order-of-battle schema. | Schema validates keys, echelons, parents, strengths, templates, and provenance. |
| W3a-9 | [`WI-W3a-09`](https://projects.reid-corp.com/work_packages/891) | French order-of-battle dataset. | Every French battalion, battery, and squadron has a source; totals match §5.2 within stated confidence. |
| W3a-10 | [`WI-W3a-10`](https://projects.reid-corp.com/work_packages/892) | German order-of-battle dataset. | Every German battalion, battery, and squadron has a source; totals match §5.2 within stated confidence. |
| W3a-11 | [`WI-W3a-11`](https://projects.reid-corp.com/work_packages/893) | Template expansion. | Expansion to the platoon floor is deterministic with stable keys. |
| W3a-12 | [`WI-W3a-12`](https://projects.reid-corp.com/work_packages/894) | Schema version with new families and sinks. | `horse`, `mitrailleuse`, `captured`, `interned` conserve exactly. |
| W3a-13 | [`WI-W3a-13`](https://projects.reid-corp.com/work_packages/895) | Period weapon parameters. | Every value has unit and source; §6 values are verified or corrected. |
| W3a-14 | [`WI-W3a-14`](https://projects.reid-corp.com/work_packages/896) | Period INI definitions. | Objects and weapons load in a scope above Generals with placeholder models. |
| W3a-15 | [`WI-W3a-15`](https://projects.reid-corp.com/work_packages/897) | Hit-resolution seam and `PeriodHitResolver`. | Null resolver keeps RTS behavior identical; period hits follow the table per seed. |
| W3a-16 | [`WI-W3a-16`](https://projects.reid-corp.com/work_packages/898) | Shell burst and fuze model. | Percussion, shrapnel, case, and La Hitte preset behavior match §7.2. |
| W3a-17 | [`WI-W3a-17`](https://projects.reid-corp.com/work_packages/899) | Terrain and feature line of sight. | Fire and detection require line of sight; occluders apply by cover depth. |
| W3a-18 | [`WI-W3a-18`](https://projects.reid-corp.com/work_packages/900) | Light and weather schedule. | Schedule values match §8.3 and modify detection, fire, and movement. |
| W3a-19 | [`WI-W3a-19`](https://projects.reid-corp.com/work_packages/901) | Tactical batteries. | Crew minimum, limbering, ammunition flow, and capture transfer follow §7.4. |
| W3a-20 | [`WI-W3a-20`](https://projects.reid-corp.com/work_packages/902) | Cavalry troopers. | Horse holdings, dismounting, and charges follow §7.5. |
| W3a-21 | [`WI-W3a-21`](https://projects.reid-corp.com/work_packages/903) | Courier and telegraph comm types. | Latency and disruption follow §8.1; telephone and wireless are disabled. |
| W3a-22 | [`WI-W3a-22`](https://projects.reid-corp.com/work_packages/904) | Orders timeline schema and dataset. | Every order and command change has a source and resolvable keys. |
| W3a-23 | [`WI-W3a-23`](https://projects.reid-corp.com/work_packages/905) | Timeline issue and applicability. | Orders issue from simulated headquarters; applicability and arrival-offset metrics record. |
| W3a-24 | [`WI-W3a-24`](https://projects.reid-corp.com/work_packages/906) | Encirclement and local surrender. | Surrendered soldiers move to `captured`; equipment transfers. |
| W3a-25 | [`WI-W3a-25`](https://projects.reid-corp.com/work_packages/907) | Army capitulation policy. | Capitulation sets `Decided`/`Surrendered`; window end without it records `InProgress`. |
| W3a-26 | [`WI-W3a-26`](https://projects.reid-corp.com/work_packages/908) | Sedan scenario assembly. | 31 August 00:00 state places every formation in its assembly area with valid links. |
| W3a-27 | [`WI-W3a-27`](https://projects.reid-corp.com/work_packages/909) | A5 geospatial rendering. | A5 shows regions, cells, features, nodes, links, and source ids. |
| W3a-28 | [`WI-W3a-28`](https://projects.reid-corp.com/work_packages/910) | All-tactical reference run. | Reference seeds complete the 60 h window in `Operational` mode; sampled tactical intervals rebuild from checkpoints. |
| W3a-29 | [`WI-W3a-29`](https://projects.reid-corp.com/work_packages/911) | Aggregate and mixed arms. | 64 seeds per arm with error distributions against the reference. |
| W3a-30 | [`WI-W3a-30`](https://projects.reid-corp.com/work_packages/912) | Sedan evidence report. | Report records §11 evidence, the divergence table, and provenance. |
| W3a-31 | [`WI-W3a-31`](https://projects.reid-corp.com/work_packages/913) | Operational recording adapter. | Western Front `IReconstructableDomain`, `rollup` record kind; checkpoint restore matches a `Full` capture of the same frame; rebuilt tactical frames conserve. |

## 13. Architecture diagrams

```mermaid
classDiagram
  class GeneratedMapPayload {
    <<B4b>>
    +Features GeneratedFeature[]
    +Grid LocalMapGrid
  }
  class WesternFrontTopologyBuilder {
    <<W3a>>
    +Build(payload, options) WesternFrontTopology
  }
  class WesternFrontTopology {
    <<W0>>
    +Sectors
    +Regions
    +Cells
    +Nodes
    +Links
  }
  class SedanOrderOfBattle {
    <<W3a>>
    +Formations
    +AssemblyAreas
    +Templates
  }
  class OrderOfBattleExpander {
    <<W3a>>
    +Expand(oob) FormationRecord[]
  }
  class SedanOrdersTimeline {
    <<W3a>>
    +Orders
    +CommandChanges
  }
  class TimelineOrderSource {
    <<W3a>>
    +Issue(theaterTime)
  }
  class CommunicationSystem {
    <<W1>>
    +Send(FormationOrder)
  }
  class IFormationCommandPolicy {
    <<W1>>
    +Decide(EchelonView)
  }
  class IWeaponHitResolver {
    <<seam>>
    +Resolve(weapon, shooter, target) bool
  }
  class PeriodHitResolver {
    <<W3a>>
  }
  class Weapon {
    <<existing>>
    +Fire()
  }
  class EnvironmentSchedule {
    <<W3a>>
    +VisibilityAt(cell, time)
  }
  class LineOfSightService {
    <<W3a>>
    +HasLineOfSight(from, to)
  }
  class CapitulationPolicy {
    <<W3a>>
    +Evaluate(EchelonView)
  }
  class ConservationLedger {
    <<W0>>
    +Move(family, from, to, amount)
    +Sink(family, from, ledgerField, amount)
  }
  class GameOutcome {
    <<existing>>
  }

  WesternFrontTopologyBuilder --> GeneratedMapPayload
  WesternFrontTopologyBuilder --> WesternFrontTopology
  OrderOfBattleExpander --> SedanOrderOfBattle
  TimelineOrderSource --> SedanOrdersTimeline
  TimelineOrderSource --> CommunicationSystem
  CommunicationSystem --> IFormationCommandPolicy : deliver
  Weapon --> IWeaponHitResolver
  PeriodHitResolver ..|> IWeaponHitResolver
  PeriodHitResolver --> LineOfSightService
  PeriodHitResolver --> EnvironmentSchedule
  CapitulationPolicy --> ConservationLedger : captured
  CapitulationPolicy --> GameOutcome
```

```mermaid
sequenceDiagram
  participant S as SedanScenario
  participant X as OrderOfBattleExpander
  participant C as TheaterClockScheduler
  participant T as TimelineOrderSource
  participant M as CommunicationSystem
  participant P as Recipient policy
  participant W as Weapon
  participant R as PeriodHitResolver
  participant L as ConservationLedger
  participant K as CapitulationPolicy

  S->>X: expand dataset to platoon floor
  X-->>S: formations and soldiers in assembly areas
  loop each operational tick
    C->>T: theater time
    T->>M: due orders from issuer headquarters position
    M->>P: delivered order after courier or telegraph latency
    P-->>M: executed, adapted, or rejected
    C->>K: evaluate encirclement and cohesion
  end
  loop each logic frame in active regions
    W->>R: resolve shot
    R-->>W: hit or miss
    W->>L: casualties and ammunition
  end
  K->>L: captured sinks on capitulation
  K-->>S: GameOutcome Decided, Surrendered
```

## Appendix: Current-state hooks (agent context)

- `src/Panopticon.Simulation/Logic/Object/Weapon/Weapon.cs:157`: `Weapon.Fire`, where the hit
  resolver is consulted.
- `src/Panopticon.Simulation/Logic/Object/Weapon/WeaponTarget.cs:36-50`: `DoDamage` applies
  `DamageInfoInput` to the target object.
- `src/Panopticon.Simulation/Logic/Object/Weapon/WeaponTemplate.cs:277-282`: `ScatterRadius`,
  `ScatterRadiusVsInfantry`, and `AttackRange`.
- `src/Panopticon.Simulation/Logic/Object/ObjectDefinition.cs:506-511`: `VisionRange` and
  `ShroudClearingRange`.
- `src/Panopticon.Simulation/Logic/Object/GameObject.cs:272`: `AttemptDamage`.
- `src/Panopticon.Simulation/Logic/Object/Update/AIUpdate/AIUpdate.cs`:
  `AcquireAttackMoveTarget` searches `Quadtree.FindNearby` within the weapon range.
- `src/Panopticon.Simulation/Logic/GameOutcome.cs:5-20`: `OutcomeStatus`, `OutcomeReason`, and
  `GameOutcome`.
- `src/Panopticon.Simulation/SageGame.cs:21-25`: Generals logic runs at 30 frames per second.
- W0-W2 hooks: see the [W2 appendix](w2-fidelity-promotion.md#appendix-current-state-hooks).

## Scale probe results

[OP #883](https://projects.reid-corp.com/work_packages/883), 2026-12-19.
Base `43821f2c3`, Linux, Intel Core Ultra 7 265K, .NET 10 Release. Each count starts a fresh
headless `SimulationHost` on Twilight Flame, seed 1, with skirmish AI and victory disabled.
Equal numbers of `AmericaInfantryRanger` and `ChinaInfantryRedguard` occupy opposing halves
of a regular grid covering 96% of each map axis. Attack and vision ranges are 1,200 runtime
metres (3,937 legacy units).

Frame time averages 30 stationary frames after five warm-up frames. Peak resident memory
includes startup and spawning. After timing, the probe invokes `AcquireAttackMoveTarget`
directly for two warm-ups and 64 evenly sampled soldiers, alternating sides. Search time
includes candidate filtering and target assignment. No search cost is added to the frame
projection. The 1.37 km square map concentrates targets much more densely than Sedan.

| Soldiers | ms/frame | Peak GiB through frames | ms/search | Targets acquired | Days per 6.48M frames |
|---:|---:|---:|---:|---:|---:|
| 1,000 | 14.14 | 0.90 | 0.494 | 64/64 | 1.06 |
| 10,000 | 75.37 | 2.45 | 2.168 | 64/64 | 5.65 |
| 40,000 | 342.45 | 7.73 | 11.727 | 64/64 | 25.68 |
| 160,000 | 2,356.15 | 29.09 | 49.982 | 64/64 | 176.71 |

At 160,000 soldiers, game logic averaged 2,331.31 ms/frame, scene updates 22.87 ms and
partition updates 1.56 ms. `SaveFile.Persist` through `StateWriter` wrote 383,715,257 bytes
in 4.53 s including flush. The mean was 2,398 bytes per soldier including shared state.
The increase from 40,000 to 160,000 soldiers was 2,383 bytes per additional soldier.

The projection holds the measured mean constant for 6.48M frames. At half strength the
stationary baseline exceeded the 14-day budget by a factor of 12.6. Linear scaling with
population would imply 353 days at 320,000, but the observed cost per soldier varied with
density. Historical (2026-12-19 probe): the run stopped before 320,000 to limit memory use after the
budget breach. At that time, full-scale runtime, movement, combat and historical terrain were
unmeasured, and reference runs awaited an operator decision. The
[320,000 soldier run of 2026-12-31](#320000-soldier-run-2026-12-31) supersedes only the earlier
population limit. Sedan historical terrain remains unmeasured.

Later work brings the 160,000-soldier stationary mean to 157.9727 ms, 11.85 days per 6.48M frames; see OP #1293 results in [track-w-w3a-soldier-cost.md](../implementation/track-w-w3a-soldier-cost.md).

Combat was measured on 2026-12-28. With 160,000 soldiers fighting on the same dense map, the mean is about 1,184 ms per frame, 89 days per 6.48M frames. With 40,000 it is 92.7 ms, 7 days. Two defects cause most of the cost at 160,000 soldiers and are tracked in OP #1331 and OP #1332. See OP #883 combat results in [track-w-w3a-soldier-cost.md](../implementation/track-w-w3a-soldier-cost.md).

With OP #1331 and OP #1332 applied, the same 160,000-soldier battle takes about 412 ms per frame, 31 days per 6.48M frames, and the 40,000-soldier battle about 54 ms, 4 days. See OP #1332 results in [track-w-w3a-soldier-cost.md](../implementation/track-w-w3a-soldier-cost.md).

With OP #1351 applied, the same 160,000-soldier battle takes 216.545 ms per frame post-order, about 16.24 days per 6.48M frames, 29.875 ms above the 14-day budget of 186.67 ms. This dense Twilight Flame sustained-combat case is a demanding extrapolation, not a forecast for Sedan. The 30-frame stationary projection is separately 114.030 ms, about 8.55 days. Scale validation was accepted on 2026-12-29 with the budget miss retained. See OP #1351 results in [track-w-w3a-soldier-cost.md](../implementation/track-w-w3a-soldier-cost.md).

### 320,000 soldier run (2026-12-31)

[OP #883](https://projects.reid-corp.com/work_packages/883). Built from commit `0403c4444` with
only the local benchmark cap raised: `MaxApprovedCount` in `SoldierCostProbe.cs` changed from
160,000 to 320,000 (uncommitted). Product code is unchanged. The scenario is placeholder dense
combat on Twilight Flame. It is not a Sedan forecast.

Setup:

- Probe arguments: `--soldier-cost --count 320000 --range 1200 --seed 1 --measured-frames 900 --attack-move-at 30 --outcomes --awareness-cell 32 --scan-samples 64 --json <path> --save <path>`.
- Benchmark cap: 320,000 in the probe build. The committed value on `origin/main` is 160,000.
- Range and vision: 1,200 runtime metres (3,937 legacy units, as in the 2026-12-19 probe).
- Awareness cell size: 32. `AttackAwarenessGrid.DefaultCellSize` is 128; this run overrides it.
- Warm-up: 5 frames. Measured: 900 frames (30 simulated seconds at 30 Hz).
- Soldiers: 2 templates, `AmericaInfantryRanger` and `ChinaInfantryRedguard`.
- Artifact stem: `probe320-tuned-0403c4444-r2` (`.save` and `.json`).
- Save SHA256: `5d4df39e1555f19c7dfb771104f3f689a4d49e9836d7a6216515e36761f6a66a`.

Frame time (ms per frame):

| Slice | Frames | Mean |
|---|---:|---:|
| All measured | 900 | 475.462 |
| `[30:]` (includes one pre-order tick) | 870 | 482.897 |
| `[31:]` (projection slice) | 869 | 480.672 |

Index 31 is the attack order's host frame 36 minus 5 warm-up frames. Slice `[31:]` begins at the
order. Slice `[30:]` begins one tick earlier.

All 900 frames: median 452.911, min 161.885, max 2416.350 ms.

System means, all 900 frames (ms): gameLogic 366.687, ai 0, path 0, network 0.001568,
scene3d 73.960, partition 33.671. Per-system means lack a time series.

Scan: 64 of 64 hits. Mean 0.090328 ms, median 0.084050 ms, max 0.183900 ms.

Outcomes: 251,898 survivors, 68,102 casualties, 5,553 engaged survivors. The 54,576 casualties
absent from the save are the difference between casualties and the 13,526 retained dead.

Memory and save:

- Peak before save: 64,342,466,560 bytes (59.92 GiB).
- Peak including save: 65,186,578,432 bytes (60.71 GiB).
- Save write time: 11.315 s. Save error: none.
- Save size: 639,921,170 bytes (whole save, one `.save` file).

Persisted bytes per object. Survivor and retained-dead classification uses life-state byte 87 of
each soldier record (header included). This rule is specific to this artifact and is not a general
schema guarantee. Byte counts include each record's 6-byte header. Soldier rows exclude non-soldier
records and shared bytes.

| Group | Objects | Bytes | Mean bytes per object |
|---|---:|---:|---:|
| Survivors | 251,898 | 540,261,726 | 2144.76 |
| Retained dead | 13,526 | 29,592,028 | 2187.79 |
| Soldiers combined | 265,424 | 569,853,754 | 2146.96 |
| Non-soldier objects | 553 | 712,124 | n/a |
| Shared and other bytes outside soldier records | n/a | 69,355,292 | n/a |
| Non-soldier and shared total | n/a | 70,067,416 | n/a |
| Whole save | n/a | 639,921,170 | n/a |

Whole-save and live figures differ. The whole-save ratio `SaveBytesPerSoldier` in the probe JSON,
2540.40, is 639,921,170 divided by the 251,898 survivors. Its numerator includes shared state,
non-soldier objects, and retained dead bytes. The survivor-only figure, 2144.76 bytes per live
survivor, is the persisted size of live soldiers.

Wall-time projections (constant mean arithmetic, not measurements; no run of this length exists):

| Target | Ticks | Projection |
|---|---:|---|
| Interim, one simulated hour | 108,000 | 14.42 wall hours |
| Long-term, 60 simulated hours | 6,480,000 | 36.05 days |

The projections use the `[31:]` mean. The operator approved the interim one-hour target. The
60-hour projection exceeds the 14-day long-term target. Optimization proceeds opportunistically
without blocking Track S. These figures are projections only. No achieved duration is claimed.
