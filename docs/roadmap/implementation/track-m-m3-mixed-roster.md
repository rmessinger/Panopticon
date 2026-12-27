# Track M · M3: Mixed roster normalization

> Audience: human + agent.

Scope: [Track M, M3](../track-m-mass-battle.md).
Architecture: [M3 normalization flow](../deep-dives/mass-battle-1k.md#9-architecture-diagrams).
M2 machinery: [M2 implementation plan](track-m-m2-ee2-combat-units.md).

## Card sequence

| Card | Deliverable | Initial gate |
|---|---|---|
| [WI-M3-01](https://projects.reid-corp.com/work_packages/673) | Authored tiles-to-world factor and model scale, bounds manifest, height test | Ready || [WI-M3-02](https://projects.reid-corp.com/work_packages/674) | rps and dbcombat mapping to Generals damage types and armor sets | Ready (scale evidence reconciled) |
| [WI-M3-03](https://projects.reid-corp.com/work_packages/675) | Points budget, two 1000-unit manifests, duel matrix and report | Ready (damage evidence reconciled) |

One card per commit; one M3 phase PR left open for operator merge. Draft cards become Ready only
after prerequisite names and runtime contracts are reconciled with landed code.

## Authored conversion derivation (WI-M3-01)

Measured from the operator installs (asserted by `Ee2ModelScaleTests`):

- The measurements are pre-cutover importer units, which were feet (the importer converted
  meters to feet by 3.28084): the epoch-15 heavy-infantry standing mesh is 20.08 units tall and
  the late-era light-tank hull 100.94 units long.
- One EE2 tile spans 50 pre-cutover units (15.24 importer meters): infantry `SizeX` 0.125 tile
  = 6.25 units against the 5.50 unit mesh width, tank `SizeX` 0.7 tile = 35 against 39.30,
  artillery `SizeX` 1 tile = 50 against 37.57. The bomber and helicopter meshes overflow their cells (bomber width 59.34
  units, helicopter width 66.56 against 35); recorded as a stock-data deviation.
- Generals scale is 3.6501 game units per meter (G10 Crusader hull anchor,
  `reference-scale-manifest.json`).

Authored constants: `GameUnitsPerSourceDistance` 18.2505 and `GameUnitsPerSourceModelUnit`
0.36501, satisfying 18.2505 = 50 x 0.36501. Both are calibration numbers, not measured
physical sizes; 0.36501 = 0.1 x 3.6501. `GameUnitsPerSourceModelUnit` is a plain ratio on
current importer meters: one tile is 15.24 importer meters, so 15.24 x 0.36501 = 5.5627524 m.
The M2-era value 12 was an unformalized profile constant; M3 replaces it in the reference-roster
profiles only. The maceman bounded profile keeps its recorded values.

Scaled model heights land at 0.77 to 1.23 of the Generals vehicle references; infantry and
fixed-wing land near 0.50, mirroring Generals' own oversized-infantry and undersized-aircraft
asset conventions (G10 per-object references and `VisualScaleOverrides`). Bounds are committed
in `test/Panopticon.Simulation.Tests/Data/Content/Importing/Units/Ee2/ee2-model-scale-bounds.json`.

Runtime seams:

- The model scale is applied once, on install: `ImportedVisualInstaller` passes it to
  `ImportedModelMaterializer.MaterializeModel`, which bakes it into the skeleton's root bone binds
  (`ModelBoneHierarchy`; root bind translation and scale). The trailing root scale flows down
  every bone chain, so bones, attachments, client model bounds, and shadows follow while the
  runtime world matrix stays unscaled; native models materialize at scale 1 and the G10
  render-list override stays independent.
- EE2 attack ranges are authored as ground-plane tile distances, so imported EE2 weapons set
  `WeaponTemplate.MeasuresRangeOnGround` and the engine's range check uses the horizontal
  component for them. Without this the 3D check lets a cruising altitude consume the authored
  range (a 1.5-tile bomb range can never reach the ground from a 4-tile cruise; the M2-era
  factor-12 bomber contract only passed through target-radius subtraction). Native weapons keep
  the 3D check.
- The fixed-wing contract spawns aircraft at their authored cruising height (the factor-converted
  `PreferredHeight`) instead of a fixed 48-unit offset; spawning below it made the JetAI landing
  flow take over before the wings model reached its authored minimum speed.

## Damage class mapping (WI-M3-02)

EE2 rps classes map one-to-one onto distinct engine damage types that no native Generals armor
authors (audited against the install's `Armor =` lines): Heavy_Infantry PIERCE, Light_Mounted
SLASH, Heavy_Mounted SIEGE, Heavy_Artillery BIG_ROCK, Air_Superiority HERO_RANGED, Bomber URUK,
Helicopter HERO. Consequences, recorded with the mapping:

- EE2 versus EE2 resolves through the stock `db/Simulation/dbcombat.csv` matrix (defender row,
  mapped attacker columns, percent divided by 100).
- EE2 versus Generals applies authored EE2 damage one-to-one (native armors author none of the
  mapped types), replacing M2's UNRESISTABLE policy with the same effective values through type
  choice.
- Generals versus EE2 applies native damage one-to-one (imported armors author no native types).

## Points budget and manifests (WI-M3-03)

Rates: Generals `BuildCost` at 1 point per dollar; EE2 resource columns summed at 5 points per
resource unit (median of the counterpart anchors: Crusader 900 vs 159, BattleMaster 800 vs 159,
Raptor 1400 vs 280, Aurora 2500 vs 500, Comanche 1500 vs 145, Tomahawk 1200 vs 400; Generals
infantry are premium, Ranger 225 vs 119, recorded as an accepted deviation). Tolerance 0.5
percent. Committed in `mass-battle-rosters.json` with both manifests and their totals
(846,375 versus 845,900 points, 0.056 percent apart).

## Validation evidence

WI-M3-01 (2026-10-11): `Ee2ModelScaleTests` 2/2 no-install (tile invariant, profile mirror,
world-matrix folding) and `Ee2ModelScaleInstalledTests` 2/2 (height and length ratios inside the
committed bounds: infantry 0.502, light tank 1.230, heavy tank 0.779, artillery 0.766, fighter
0.494, bomber 0.490, helicopter 0.648); `Ee2ContractValidationTests` 2/2 at the normalized
factor (the ground-plane range semantics restored the bomber's full rearm cycle);
`Ee2TypedMaterializationTests` ground-range assertion; maceman capture 6/6 unchanged.

WI-M3-02 (2026-10-11): `Ee2TypedMaterializationTests` 10/10 (four new mapping facts);
`Ee2InventoryTests` 6/6 installed with stock dbcombat multipliers asserted (for example
RpsLightMounted: PIERCE 2.0, URUK 2.0, HERO_RANGED 0.5); `Ee2|DdfReader` filter 119/120 with
only the pre-existing `Ee2MorphImportTests.MuzzleCannonStillFailsAtTheNiUVControllerParseGuard`.

WI-M3-03 (2026-10-11): `Ee2RosterBudgetTests` 2/2 and `Ee2DuelValidationTests` 2/2 installed;
authored harness run (headless validation ground with
`ValidationGroundEe2ProfilePath` set to the shipped profile): standard Generals ground
unchanged (26 measured, 4 pre-existing timeouts, 1 gap, exit 3), EE2 contracts 6/6, EE2 duels
7/7 inside the authored bounds with `ee2-duel-report.json` naming seconds, winner, and bounds
per duel (infantry 13.267s Rebel, light tank 8.733s Crusader, heavy tank 10.833s BattleMaster,
artillery 10.7s Tomahawk, fighter 2.4s EE2 fighter, bomber 3.967s EE2 bomber, helicopter 6.6s
EE2 helicopter).

Full non-interactive suite across the phase: only the pre-existing
`ParkingPlaceBehavior_ReportLanding` failure; solution format and brace checks clean after
every card.
