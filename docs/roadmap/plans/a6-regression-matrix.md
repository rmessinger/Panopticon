# A6 regression matrix

> Audience: human + agent. Exit matrix for the content source matrix (OP #1300, A6 group 6): the cells, the tests that run them, recorded results, the guard against new shared-source Generals dependencies, and the items not verified. Inventory and per-row outcomes: [A6 Generals dependency inventory](a6-generals-dependency-inventory.md).

## 1. Cells

| Cell | Definition |
|---|---|
| a | Independent unit on an independent map, on the engine host. |
| b | Generals unit on a Generals map. |
| c | Foreign unit on a Generals map: glTF, or EE2 `HeavyInfantry1`. |
| d | Generals unit on an independent map, on the Generals host. |
| e | Provider registration in both orders. Applies to a, c (EE2 case), d, and g. |
| f | Missing dependency: the provider is not installed. |
| g | Same-name collision: one map reference offered by two providers. |
| h | Zero Hour as an explicit dependency. |

Test classes are in `test/Panopticon.Simulation.Tests/Content/Importing/MapSources/`: `ContentSourceMatrixPortableTests.cs` and `ContentSourceMatrixInstalledTests.cs`.

## 2. Portable cells

These cells run in the normal test run. They need no install and no environment variable.

| Cell | Test | Asserts |
|---|---|---|
| a, e | `Cell_a_e_IndependentMapWithGltfUnit_ResolvesTheSameInEitherRegistrationOrder` (Theory, 2 cases: registration reversed false, true) | The map resolves to its provider in either order. The glTF unit, its model, and its idle clip bind on the independent map. Terrain TGA bytes come from the map source. The host serves no map art. |
| f | `Cell_f_UnitFromUninstalledEe2Source_FailsTheLoadAndIgnoresSameNamedDecoys` (Fact) | Starts with no installs available. The load fails with a diagnostic naming the unit and source `ee2`, although same-named decoys exist in the host and glTF collections. No map content or scene is published. The host never serves the EE2 map package. |
| g | `Cell_g_SameMapReferenceInTwoSources_LoadsTheSelectedProviderCopy` (Theory, 2 cases: catalog reversed false, true) | The selected provider copy loads in either catalog order. Its terrain TGA and marker object come from the selected copy. The host serves no terrain TGA. |
| h | `Cell_h_ZeroHourSelectedWithOnlyGeneralsInstalled_FailsSelectionWithInstallAction` (Theory: `rules`, `map`, `model`) | With only Generals installed, selecting Zero Hour fails as NotConfigured in each role. The failure names `generals_zh` and `CNC_GENERALS_ZH_PATH`. |
| h | `Cell_h_ZeroHourScopedReference_DoesNotResolveFromTheGeneralsHostStore` (Fact) | A `generals_zh` scoped reference does not resolve from the Generals host store. Strict loading fails, naming `generals_zh` and `HostObject`. |

Older tests that cover parts of f, g, and h:

- f: `InstallationDiscoveryTests.Discover_NoVariablesAndNoLocators_GeneralsAndZeroHourAreNotConfigured`, `ContentSelectionResolverTests.Resolve_NotConfigured_ActionNamesVariableAndPathOption`, `ContentSelectionResolverTests.Resolve_PathOnlyRulesHost_FailsBecauseRulesNeedAnInstallation`.
- g: no older test was found that offers one map reference from two providers. `ContentSelectionResolverTests.Resolve_Ambiguous_MessageListsBothCandidatesAndActionNamesPathOption` covers ambiguous installs, not map names.
- h: `InstallationDiscoveryTests.Discover_ZeroHourBaseVariableUnset_IsMissingBaseNotConfigured`, `ContentSelectionResolverTests.Resolve_ZeroHourWithoutBase_FailsWithMissingBaseDependency`, `ContentResolutionTests.ForInstallation_ZeroHourWithBase_CatalogListsBaseThenHost`.
- Rules host for independent maps (a, d): `ResolvedMapContentTests.IndependentMapRejectsPathOnlyRulesHost`.

## 3. Operator cells

These cells need installs. They are in `ContentSourceMatrixInstalledTests.cs`. Each test calls the real install through its environment variable and is skipped with a named reason when the input is absent.

| Cell | Test | Declared inputs | Result | Evidence |
|---|---|---|---|---|
| b | `Cell_b_GeneralsUnitOnGeneralsMap_PlacesTheRangerOnAlpineAssault` (Fact) | `CNC_GENERALS_PATH` | Passed (1) | `a6g6-b-generals-unit-generals-map-v4.png` |
| c, glTF | `Cell_c_GltfUnitOnGeneralsMap_PlacesTheAnimatedSoldierOnAlpineAssault` (Fact) | `CNC_GENERALS_PATH` | Passed (1) | `a6g6-c-gltf-unit-generals-map-v4.png` |
| c, EE2 | `Cell_c_Ee2UnitBesideGltfUnitOnGeneralsMap_ResolvesTheSameInEitherOrder` (Theory, 2 cases) | `CNC_GENERALS_PATH`, `EMPIRE_EARTH_II_PATH` | Passed (2) | `a6g6-c-ee2-unit-generals-map-v5.png` |
| d | `Cell_d_GeneralsUnitOnIndependentMap_ResolvesTheSameInEitherOrder` (Theory, 2 cases) | `CNC_GENERALS_PATH` | Passed (2) | `a6g6-d-generals-unit-independent-map-v4.png` |
| h | `Cell_h_GeneralsOnlyScopedReferenceToZeroHour_FailsTheLoadNamingTheSource` (Fact); `Cell_h_ZeroHourSelectionWithGeneralsOnly_FailsNotConfiguredNamingItsVariable` (Fact) | `CNC_GENERALS_PATH` | Passed (2) | None |
| a, e (masked) | `Cell_a_e_IndependentMapWithGltfUnit_ResolvesTheSameInEitherRegistrationOrder`, run under `--masked` | None; both Generals roots hidden | Passed (2) | `a6g6-a-independent-unit-independent-map-masked-v4.png` |

The normal operator run sets all three variables. The trace run sets only the variables a cell declares, so an undeclared root cannot be opened without being seen.

### 3.1 Commands

| Purpose | Command |
|---|---|
| Operator cells | `scripts/content-source-matrix.sh` |
| Cell a and e with Generals roots hidden | `scripts/content-source-matrix.sh --masked` |
| Roots opened per cell | `scripts/content-source-matrix.sh --trace` |

The recorded run used `--masked --trace` with all three variables set.

### 3.2 Recorded result

- Commit: `19d0f3490`. Date: 2026-12-26.
- Operator cells: 8 passed, 0 failed, 0 unverified. Per cell: b 1, c-gltf 1, c-ee2 2, d 2, h 2.
- Masked cell a and e: 2 passed. Trace lines: 18441. Syscalls naming a Generals install root: 0.
- Trace exit status: 0 for b, c-gltf, c-ee2, d, and h.
- Log: `v5-final-all.log` and trace summary `a6g6-trace-summary-v5.txt` in the evidence folder.

### 3.3 Roots opened per cell

Counts are successful open calls naming each root, from `a6g6-trace-summary-v5.txt`.

| Cell | Generals root | Zero Hour root | EE2 root |
|---|---|---|---|
| b | Opened (7092) | Not opened | Not declared |
| c-gltf | Opened (7026) | Not opened | Not declared |
| c-ee2 | Opened (14031) | Not opened | Opened (8) |
| d | Opened (503) | Not opened | Not declared |
| h | Opened (179) | Not declared | Not declared |

No undeclared root was named in any cell.

### 3.4 Visibility

Each capture must show its unit. A unit is visible when its signal is at least 500 changed pixels and at least 3 times the noise. Signal is the change between the unit present and the unit moved away. Noise is the change between two captures with the unit moved away. A changed pixel is a channel change above 32 levels.

Measured values, from the final run at `19d0f3490` (`a6g6-visibility-numbers-v5.txt`). Signal and noise are in changed pixels.

| Cell | Signal (px) | Noise (px) |
|---|---|---|
| b, Ranger | 8999 | 0 |
| c-gltf, glTF | 1109 | 0 |
| c-ee2, glTF forward / reversed | 1101 / 1109 | 0 / 0 |
| c-ee2, EE2 forward / reversed | 18757 / 18823 | 0 / 0 |
| d, Ranger forward / reversed | 8833 / 8831 | 0 / 0 |

Mutation check (v4 run, `a6g6-operator-cells-NOTES-v4.txt`): removing the glTF yaw from c-ee2 gave a signal of 213 px forward and 207 px reversed. Both rows failed.

Limit: the check cannot see background change under 32 levels per channel.

The c-ee2 test carries `Category=Interactive`. The operator script filter does not exclude it, so the script runs it.

### 3.5 Evidence

Folder: `/mnt/pit2/Network Storage/temp/a6-g6-regression-matrix-v1/`.

- Captures for b, c-gltf, d, and the masked a are `-v4` files, captured at `aa79e21aa`. The v5 notes record them as unchanged at `19d0f3490`.
- The c-ee2 capture is `-v5`, captured at `19d0f3490`.
- Notes: `a6g6-operator-cells-NOTES-v5.txt` (current), earlier notes `-v1` to `-v4` are superseded.

## 4. Unverified

| Item | Reason |
|---|---|
| Ranger texture names | Native mesh materials expose no texture names. The cell asserts the model, the idle clip binding, and the forward material pass instead. |
| glTF unit textures | The fixture unit publishes none. The cell asserts the list is empty. |
| Units on the stock Alpine Assault map | Spawned through the object API, not placed by the map file. Stock maps are not edited. |
| EE2 unit size on a Generals host | Known scale bug #1303. Not measured. |
| Foreign units through the Launcher or TestHarness `--run-map` | Neither publishes them. |
| Registration order for cells f and h, and for cell c with only the glTF unit | Each of these runs one order: f and the glTF-only c are single Facts, and h is a Theory over roles, not over order. Cell e is required for a, c (EE2 case), and d, which run both orders. |
| Map-level Zero Hour diagnostic | Names the map, the reference, and the source, but no environment variable. The selection-level error names `CNC_GENERALS_ZH_PATH`. |

## 5. Guard

Test: `GeneralsDependencyGuardTests.SharedSources_MatchTheCommittedAllowlist` (`test/Panopticon.Simulation.Tests/Guards/GeneralsDependencyGuardTests.cs`). It runs on every test run and needs no install.

Allowlist: `test/Panopticon.Simulation.Tests/Guards/generals-dependency-allowlist.tsv`.

On failure, either declare the content source explicitly, or add a tab-separated entry (file, rule, count, reason) with a one-line technical reason to the allowlist.

No allowlist entry starts with `Open finding:`, and the [inventory](a6-generals-dependency-inventory.md) records no open finding. The `src/Panopticon.Launcher/LauncherStartup.cs` and `src/Panopticon.Launcher/Program.cs` entries were removed in `ccc8d327a`. The guard's first-match rule also covers `FindInstallations(...)`, and `FindAllInstallations(...)` or `GameInstallation.FindAll(...)` when the result is chained directly to `First`, `FirstOrDefault` or an index.
