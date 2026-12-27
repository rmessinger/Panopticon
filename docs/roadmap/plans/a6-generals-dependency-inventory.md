# A6 Generals dependency inventory

> Audience: human + agent. Inventory of implicit Generals dependencies for OpenProject #1296, with the traces executed for the work package, the command records for each trace, fixture selection for #1300, overlaps with existing tickets, and recommendation-only seams. Execution and source-inventory baseline: `6d6e5bebe0cfafc1275831f111501483b0b8db4c`. Rebased branch base: `c479bb8e4782d1ae4b7cd8d761500191a9979a7b`. Traces were not rerun on the rebased base. Not a settled design.

## 1. Scope and evidence key

This document inventories code paths that assume the Generals install, Generals names, or Generals defaults without declaring that dependency. It records what was executed and what was read from source. It does not make design decisions. Owner tickets: #1295 identity, #1297 unit and model content, #1298 shared startup and provider selection, #1299 tool entry points and explicit scenarios, #1300 tests and fixtures, #1301 map load and scene.

### 1.1 Classifications

| Classification | Meaning |
|---|---|
| `project identity` | Names, attribution, and source-specific definitions owned by the Generals source (probes, registry keys, Steam IDs, asset path resolvers, launcher and menu resources). Source definitions are classified here. |
| `accidental assumption` | A default, first-match selection, base-game limitation, or stock name that holds for the Generals install and is not declared by the content being loaded. This includes a Generals host required by content that does not need Generals. |
| `legitimate format or version check` | A check that validates a file format, dialect, version, or archive reading. It does not select installs or content. |
| `explicit scenario requirement` | A named stock scenario, profile, or test that needs named stock resources by design and declares them. |

### 1.2 Trace references

Reproduction cells use the trace ids below. A cell marked `Unexecuted` has source reading only; the behavior was not run.

| Id | Log file (in `/home/rmessinger/log/a6-wp1296/`) | Run | Outcome |
|---|---|---|---|
| M1 | `trace-model-01-discovery-denied.log` | TestHarness `GltfRuntimeProof`, discovery denied | Exit 1 |
| M2 | `trace-model-02-empty-host-bypass.log` | Same command, `CNC_GENERALS_PATH` to an empty directory | Exit 134, NullReferenceException |
| M3 | `trace-model-03-empty-ini-bypass.log` | Same command, 32 zero-byte `InitFile` placeholders under the synthetic root | Exit 0, six captures |
| A1 | `trace-map-01b-discovery-denied.log` | `dotnet test` filter `ConvertedMapLoadTests.AbsentSidesListSection_DefaultSurvivesSkirmishSideSetup`, discovery denied | Exit 1 |
| A2 | `trace-map-02-empty-host-bypass.log` | Same test, empty environment root | Exit 1, NullReferenceException |
| A3 | `trace-map-03-empty-ini-bypass.log` | Same test, 32 empty `InitFile` placeholders | Exit 1, NullReferenceException |
| A4 | `trace-map-04-scene-empty-inis.log` | MapProbe, no mode flag | Exit 134, NullReferenceException |
| A5 | `trace-map-05-scene-synthetic-terrain.log` | MapProbe `--with-terrain` | Exit 134, NullReferenceException |
| A6 | `trace-map-06-scene-render-content.log` | MapProbe `--with-render-content` | Exit 134, IndexOutOfRangeException |
| A7 | `trace-map-07-scene-game-data.log` | MapProbe `--with-game-data` | Exit 134, KeyNotFoundException |
| A8 | `trace-map-08-scene-player-rules.log` | MapProbe `--with-player-rules` | Exit 134, InvalidOperationException |
| A9 | `trace-map-09-independent-scene.log` | MapProbe `--with-independent-scene` | Exit 0 |

Repeat evidence, which does not add trace ids:

| Repeat log | Run | Outcome |
|---|---|---|
| `trace-model-04-empty-ini-repeat.log` | Same argv as M3, fresh root `model-empty-inis-repeat/install` with 32 placeholders | Exit 0, the same six captures as M3 |
| `trace-map-10-independent-scene-repeat.log` | Same argv as A9, fresh root `map-scene-independent-repeat/install` | Exit 0, Scene3D, Terrain, and Lighting non-null true, player count 5, `CurrentMapPath` `Maps/Independent.map` |

`trace-map-01-discovery-denied.log` failed at a network-disabled restore. It is superseded by A1, is not product evidence, and is not cited below.

### 1.3 Isolation for every runtime trace

Every runtime stage ran under `bwrap --unshare-all --die-with-parent --dev-bind / /` with tmpfs masks over both known hardcoded install roots: `/home/rmessinger/dev/Command and Conquer Generals` and `/home/rmessinger/dev/Command & Conquer Generals - Zero Hour`. HOME, XDG_CONFIG_HOME, and DOTNET_CLI_HOME point into the stage root. The working directory is the scratch directory named in Section 1.4, except A1, A2, and A3, which run from the worktree. The real installs were masked in every stage and were read-only. No bypass is committed.

Discovery variables are unset in M1 and A1. M2 and M3 set `CNC_GENERALS_PATH` to a synthetic directory. A2 and A3 do the same with the test runner. A4 through A9 pass the synthetic install root as an argument to MapProbe, and all discovery variables are unset. Registry discovery is excluded on Linux by `InstallationLocators.GetAllForPlatform`.

### 1.4 Command records

The log directory is `/home/rmessinger/log/a6-wp1296/`. Run roots are under `/tmp/opencode/a6-wp1296/`. The repository root is `/home/rmessinger/dev/Panopticon-a6-g1`.

The common sandbox prefix for every runtime stage is:

```text
bwrap --unshare-all --die-with-parent --dev-bind / / \
  --tmpfs "/home/rmessinger/dev/Command and Conquer Generals" \
  --tmpfs "/home/rmessinger/dev/Command & Conquer Generals - Zero Hour" \
  --setenv HOME <root>/home \
  --setenv XDG_CONFIG_HOME <root>/config \
  --setenv DOTNET_CLI_HOME <root>/home \
  --chdir <cwd> \
  env <variable settings> <argv>
```

`<variable settings>` is `-u CNC_GENERALS_PATH -u CNC_GENERALS_ZH_PATH -u EMPIRE_EARTH_II_PATH` for discovery-denied stages, and `CNC_GENERALS_PATH=<value> -u CNC_GENERALS_ZH_PATH -u EMPIRE_EARTH_II_PATH` for bypass stages.

Setup for every placeholder root uses the same script, with `<root>/install` as the argument:

```sh
bash /tmp/opencode/a6-wp1296/setup_synthetic_host.sh <root>/install
```

The script creates `Data/INI` under its argument and writes one zero-byte file for each of the 32 `InitFile` entries listed in `GeneralsSubsystemLegendIni` (`src/Panopticon.Simulation/Content/SubsystemLoader.cs`, 32 `InitFile` lines).

Initial M1, with the discovery variables unset and an isolated root:

```sh
bwrap --unshare-all --die-with-parent --dev-bind / / \
  --tmpfs "/home/rmessinger/dev/Command and Conquer Generals" \
  --tmpfs "/home/rmessinger/dev/Command & Conquer Generals - Zero Hour" \
  --setenv HOME /tmp/opencode/a6-wp1296/model-initial/home \
  --setenv XDG_CONFIG_HOME /tmp/opencode/a6-wp1296/model-initial/config \
  --setenv DOTNET_CLI_HOME /tmp/opencode/a6-wp1296/model-initial/home \
  --chdir /tmp/opencode/a6-wp1296/model-initial/cwd \
  env -u CNC_GENERALS_PATH -u CNC_GENERALS_ZH_PATH -u EMPIRE_EARTH_II_PATH \
  dotnet /home/rmessinger/dev/Panopticon-a6-g1/src/Panopticon.Tools.TestHarness/bin/Debug/net10.0/Panopticon.Tools.TestHarness.dll --headless --built-in-scenario GltfRuntimeProof --gltf-fixture-root /home/rmessinger/dev/Panopticon-a6-g1/test/Panopticon.Simulation.Tests/Content/Importing/Gltf/Fixtures
```

Initial A1, with the discovery variables unset and the test run from the worktree:

```sh
bwrap --unshare-all --die-with-parent --dev-bind / / \
  --tmpfs "/home/rmessinger/dev/Command and Conquer Generals" \
  --tmpfs "/home/rmessinger/dev/Command & Conquer Generals - Zero Hour" \
  --setenv HOME /tmp/opencode/a6-wp1296/map-initial/home \
  --setenv XDG_CONFIG_HOME /tmp/opencode/a6-wp1296/map-initial/config \
  --setenv DOTNET_CLI_HOME /tmp/opencode/a6-wp1296/map-initial/home \
  --chdir /home/rmessinger/dev/Panopticon-a6-g1 \
  env -u CNC_GENERALS_PATH -u CNC_GENERALS_ZH_PATH -u EMPIRE_EARTH_II_PATH \
  dotnet test test/Panopticon.Simulation.Tests/Panopticon.Simulation.Tests.csproj --no-build --no-restore --nologo --filter FullyQualifiedName=Panopticon.Tests.Content.Importing.MapSources.ConvertedMapLoadTests.AbsentSidesListSection_DefaultSurvivesSkirmishSideSetup
```

The per-stage table below uses the same prefix. Every row keeps both Generals masks. The `env` column lists only the variables set or unset beyond the initial stages.

| Stage | Log | Root | Environment | Cwd | Argv after `env` | Mode |
|---|---|---|---|---|---|---|
| M2 | `trace-model-02-empty-host-bypass.log` | `/tmp/opencode/a6-wp1296/model-empty-host` | `CNC_GENERALS_PATH=<root>/empty-install`; ZH and EE2 unset | `<root>/cwd` | Same as M1 argv | Empty directory, no placeholders |
| M3 | `trace-model-03-empty-ini-bypass.log` | `/tmp/opencode/a6-wp1296/model-empty-inis` | `CNC_GENERALS_PATH=<root>/install`; ZH and EE2 unset. Setup first on `<root>/install` | `<root>/cwd` | Same as M1 argv | 32 placeholders |
| M3 repeat | `trace-model-04-empty-ini-repeat.log` | `/tmp/opencode/a6-wp1296/model-empty-inis-repeat` | Same as M3. Setup first on `<root>/install` | `<root>/cwd` | Same as M1 argv | 32 placeholders, fresh root |
| A2 | `trace-map-02-empty-host-bypass.log` | `/tmp/opencode/a6-wp1296/map-empty-host` | `CNC_GENERALS_PATH=<root>/install`, which is empty; ZH and EE2 unset | Worktree | Same as A1 argv | Empty directory |
| A3 | `trace-map-03-empty-ini-bypass.log` | `/tmp/opencode/a6-wp1296/map-empty-inis` | `CNC_GENERALS_PATH=<root>/install`. Setup first on `<root>/install` | Worktree | Same as A1 argv | 32 placeholders |
| A4 | `trace-map-04-scene-empty-inis.log` | `/tmp/opencode/a6-wp1296/map-scene-empty-inis` | All discovery unset. Setup first on `<root>/install` | `<root>/cwd` | `dotnet /tmp/opencode/a6-wp1296/map-probe/bin/Debug/net10.0/MapProbe.dll <root>/install` | No flag |
| A5 | `trace-map-05-scene-synthetic-terrain.log` | `/tmp/opencode/a6-wp1296/map-scene-terrain` | Same as A4 | `<root>/cwd` | Same as A4 plus `--with-terrain` | `--with-terrain` |
| A6 | `trace-map-06-scene-render-content.log` | `/tmp/opencode/a6-wp1296/map-scene-render-content` | Same as A4 | `<root>/cwd` | Same as A4 plus `--with-render-content` | `--with-render-content` |
| A7 | `trace-map-07-scene-game-data.log` | `/tmp/opencode/a6-wp1296/map-scene-game-data` | Same as A4 | `<root>/cwd` | Same as A4 plus `--with-game-data` | `--with-game-data` |
| A8 | `trace-map-08-scene-player-rules.log` | `/tmp/opencode/a6-wp1296/map-scene-player-rules` | Same as A4 | `<root>/cwd` | Same as A4 plus `--with-player-rules` | `--with-player-rules` |
| A9 | `trace-map-09-independent-scene.log` | `/tmp/opencode/a6-wp1296/map-scene-independent` | Same as A4 | `<root>/cwd` | Same as A4 plus `--with-independent-scene` | `--with-independent-scene` |
| A9 repeat | `trace-map-10-independent-scene-repeat.log` | `/tmp/opencode/a6-wp1296/map-scene-independent-repeat` | Same as A4 | `<root>/cwd` | Same as A9 | `--with-independent-scene`, fresh root |

The A4 through A9 roots each hold 32 `Data/INI` placeholder files and the MapProbe output, as observed on disk. The `Configuration.Spectator=true` setting used in A9 and its repeat is set by the MapProbe, not by an environment variable.

### 1.5 Executed results

M1: exit 1 after `Could not find an installation of Command & Conquer (tm): Generals.` This is a handled gate with no exception. Steam reports the isolated libraryfolders path as missing.

M2: exit 134. Top frames: `ContentManager.LoadIniFile` line 164 (`ContentManager.cs`), `SubsystemLoader.Load` line 177, `ContentManager..ctor` line 91, `Game..ctor` line 751, `GltfRuntimeProofScenario.Run` line 79. The error names no missing file.

M3: exit 0 with six captures: `gltf-pbr-materials-static`, `gltf-rigid-scene-t0_0`, `gltf-rigid-scene-t1_0`, `gltf-animated-skin-t0_0`, `gltf-animated-skin-t0_5`, `gltf-animated-skin-t1_0`. Terrain, faction, map, stock model, stock texture, and UI resources are not needed for this standalone proof. Embedded engine shaders and font fallback work. Missing Mouse, Water, MapCache, HeaderTemplate, audio, and control-bar INI files warn without blocking. No further failure occurred. Visual correctness was not reviewed.

M3 repeat: exit 0 with the same six captures as M3.

A1: exit 1, `InvalidOperationException` `Sequence contains no elements`, from `InstalledFilesTestData.GetInstallation` line 17 (`test/Panopticon.Simulation.Tests/Data/InstalledFilesTestData.cs`), called at `ConvertedMapLoadTests.cs` line 369. This route uses `MapFile.CreateEmpty` and does not reach `Scene3D`.

A2: exit 1, the same `ContentManager.LoadIniFile` NullReferenceException as M2, at `ConvertedMapLoadTests.cs` line 400.

A3: exit 1, NullReferenceException at `SidesListUtility.CreateTeamsFromScbFile` line 353, from a missing `Data\Scripts\SkirmishScripts.scb`, then `SetupSkirmishGameSides` line 212 and `SetupGameSides` line 38. `Scene3D` is not reached. This is the skirmish-script route: the test path calls the skirmish side setup, which opens the scripts file.

| Id | Mode flag | Added synthetic content | First exception and top frames | Reached |
|---|---|---|---|---|
| A4 | none | Empty INI placeholders only | NullReferenceException at `Terrain.CreateTextures` line 979 (`terrainType.Texture`); `Terrain..ctor` line 168; `Scene3D..ctor` line 498; `Game.LoadMap` line 965 | Real scene path entered |
| A5 | `--with-terrain` | One synthetic Terrain block and generated 1 by 1 TGA | NullReferenceException at `Terrain.BuildCausticsTextureArray` line 364, because `causts00` is absent; `Terrain..ctor` line 193; `Scene3D..ctor` line 498; `Game.LoadMap` line 965 | Terrain texture creation passed |
| A6 | `--with-render-content` | Generated `causts00` to `causts31`, `tsnoiseurb`, and `tscloudmed` TGAs | IndexOutOfRangeException at `PartitionCellManager.OnNewGame` line 118; `Game.set_Scene3D` line 574; `Scene3D..ctor` line 152; `Game.LoadMap` line 965. Empty GameData leaves `PartitionCellSize` zero | Caustics and macro textures passed |
| A7 | `--with-game-data` | GameData with `PartitionCellSize=10.0` | KeyNotFoundException for key 1 at `ScopedAssetCollection.GetByInternalId` line 118; `Rank.SetRank` line 23; `Rank..ctor` line 18; `Player..ctor` line 216; `PlayerManager.OnNewGame` line 29; `Scene3D..ctor` line 154 | Partition cell setup passed |
| A8 | `--with-player-rules` | `Rank 1` | InvalidOperationException `No ControlBarScheme could be found for the specified side, and no ControlBarScheme for the Observer side could be found either.` at `ControlBarSchemeExtensions.FindBySide` line 12; `GeneralsControlBarSource.Create` line 820; `Game.StartGame` line 1184; `StartSinglePlayerGame` line 1241 | Rank and map sides passed |
| A9 | `--with-independent-scene` | Same as A8, plus `Configuration.Spectator=true`. Spectator mode selects the observer as local player in `PlayerManager.OnNewGame` (`src/Panopticon.Simulation/Logic/PlayerManager.cs` lines 69 to 79) and skips non-observer control-bar creation in `Game.StartGame` (lines 1182 to 1186) | Exit 0, after-`StartSinglePlayerGame` marker, Scene3D, Terrain, and Lighting all true, player count 5, `CurrentMapPath` `Maps/Independent.map` | Full scene and start path completed |
| A9 repeat | `--with-independent-scene` | Same as A9, fresh root | Exit 0, same markers and results as A9 | Full scene and start path completed |

All A4 through A9 logs show the missing-INI warnings from M3 and a `Terrain dirt: no dirt texture available` warning. A5 onward also show `Prefiltered terrain data unavailable`. These warnings did not block the paths.

### 1.6 Unexecuted

The following have source reading only, or were not reached by any trace. Their outcomes are not inferred.

Roads and bridges, water areas, placed object definitions, starting buildings, non-spectator UI assets beyond the reported control-bar scheme failure, actual rendered-frame correctness, mixed-source units and combat, Generals-only control, Zero Hour base-game behavior, and Windows registry discovery.

Established by execution on the A4 through A9 routes: InitFile existence, a Terrain definition with TGA, 32 caustics plus macro and cloud fallbacks, a positive `PartitionCellSize`, Rank 1, map-created sides, and a non-observer ControlBarScheme. Embedded shaders need no stock shader archive in these runs. Missing audio and optional INI warnings did not block these paths.

The skirmish-script lookup was executed only on the A1 to A3 test route. A4 through A9 call the public `StartSinglePlayerGame` route, which passed sides setup with no scripts file in the synthetic root. Source reading shows that `SkirmishScripts.scb` and `MultiplayerScripts.scb` are read only on the skirmish and multiplayer routes of legacy host-resident loads, never on the single-player route (`SidesListUtility.SetupGameSides`). The A1 to A9 results are unchanged. OP #1301 resolves the difference: independent maps add no implicit scripts.

No A6 exit-matrix case is accepted by this document. The M3 and M3 repeat captures and the A9 and A9-repeat outcomes are execution results only; visual correctness was not reviewed.

## 2. Inventory

Rows group behavior by cause. A row with several call sites lists the representative symbol and the other sites in the behavior text.

### 2.1 Identity and version gates

| File and symbol | Behavior | Consumer | Reproduction | Classification | Owner |
|---|---|---|---|---|---|
| `README.md`, opening section and OpenSAGE attribution | Project name and attribution statement. Resolved: the opening section, developer guide and agent guidance describe a multi-source simulation framework and separate the no-installation path from installed titles. The OpenSAGE attribution and the Electronic Arts notice are unchanged. | Readers and contributors | Unexecuted | project identity | #1295 |
| `src/Panopticon.Mods.BuiltIn/GameDefinition.cs`, `GameDefinition` static dictionary keyed by `SageGame`, `FromGame`, `TryGetByName` | Closed set of five SAGE games. `All` and `FromGame` are the only lookup paths. Non-SAGE content has no registration point, and model and map capabilities are not separate from the SAGE identity. Resolved: provider registration and capabilities moved to `ContentProviderCatalog` and `ContentProviderDescriptor` (`ContentSource`, `ContentProviderCapabilities`), and `ContentSelection` separates the rules host, map provider and model providers. Under `src`, no code outside `GameDefinition.cs` references `GameDefinition`; test code still calls `GameDefinition.FromGame` and `GameDefinition.All`. | Launcher, ScenarioBuilder, GeoImport catalog | M1 (`ScenarioBuilder` resolved the definition before the gate) | accidental assumption | #1298 |
| `src/Panopticon.Mods.Generals/GeneralsDefinition.cs`, `Game`, `Identifier`, `DisplayName`, `RegistryKeys`, `Steam`, `LauncherExecutable`, `LauncherImagePath`, `MainMenu` | Source identity: `SageGame.CncGenerals`, identifier `cnc_generals`, registry key, Steam app 2229870, `generals.exe`, `Install_Final.bmp`, `Menus\MainMenu.wnd`. Justified exception: these members are title identity declared on `GeneralsDefinition` in `Panopticon.Mods.Generals`. | Discovery, launcher, main menu | M1 (identifier and display name in the gate message and Steam path) | project identity | #1298 |
| `src/Panopticon.Mods.Generals/GeneralsDefinition.cs`, `Probe` lines 51 to 54 | Requires `generals.exe` and `INI.big` at the root. Justified exception: `GeneralsDefinition` declares `RequiredInstallFiles` (`generals.exe`, `INI.big`), matched case-insensitively by `InstallationFileProbe`. Discovery, which the Launcher uses, probes through `ContentProviderDescriptor.Probe`, and `GameFromPath` is gone. | Launcher `GameFromPath` (`src/Panopticon.Launcher/Program.cs` line 161) | Unexecuted (`EnvironmentInstallationLocator` does not call `Probe`) | project identity | #1298 |
| `src/Panopticon.Mods.Generals/GeneralsDefinition.cs`, `CreateAssetLoadStrategy` lines 44 to 47 and `PathResolvers.W3d` / `PathResolvers.GeneralsTexture` | W3D model and Generals texture path resolution. Justified exception: the Generals and Zero Hour definitions declare their own `CreateAssetLoadStrategy` and `PathResolvers`. `Game` takes the strategy from the host definition, and the engine host uses a texture-only one. | On-demand asset loading | Unexecuted | project identity | #1298 |
| `src/Panopticon.Mods.Generals/GeneralsZeroHourDefinition.cs`, `Game` line 15 and `BaseGame` | Zero Hour identity with `SageGame.CncGeneralsZeroHour` and a base-game dependency. Justified exception: `GeneralsZeroHourDefinition` declares its dialect, identifier and `BaseGame`. The catalog declares `requiredBaseSourceId` `generals`, and `InstallationDiscovery` reports a missing base as `MissingBaseDependency`. | Discovery, base mounting | Unexecuted | project identity | #1298 |
| `src/Panopticon.Simulation/Content/Importing/Units/Packages/UnitPackageFormat.cs`, `SupportedGeneralsIniDialect` and `SupportedGeneralsIniDialectVersion` (lines 14 to 16), checked in `H4UnitPackageWriter.cs` lines 399 to 404 and `RetainedIniRebuilder.cs` lines 38 to 54 | Retained-block dialect and version gate. Justified exception: the dialect and version constants validate the retained-block package format in `H4UnitPackageWriter` and `RetainedIniRebuilder` and select no content. | Unit package read and write | Unexecuted | legitimate format or version check | #1297 |
| `AddedIn`, `IniEnum`, `ScriptAction`, and parser checks in INI import code (unit and model examples) | Version and enum validation during INI parse. Justified exception: `AddedInAttribute`, `IniEnumAttribute` and `ScriptActionAttribute` declare format names, version metadata and action availability; they select no installation or content. | Unit and model import | Unexecuted | legitimate format or version check | #1297 |
| `ValidatedMapInterchange.Create`, called from `MapFile.FromInterchange` (`src/Panopticon.Simulation/Data/Map/MapFile.cs` line 205), and map-side version checks |  Map interchange validation before construction. Justified exception: validates map interchange format and schema versions only. It selects no installation or content. | Map load, map converters | Unexecuted | legitimate format or version check | #1301 |

### 2.2 Provider discovery and mounting

| File and symbol | Behavior | Consumer | Reproduction | Classification | Owner |
|---|---|---|---|---|---|
| `src/Panopticon.Simulation/Data/InstallationLocator.cs`, `InstallationLocators.GetAllForPlatform` lines 126 to 135, `FindAllInstallations` lines 137 to 154 | Locator order is environment, Steam, then registry on Windows. Results keep first-seen order and callers select with `First` or `FirstOrDefault`. Justified exception: production selection no longer uses locator order or first match, because `InstallationDiscovery` and `ContentSelectionResolver` report several valid paths as ambiguous, and `FindAllInstallations` and `GameInstallation.FindAll` have no callers under `src`. Three test helpers look for one named title on the operator's machine, with the environment variable first, and take the first match: `test/Panopticon.Simulation.Tests/InstalledAssets/InstalledAssetsEnvironment.cs` line 47, `test/Panopticon.Tools.WorldBuilder.GeospatialImport.Tests/WorldBuilderGeospatialImportSessionTests.cs` line 367, and `test/Panopticon.Tools.WorldBuilder.GeospatialImport.Tests/WbImportRoundtripProofTests.cs` line 194. | Launcher, ScenarioBuilder, benchmark, ReplaySketch, WorldBuilder, GeoImport, test discovery | M1 (registry excluded on Linux; environment and Steam probed) | accidental assumption | #1298 |
| `src/Panopticon.Simulation/Data/InstallationLocator.cs`, `EnvironmentInstallationLocator.FindInstallations` lines 66 to 81 | Accepts any existing directory from `<IDENTIFIER>_PATH` without calling `Probe` (line 73). Base game is taken with `FindInstallations(game.BaseGame).First()` (line 78), which throws if no base is found. Resolved: `EnvironmentInstallationLocator` probes through `IGameDefinition.Probe` and skips an expansion without a base, and `InstallationDiscovery` reports the missing base. One variable yields at most one path, so the base lookup cannot depend on enumeration order. | Every environment-driven entry point | M1 (unset, no match); M2 (empty directory accepted, reached `Game` constructor). Base `First()` Unexecuted | accidental assumption | #1298 |
| `src/Panopticon.Simulation/Data/InstallationLocator.cs`, `RegistryInstallationLocator.FindInstallations` lines 98 to 121 | Base game taken with `FirstOrDefault` (line 105); a missing base returns empty. Registry values are checked only with `Directory.Exists` (line 93). Resolved: `RegistryInstallationLocator` probes each path, and commit `518c4cc23` returns no expansion, with a warning naming every path, when several distinct base installs are found (`InstallationLocators.SelectBaseGame`). The registry path has no test on Linux; the shared helper is covered through the Steam locator tests. | Windows discovery | Unexecuted (excluded on Linux) | accidental assumption | #1298 |
| `src/Panopticon.Simulation/Data/SteamInstallationLocator.cs`, `GetGameInstallationPath` lines 70 to 102 and `FindInstallations` lines 60 to 68 | `containsAppId` is forced to `true` (line 85), so the first library folder with a directory wins. The yielded `GameInstallation` has no base game, so a Zero Hour request through Steam receives no base. Resolved: `SteamInstallationLocator` considers every library folder, probes each path and resolves the base, and commit `518c4cc23` refuses several distinct base installs. Tests: `SteamInstallationLocatorTests.FindInstallations_ZeroHourWithTwoDistinctBases_ReturnsNothing`. | Steam entry point | M1 (isolated libraryfolders path reported missing) | accidental assumption | #1298 |
| `src/Panopticon.Simulation/Data/InstallationLocator.cs`, `GameInstallation.CreateFileSystem` lines 44 to 48 | Composes the install root as `CompositeFileSystem(DiskFileSystem, BigFileSystem)`. Loose disk files override archive entries of the same path. Justified exception: loose files over BIG archives is SAGE file-system layering for the declared install; it selects no installation. | Every content load | M2 and A4 to A9 (composition over synthetic roots) | legitimate format or version check | #1298 |
| `src/Panopticon.Simulation/Data/InstallationLocator.cs`, `GameInstallation.CreateFileSystem` lines 50 to 55 | When a base game is present, adds `BigFileSystem` over the base root only. The base root is not probed and has no disk layer. Zero Hour mounting therefore depends on the base being discovered and reachable through BIG archives alone. Justified exception: the base is a dependency declared by the title, and a missing or ambiguous base is reported. `GameInstallation.CreateFileSystem` mounts the base as `BigFileSystem` only, so loose files in the base folder are not read. A6 leaves this mounting unchanged, and it adds no Generals dependency for another title (`src/Panopticon.Simulation/Data/InstallationLocator.cs`, lines 71 to 77). | Zero Hour and any definition with a base | Unexecuted | accidental assumption | #1298 |
| `src/Panopticon.IO/SkudefReader.cs`, fallback `new StringReader("add-bigs-recurse .")` at line 61 and directive handling at line 87 | Generals fallback when no `.skudef` exists: recurse all `.big` files under the root. Justified exception: titles without a `.skudef` need the default `add-bigs-recurse` directive; this handles the install format and selects no installation or content. | Asset file system | Unexecuted | legitimate format or version check | #1298 |
| `src/Panopticon.IO/SkudefReader.cs`, fixed load order for recursed archives | Archive load order is a fixed heuristic and is not declared by the install. Justified exception: the order is SAGE archive format behavior, reached only through `BigFileSystem`. `SkudefReader.GetBigFiles` sorts the archives present in the chosen install (`ZH_Generals`, `ZH` suffix, `Patch` prefix, then name) and neither looks for nor requires Generals files. Engine-host content uses a factory file system and path-only content uses `DiskFileSystem`, so neither constructs a `BigFileSystem` (`src/Panopticon.IO/SkudefReader.cs`, lines 110 to 172). | Asset file system | Unexecuted | accidental assumption | #1298 |
| `src/Panopticon.Launcher/Program.cs`, `Options` `Game` default `SageGame.CncGenerals` (line 31), `GameFromPath` lines 153 to 173 | Launcher default is Generals. `GameFromPath` probes all definitions with `Probe` (line 161) and selects with `FirstOrDefault` (line 173). The base path is resolved through `GameFromPath` (line 177). Resolved: `Options.Game` has no default and `GameFromPath` is gone. `LauncherStartup.Plan` selects a title through `InstallationDiscovery` and `ContentSelectionResolver`, and refuses several matching titles unless one is the declared expansion of the others. | Launcher | Unexecuted | accidental assumption | #1298 |
| `src/Panopticon.Launcher/Program.cs`, `DefaultSkirmishPlayers` lines 94 to 97 | Default skirmish players are `FactionAmerica` and `FactionGLA` when no `--players` value is given. Resolved: commit ccc8d327a and its follow-up. The default sides apply only to Generals and Zero Hour, with faction names from `GeneralsMapDefaults`. Another title is refused only when a skirmish map (a multiplayer map cache entry) is started without `--players` or with a player token lacking `faction:`; its single-player maps are unaffected. Independent-map and engine-hosted starts take their sides from the map. | Launcher skirmish start | Unexecuted | accidental assumption | #1298 |
| `src/Panopticon.Tools.TestHarness/ScenarioBuilder.cs`, `ResolveInstallation` lines 26 to 44 | With an explicit `GamePath`, builds `new GameInstallation(definition, path)` with no base (line 33). With auto-detection, `FindAll(...).FirstOrDefault()` (line 34). The gate message is `Could not find an installation of ...` Resolved: `ResolveContent` (replacing `ResolveInstallation`) resolves through `ToolContentResolver` with per-title providers; a configured path keeps the required base install; no first-match. | TestHarness `Program.cs` lines 259 and 415, `B4aConsumerProofRunner.cs` line 78 | M1 (auto-detection gate message, exit 1). Explicit-path base loss Unexecuted | accidental assumption | #1299 |
| `src/Panopticon.Tools.TestHarness/TestHarnessConfig.cs`, `Game` property line 32 | Default game is `SageGame.CncGenerals` when the configuration does not set one Resolved: null by default. `ScenarioContentRequirements.LegacyDefaultGame` is the one declared default, and its use when resolving content is logged. The validation ground fallback in `ScenarioBuilder.BuildValidationGroundRun` uses it without a log line. | `ScenarioBuilder`, every TestHarness entry point that reads the configuration | Unexecuted | accidental assumption | #1299 |
| `src/Panopticon.Tools.ReplaySketch.Core/Services/GeneralsInstallationService.cs`, `TryGetInstallation` lines 34 to 48 | Cached per session. Discovery uses `FindAllInstallations(GeneralsDefinition.Instance)` Resolved: resolves through `ToolContentResolver`. The explicit path is held on the instance and the process environment is not written. Failures report the reason, and several discovered installs are ambiguous. Only successes are cached, and a missing cached folder is resolved again. | ReplaySketch view model and screenshot path | Unexecuted | accidental assumption | #1299 |
| `src/Panopticon.Tools.ReplaySketch.Avalonia/ViewModels/MainViewModel.cs` lines 208 and 324, `src/Panopticon.Tools.ReplaySketch.Avalonia/ScreenshotCapture.cs` lines 56 to 65 | Persists the install path under the preference key `cnc_generals_path`. Screenshot path resolves through the same service Resolved: the preference key `cnc_generals_path` and its stored values are unchanged. The path is passed to the service and to child processes. Without an install the preview command is disabled and the reason is exposed as `ContentUnavailableReason`; `ScreenshotCapture` reports the reason and writes a .error file instead of an image. | ReplaySketch UI | Unexecuted | accidental assumption | #1299 |
| `src/Panopticon.Tools.ReplaySketch.Core/Model/ValidationGroundScenario.cs`, `Game` property line 30 | Default game is the string `CncGenerals` Justified exception: the stock scenario names Generals units and maps; the requirement is declared in `StockContentRequirements` and the serialized value is unchanged. | Unit validation ground scenario model | Unexecuted | accidental assumption | #1299 |
| `src/Panopticon.Benchmarks.Simulation/BenchmarkInstallationResolver.cs` lines 11 to 16, `SimulationBenchmarkScenario.cs` | `FindAllInstallations(GeneralsDefinition.Instance)` with first-match selection Resolved: shared resolver; returns the reason on failure. Generals stays required because the benchmark scenarios name stock content (`RequiredGame`). | Simulation benchmarks | Unexecuted | accidental assumption | #1299 |
| `src/Panopticon.Tools.WorldBuilder.Avalonia/Program.cs` line 312, `MainWindow.cs` line 67, `Services/WbImportRoundtripWorkflow.cs` line 89 | `GameInstallation.FindAll([GeneralsDefinition.Instance]).FirstOrDefault()` in three places. `src/Panopticon.Tools.WorldBuilder.Avalonia/Services/WorldBuilderPreferences.cs` line 12 persists the same selection. `GeospatialImportWindow` (`Views/GeospatialImportWindow.cs` line 30) receives the installation from these entry points Resolved: the three lookups use `WorldBuilderInstallationResolver` (no first-match). Environment and auto-discovery come first; the saved path is used when they find nothing and is otherwise reported when ignored. Without an install the editor starts, the 3D viewport shows a notice with the reason, and the terrain import reports the reason and does not run. | WorldBuilder | Unexecuted | accidental assumption | #1299 |
| `src/Panopticon.Tools.Sav2Json/Program.cs` line 24 | `FindAllInstallations(definition).First()` Resolved: shared resolver with an optional `--game-path`; failures exit non-zero with the reason. | Sav2Json tool | Unexecuted | accidental assumption | #1299 |
| `src/Panopticon.Tools.GeoImport/InstallationTerrainTextureCatalog.cs` lines 29 to 30 |  `GameDefinition.FromGame(SageGame.CncGenerals)` and first-match `FirstOrDefault` catalog. Resolved: `InstallationDiscovery` and `ContentSelectionResolver` select the `generals` provider for the catalog. Not-configured, invalid, and ambiguous states fail with provider-labelled corrective errors, never first-match. | GeoImport texture selection | Unexecuted | accidental assumption | #1301 |

### 2.3 Boot and unit content

| File and symbol | Behavior | Consumer | Reproduction | Classification | Owner |
|---|---|---|---|---|---|
| `src/Panopticon.Simulation/Game.cs`, `Game(GameInstallation installation, ...)` constructor (line 636 onward; reached at line 751 in the traces) | Takes one installation and one definition. Constructs the global `AssetStore` and `ContentManager` from it. Resolved: `Game` builds `AssetStore` and `ContentManager` from the rules host installation and its definition, including the engine host with no path. Map and model providers bind through `ContentResolution`, and a missing required INI fails with `RequiredIniFileMissingException`. | Every entry point | M2 (NullReferenceException through `Game..ctor` line 751) | accidental assumption | #1298 |
| `src/Panopticon.Simulation/Content/SubsystemLoader.cs`, `Load` lines 173 to 178 and `GetFilesForSubsystem` | Iterates the subsystem's InitFile entries and loads each. A missing entry is yielded and passed on, which causes the NullReferenceException in `ContentManager.LoadIniFile` line 164. Resolved: `SubsystemLoader` resolves each declared `InitFile` through `RequireFile`, which throws `RequiredIniFileMissingException` naming the file, provider and path. | Boot | M2 (NullReferenceException, `SubsystemLoader.Load` line 177); M3 (zero-byte placeholders pass) | accidental assumption | #1298 |
| `src/Panopticon.Simulation/Content/SubsystemLoader.cs`, `GeneralsSubsystemLegendIni` (line 13) and the Generals case at lines 150 to 154 | Retrofitted `subsystemlegend.ini` for Generals, which did not ship one. Justified exception: Generals ships no `subsystemlegend.ini`, so the Generals and Zero Hour definitions declare the built-in legend. Other titles read the installed file, and the engine host supplies its own. | Boot | M3 (executed with zero-byte placeholders) | project identity | #1298 |
| `src/Panopticon.Simulation/Content/ContentManager.cs`, constructor (line 51) and `LoadIniFile` (line 164) | Constructs the manager and loads INI files, with no per-file tolerance in the traces. Resolved: a missing optional INI is skipped with a warning by `ContentManager.LoadIniFile(string)`, and a missing required one throws `RequiredIniFileMissingException`. | Boot | M2 (NullReferenceException at line 164); M3 (warnings only) | accidental assumption | #1298 |
| `src/Panopticon.Simulation/Content/ContentManager.cs`, `Data\Patch.str` load (line 120) | Loads Generals `Patch.str` for translations. Justified exception: `Data\Patch.str` is a Generals and Zero Hour stock translation file; `ContentManager` loads it by rules dialect from the bound file system and selects no installation. The engine host reports the Generals dialect, so it requests the file too. `LoadStrFile` returns false when the file is absent, and `ContentManager` ignores the result without a log line. | Boot | M3 (not reported as missing) | project identity | #1298 |
| `src/Panopticon.Simulation/Content/ContentManager.cs`, `GeneralsUnitImport.Run` (line 137) and `UnitImport` property; `GeneralsUnitImport` is in `src/Panopticon.Simulation/Content/Importing/Units/Generals/GeneralsUnitImport.cs` | Imports Generals units unconditionally at boot. Resolved: `ContentManager` runs `game.Definition.CreateBootUnitImport()`. Only the Generals and Zero Hour definitions supply `GeneralsBootUnitImport`, and the default is `null`. | Boot, units | Unexecuted | accidental assumption | #1297 |
| `src/Panopticon.Simulation/Content/Importing/Units/Materialization/UnitContentPublisher.cs`, `source.Equals(ContentSource.Generals)` at line 138 | Resolves Generals built-ins through a special case, while `SourceContentCollections` already isolates other sources. Justified exception: the `ContentSource.Generals` special case in `UnitContentPublisher` is replaced by `AssetStore.RootUnitSource`. The internal `AssetStore` constructor still defaults it to `ContentSource.Generals` for Generals-dialect stores (`src/Panopticon.Simulation/Content/AssetStore.cs:194`). `Game` and `MapSourceContent` set it explicitly, so the default affects only stores built without a definition, mainly in tests. The production stores built that way (`TerrainTextureCatalog`, `RetainedIniRebuilder`, `StandaloneModelCapture`, `TerrainTextureBakeRunner`) do not reach `UnitContentPublisher` or `StagedPackReader`. | Unit publish | Unexecuted | accidental assumption | #1297 |
| `src/Panopticon.Simulation/Content/Importing/Units/Packages/StagedPackReader.cs`, parameter default `SageGame game = SageGame.CncGenerals` (line 103), `registry ?? GeneralsUnitAdapter.CreateRegistry()` (line 138), `ContentSource.Generals` default (line 243) | Game, source, and registry default to Generals when not given. Resolved: `StagedPackReader.LoadAndPublish` requires the game and registry factory with no defaults. The source comes from the package manifest, and the dialect and registry come from `UnitPackageImportPolicy`, which `ContentManager` passes as the factory. | Unit pack read | Unexecuted | accidental assumption | #1297 |
| `src/Panopticon.Simulation/Content/Importing/Units/Packages/UnitPackageManifestReader.cs`, line 378 | Absent source identity defaults to `ContentSource.Generals`. Source-less older manifests depend on this. Resolved: a manifest with no source identity is a `PayloadInvalid` error in `UnitPackageManifestReader`, and `H4UnitPackageReader` rejects it. The remaining `LegacySource` fallback only types overrides of an already rejected manifest. | Unit pack read | Unexecuted | accidental assumption | #1297 |
| `src/Panopticon.Simulation/Content/Importing/Units/Packages/RetainedIniRebuilder.cs`, class and dialect checks (lines 14 to 54) | Rebuilds Generals INI retained blocks through the Generals staging and adapter path by design. Justified exception: `RetainedIniRebuilder` validates the `generals-ini` dialect and rebuilds retained INI through the Generals path by design; it reads no installation. | Unit pack read | Unexecuted | legitimate format or version check | #1297 |
| `src/Panopticon.Simulation/Content/Importing/Units/Materialization/UnitConversionPolicy.cs`, `SourceUnitPolicy` `Generals` and `GeneralsZeroHour` (lines 63 to 71), `GeneralsFeetToMeters` (line 101) | Each source declares its unit scale and SageGame timing rather than one universal physical scale. Justified exception: `SourceUnitPolicy` declares the Generals and Zero Hour unit policy; each source declares its own, and no universal scale is assumed. | Unit conversion | Unexecuted | legitimate format or version check | #1297 |
| `src/Panopticon.Simulation/Content/Importing/Units/Materialization/ImportedVisualInstaller.cs` (line 15), `src/Panopticon.Simulation/Content/Importing/ExternalAssetSourceMount.cs` (line 18), `src/Panopticon.Simulation/Content/Importing/ExternalFormatFactory.cs` (line 16), `VisualAssetRequest` in `src/Panopticon.Simulation/Content/Importing/Units/Materialization/Types/VisualAssetTypes.cs` (line 13) | Existing source-mount and format-dispatch seams for imported visuals. `VisualAssetRequest` carries the source key and runtime name. Justified exception: these types are source-agnostic seams keyed by the request source and format id; they select no Generals content. | Unit visuals, external assets | Unexecuted | legitimate format or version check | #1297 |

### 2.4 Map load and scene

| File and symbol | Behavior | Consumer | Reproduction | Classification | Owner |
|---|---|---|---|---|---|
| `src/Panopticon.Simulation/Game.cs`, `LoadMap` (line 965), `MapReaderFactory` (line 886, used at lines 920 and 936), and `ContentManager.GetMapEntry` (`src/Panopticon.Simulation/Content/ContentManager.cs` line 171) |  Legacy and loose H3 packages load through the map reader factory. Other map lookups search only the user and install filesystems. Resolved: `Game.LoadMap` resolves map references through `ResolvedMapContent` and the bound map provider. Independent references are strict. Path-addressed packages load without an installed map search fallback. | Map load | A4 to A9 (`Maps/Independent.map` resolved from the synthetic root through the install filesystem) | accidental assumption | #1301 |
| `IMapReader` (`src/Panopticon.Simulation/Content/Importing/Maps/IMapReader.cs`), `LegacyMapReader` (`src/Panopticon.Simulation/Content/Importing/MapSources/LegacyMapReader.cs`), `MapBackendReaders` and `RuntimeBridge` (`MapSources/`), `MapPackageConverter` (`MapSources/MapPackageConverter.cs`, `FromInterchange` call at line 28), `GeneratedPackageContent` (`MapSources/GeneratedPackageContent.cs`), `LegacyMapPackageImporter` (`MapSources/Package/LegacyMapPackageImporter.cs`), `PackageReader` (`MapSources/Package/PackageReader.cs`) |  Format conversion and reading only. None of these reads the install. Justified exception: format-only readers and converters. None reads an installation, so no behavior change is needed. | Map import and conversion | Unexecuted | legitimate format or version check | #1301 |
| `src/Panopticon.Simulation/Data/Map/MapFile.cs`, `CreateFromHeights` (line 398), default `textureName` from `BlendTileData.DefaultTextureName` (`src/Panopticon.Simulation/Data/Map/BlendTileData.cs` line 14, `GrassType1`), `BlendTileData.Create` (line 74) |  Default texture `GrassType1` for generated maps. `CreateFromHeights` sets sides through `SidesList.CreateSkirmish` (line 415). Resolved: the texture name is a required explicit argument of `MapFile.CreateFromHeights` and `BlendTileData.Create`. The former default is supplied by `GeneralsMapDefaults.DefaultTextureName`. | Generated maps, geospatial preview, benchmarks | A4 to A9 (sides created by the `CreateFromHeights` route; A9 player count 5). The default texture name is Unexecuted because the probe passed `SyntheticGrass` | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Logic/Map/SidesList.cs`, `CreateSkirmish` (line 74) with `SkirmishFactions` `FactionAmerica` and `FactionGLA` (`MapFile.cs` line 425); `src/Panopticon.Tools.WorldBuilder.Core/NewMapFactory.cs` line 179 |  Faction template defaults for new skirmish sides. `MapFile.CreateFromHeights` uses `FactionAmerica` and `FactionGLA`. `NewMapFactory` passes the preset's faction list. Resolved: `SidesList.CreateSkirmish` and `MapFile.CreateFromHeights` take the faction template names as required explicit arguments. The former values are supplied by `GeneralsMapDefaults.DefaultSkirmishFactionTemplateNames` at the Generals call sites. | New map, map creation, generated maps | A4 to A9 (sides created through `CreateFromHeights`); `NewMapFactory` Unexecuted | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Data/Map/MapFile.cs`, `FromInterchange` (lines 201 to 256), `SidesList.CreateSkirmish([])` at line 256 |  When the `SidesList` section is absent, calls `CreateSkirmish` with an empty faction list. Resolved: an empty structural skirmish list adds no stock faction and reads no installed content. This describes the call only; the map format is unchanged. | Map import | Unexecuted | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Logic/Map/SidesListUtility.cs`, neutral player at index 0 (line 188), civilian selected by `Faction == "FactionCivilian"` (line 97), faction matching with the `Faction` prefix (lines 104 to 108), `CreateTeamsFromScbFile` line 353 via `GetScriptEntry(@"Data\Scripts\SkirmishScripts.scb")` at line 351, `SetupSkirmishGameSides` line 212 |  Assumes neutral at index 0, a civilian faction by name, and the `Faction` prefix. Opens `SkirmishScripts.scb` on the skirmish route. Resolved: for independent maps, sides come from the map declaration, and no implicit legacy scripts are added (`allowsImplicitSkirmishScripts` is false). `SkirmishScripts.scb` and `MultiplayerScripts.scb` are read only on the skirmish and multiplayer routes of legacy host-resident loads, never on the single-player route. | Skirmish side setup | A3 (NullReferenceException line 353, skirmish-script route). A4 to A9 did not show this failure, see Section 1.6 | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Logic/Player.cs`, `FromMapData` (line 766) |  Normalizes `America`, `China`, and `GLA` names and tolerates missing player templates. Resolved: `Player.FromMapData` prefix normalization of `FactionAmerica`, `FactionChina`, and `FactionGLA` applies only to legacy host-resident references. The independent `FactionAmericaX` test `EngineHost_IndependentFactionWithGeneralsPrefix_IsNotNormalized` asserts that both the side and the template are preserved. | Player creation | A7 (route reached; `Player..ctor` line 216). Normalization Unexecuted | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Logic/Rank.cs`, constructor (line 18) and `SetRank` (line 23) |  Requires internal ID 1 in the rank template collection. Resolved: the engine host declares its own engine-owned Rank 1 (`PanopticonEngineContent`), and installed rules hosts keep their own rank content. | Player creation | A7 (KeyNotFoundException for key 1); A8 (passes with `Rank 1`) | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Logic/PartitionCellManager.cs`, constructor line 66 reads `game.AssetStore.GameData.Current.PartitionCellSize`; `OnNewGame` line 100 sets `var extra = _game.SageGame >= SageGame.CncGeneralsZeroHour ? 1.0f : 0.0f`, and lines 102 and 103 add `extra` to each cell count |  Two assumptions. The grid shape adds one cell per axis from Zero Hour onward, which depends on enum order. A zero `PartitionCellSize` from GameData reaches the cell assignment at line 118 and throws IndexOutOfRangeException. Resolved: the zero or missing GameData `PartitionCellSize` is covered by explicit host and engine rules. Justified exception: the extra cell for `SageGame >= CncGeneralsZeroHour` remains for Zero Hour rule compatibility. No enum member or behavior is added. | Scene setup | A6 (zero GameData, IndexOutOfRangeException at line 118); A7 (`PartitionCellSize=10.0` passes) | accidental assumption | #1301 |
| `src/Panopticon.Simulation/GameData.cs`, `PartitionCellSize` (line 164 parse, line 794 property), and `src/Panopticon.Simulation/Graphics/Cameras/TacticalView.cs` line 1348 |  The GameData singleton supplies the partition cell size, which is consumed beyond construction (camera snap threshold). Resolved: the selected rules host or engine-owned defaults supply the map-independent GameData used by scene and camera code. The global store is not removed. | Scene, partitioning, camera | A6, A7 | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Terrain/Terrain.cs`, `CreateTextures` line 979 (`terrainType.Texture`) |  Resolves map terrain names through Terrain.ini and then Art/Terrain. Missing definition or TGA causes NullReferenceException. Resolved: terrain names resolve through source-scoped strict references. A missing terrain definition or texture is a diagnostic that fails strict loads. | Terrain | A4 (NullReferenceException line 979) | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Terrain/Terrain.cs`, `FallbackDirtTextureName` `DirtType1` (line 91) and dirt warning |  Falls back to `DirtType1` for craters. Missing dirt texture prints a warning. Resolved: the `DirtType1` lookup reads the map's own source, so an independent map receives no Generals fallback. An absent dirt texture produces the existing warning. | Terrain | A4 to A9 (warning printed); `DirtType1` resolution Unexecuted | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Terrain/Terrain.cs`, macro texture `tsnoiseurb.dds` fallback (line 191) |  Macro texture defaults to `tsnoiseurb.dds` when `EnvironmentData` has none. Resolved: the `tsnoiseurb.dds` macro fallback is kept only on the legacy host-resident path. An independent map without a macro texture gets a note, and the effect is off. | Terrain | A6 (generated TGA supplied); A5 passed line 191 without it | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Terrain/Terrain.cs`, `BuildCausticsTextureArray` (line 357 names `causts{i:D2}`; line 364 NullReferenceException) |  Resolves `causts00` through `causts31` unconditionally, including on a dry map. Resolved: `causts00` through `causts31` load only on the legacy host-resident path. Absent caustics on an independent map produce a note, and caustics are off. | Terrain | A5 (NullReferenceException line 364); A6 (generated caustics supplied) | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Scene3D.cs`, constructor (lines 150 to 154 in traces; lighting, GameData, roads, objects, waypoints), `Definition.CreateScene25D` (`GeneralsDefinition.cs` line 49) |  Requires lighting and GameData. Resolves roads, objects, and waypoints. Scene25D is created by definition. Resolved: `Scene3D` is composed through `ResolvedMapContent` at the `Game.LoadMap` boundary, with explicit selected-definition behavior. The engine host has no Generals control-bar requirement. | Scene | A4 to A9 (Scene3D created in A9). Roads, objects, and waypoints Unexecuted | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Game.cs`, `StartGame` lines 1140 to 1158 (spawn at line 1147, `CreateSkirmishPlayerStartingBuilding`) |  Spawns a starting building for each player when the game type is not `SinglePlayer` and `Configuration.SkipStartingBuildings` is false. Resolved: implicit starting buildings are limited to legacy host-resident loads (`AllowsImplicitStartingBuildings`). Independent maps use their own waypoints and add no stock starting buildings. | Skirmish and multiplayer start | Unexecuted (the MapProbe sets `SkipStartingBuildings=true`) | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Game.cs`, `StartGame` line 1184 and `src/Panopticon.Mods.Generals/Gui/GeneralsControlBar.cs`, `GeneralsControlBarSource.Create` (line 820) | Creates a control bar for every non-observer. Requires a ControlBarScheme for the side, or for Observer Justified exception: a control bar is created only when the definition supplies one; the engine host supplies none; titles that ship control bar schemes require the side or Observer scheme. | UI, skirmish start | A8 (scheme not found, exit 134); A9 (control bar bypassed with Spectator=true, exit 0) | accidental assumption | #1299 |
| `src/Panopticon.Simulation/Gui/ControlBar/ControlBarSchemeExtensions.cs`, `FindBySide` line 12 | Scheme lookup by side with no fallback beyond Observer Justified exception: only reached for titles that ship control bar schemes; the Observer fallback then throws on broken title data. | Control bar | A8 (InvalidOperationException line 12) | accidental assumption | #1299 |
| `src/Panopticon.Simulation/Game.cs`, `ShowMainMenu` (line 863); `src/Panopticon.Simulation/Configuration.cs` lines 45 to 50 and `Game.cs` line 767 for the user-data root | Generals main menu and user-data naming are retained. The user-data root override replaces the operating-system locations Justified exception: the main menu comes from the definition (the engine host's is a no-op), and definitions can declare their own user-data folder name; the Generals menu and naming belong to the Generals definition. | Menus, launcher, user data | Unexecuted | project identity | #1299 |
| `src/Panopticon.Simulation/Data/Map/UserMapCache.cs`, `BuildMapCache` lines 136 to 175 (Waypoint objects named `InitialCameraPosition` and `Player_1_Start` through `Player_8_Start`) and the cache writer lines 277 to 294 |  Reads the initial camera and eight player starts by Generals waypoint name. Writes `InitialCameraPosition` always and each `Player_N_Start` only when it is non-zero. Justified exception: `InitialCameraPosition` and `Player_N_Start` are engine map conventions that independent maps also use. They are not an installation lookup or Generals content selection. | Map cache | Unexecuted | accidental assumption | #1301 |
| `src/Panopticon.Geospatial.Preview/GeneratedMapPackageConverter.cs`, `GeneratedMapSkirmishConfiguration` (line 2142) and road and bridge rule checks |  Stock template names in generated skirmish configuration and road and bridge checks. Resolved: the type and member names are Generals-explicit with XML docs, the accepted faction names come from `GeneralsMapDefaults`, and the output is unchanged. | Geospatial preview and package | Unexecuted | accidental assumption | #1301 |
| `src/Panopticon.Tools.GeoImport/GeoImportCli.cs` line 42 and `src/Panopticon.Tools.WorldBuilder.GeospatialImport/WorldBuilderGeospatialImportTextureMaps.cs` line 19 |  Default texture JSON names `GrassType1`, `DirtMediumType1`, `RockType1`, `SandType1`. Resolved: `GeneralsMapDefaults.DefaultGeospatialTextureMapJson` is the single constant shared by GeoImport and WorldBuilder. The JSON bytes are unchanged. | GeoImport and WorldBuilder import | Unexecuted | accidental assumption | #1301 |
| `src/Panopticon.Simulation/Content/Importing/MapSources/ResolvedMapContent.cs`, independent-map construction with the fallback `rulesHost.Definition?.Game ?? SageGame.CncGenerals` | An independent map with a path-only rules host took `SageGame.CncGenerals` as its dialect. Resolved: commit 559cd1708. Such a map now fails before construction with an `ArgumentException` naming the rules host and the map, and the fallback is removed. Test: `ResolvedMapContentTests.IndependentMapRejectsPathOnlyRulesHost`. | Map load | Unexecuted (unit test) | accidental assumption | #1300 |

### 2.5 Tool entry points and explicit scenarios

| File and symbol | Behavior | Consumer | Reproduction | Classification | Owner |
|---|---|---|---|---|---|
| `src/Panopticon.Tools.H5Migrate/H5MigrateCli.cs` lines 145 and 331, `src/Panopticon.Tools.H5Migrate/GeneralsIniLoader.cs` lines 43 and 57 | `convert-ini` and `unit validate` parse Generals INI through `GeneralsUnitAdapter(staging, SageGame.CncGenerals)`. This is a format check by design Justified exception: the commands convert and validate Generals INI, so the dialect is the input format. | H5Migrate | Unexecuted | legitimate format or version check | #1299 |
| `src/Panopticon.Tools.H5Migrate/H5MigrateCli.cs`, `convert-map` (`RunConvertMap` at line 189) | Takes an absolute legacy `.map` path with `--input` and a package directory with `--out`. Reads no install path Justified exception: reads no install; verified by running it with no install reachable. | H5Migrate | Unexecuted | legitimate format or version check | #1299 |
| `src/Panopticon.Tools.H5Migrate/H5MigrateCli.cs`, `RunConvertIni` line 300 (`InstallMissing` diagnostic at lines 303 to 305) | Resolves the Generals install from `GamePath`, then `InstallPath`, then the `CNC_GENERALS_PATH` environment variable. Fails when none resolves Justified exception: the command reads an INI data directory, which need not be a runnable install, so install discovery is not used; the order `GamePath`, `InstallPath`, `CNC_GENERALS_PATH` is in `SelectGamePath`, an invalid explicit path is an error, and a missing path names the fix. | H5Migrate `convert-ini` | Unexecuted | accidental assumption | #1299 |
| `src/Panopticon.Tools.TestHarness/GltfRuntimeProofScenario.cs`, `Run` line 79 (class at line 26), and `src/Panopticon.Tools.TestHarness/PbrMaterialProofScenario.cs` (class at line 21) | Both scenarios require a Generals install as the rendering host, and construct a full `Game` through it. M3 runs `GltfRuntimeProof` with synthetic content and no Generals resources, so the Generals host is not a content requirement Resolved: both run on the engine host and need no install (`ScenarioContentRequirements.RunsOnEngineHost`). | TestHarness | M2 (NullReferenceException at `GltfRuntimeProofScenario.Run` line 79 with empty INI files); M3 (exit 0 with synthetic content). `PbrMaterialProof` Unexecuted | accidental assumption | #1299 |
| `src/Panopticon.Tools.TestHarness/ExternalModels/ExternalModelHost.cs` (class at line 26) and foreign-model proofs | Hosts external models inside a Generals host Resolved: hosts on the engine host; no installation is involved. | TestHarness | Unexecuted | accidental assumption | #1299 |
| `src/Panopticon.Tools.TestHarness/Program.cs`, `RunAndAssertCommand` (lines 303 to 341) | Constructs `GeneralsInstallationService` directly (line 313), calls `SetPath` when `--game-path` is given (line 316), and reports `Could not locate a Generals installation.` (line 321) when `TryGetInstallation` fails. Does not use the shared TestHarness installation resolver Resolved: shared resolver with `--game-path`; no environment change. The command requires Generals. | TestHarness `--scenario` run-and-assert command | Unexecuted (source-only). M1 uses the built-in scenario path and does not exercise this command | accidental assumption | #1299 |
| `EngagementCapture`, `ScenarioCapture` (profiles `capture-*.json`), `PhysicsStack`, `MassBattle*`, `RoutingChoke` (default map Alpine Assault), and validation ground (default map Dark Mountain), documented in `src/Panopticon.Tools.TestHarness/AGENTS.md` | Named stock scenarios that declare stock units, maps, and profiles by design Justified exception: stock scenarios name stock units and maps by design; the requirement is declared in `ScenarioContentRequirements`. | TestHarness | Unexecuted | explicit scenario requirement | #1299 |
| `src/Panopticon.Tools.ReplaySketch.Core/Model/Capture/CaptureProfile.cs` (line 16), `src/Panopticon.Tools.ReplaySketch.Core/Services/RegressionScenarioFactory.cs` (line 13), `src/Panopticon.Tools.ReplaySketch.Core/Model/NeuralEvolutionConfig.cs`, and the stock constants in `SimulationBenchmarkScenario.cs` | Stock capture, regression, neural evolution, and benchmark constants. Each is a named stock scenario, and generic runners do not require them Justified exception: the stock regression, neural evolution and benchmark constants name stock content by design; the requirement is declared in `StockContentRequirements` and `BenchmarkInstallationResolver.RequiredGame`. `CaptureProfile` holds no game field; the capture runner takes an installation from its caller. | ReplaySketch, benchmarks | Unexecuted | explicit scenario requirement | #1299 |
| `src/Panopticon.Tools.ReplaySketch.Core/Services/ScenarioPreviewService.cs` line 98 (`WorldStateArtifactReader` with `SageGame.CncGenerals`); `src/Panopticon.Tools.ReplaySketch.Core/Services/ResultsExportService.cs`, `ExportAsync` line 59 (`RunBundleTimeline` with `SageGame.CncGenerals`); `src/Panopticon.Tools.ReplaySketch.Core/ViewModels/ResultsViewModel.cs`, `LoadAsync` line 324 (`RunBundleTimeline` with `Panopticon.SageGame.CncGenerals`); `src/Panopticon.Benchmarks.Simulation/A5ThroughputBenchmark.cs`, `Run` lines 55 and 73 (`WorldStateArtifactReader` with `SageGame.CncGenerals`) and the `WorldStateArtifactWriter` with `SageGame.CncGenerals` at line 167 | Run preview, result playback and export, and throughput artifact IO hardcode `SageGame.CncGenerals` instead of taking the game identity from the run bundle or its manifest metadata Justified exception: neither the run manifest nor the state artifact records the title, and adding it would change a persisted format; the three readers use the one rule `RunBundle.LegacyStateDialect`. `A5ThroughputBenchmark` writes and reads its own synthetic artifact with its declared `StockDialect` and needs no install. | ReplaySketch preview and results views, `ResultsExportService`, benchmark reporting | Unexecuted | accidental assumption | #1299 |

### 2.6 Tests and regression

| File and symbol | Behavior | Consumer | Reproduction | Classification | Owner |
|---|---|---|---|---|---|
| `test/Panopticon.Simulation.Tests/GameTestDiscoverer.cs` (class at line 11), static install discovery | Omits GameFact cases when no install is present. Resolved: commit 1d1820323. GameFact cases are always discovered; a missing install is a Skip on the attribute that names each requested game, its environment variable, and its probe inputs. Other attributes routed through this discoverer are reported as skips instead of omitted. | Test discovery | Unexecuted | accidental assumption | #1300 |
| `test/Panopticon.Simulation.Tests/Data/InstalledFilesTestData.cs`, `GetInstallation` lines 14 to 17 and `.First()` | Unguarded `.First()` throws when no install is found. Resolved: commit 1d1820323. Zero installs throws `InvalidOperationException` naming the missing input; more than one install throws, naming each path and the variable to set. The `.First()` selection is removed. | `GameFixture` and `ConvertedMapLoadTests` | A1 (InvalidOperationException, `InstalledFilesTestData.cs` line 17) | accidental assumption | #1300 |
| `test/Panopticon.Simulation.Tests/Tools/GeoImport/GeneratedPackageInstalledLoadTests.cs`, `test/Panopticon.Simulation.Tests/Tools/GeoImport/GeneratedMapPreviewTests.cs`, `test/Panopticon.Simulation.Tests/Tools/GeoImport/GeneratedPackageSkirmishLoadTests.cs` | Synthetic sources with a Generals host. Justified exception: the GameFact tests in the three files boot a real Generals `Game` (`InstalledFilesTestData.GetInstallation(SageGame.CncGenerals)`) and assert Generals-only values: the `UnitConversionPolicy.GeneralsFeetToMeters` scale, the `FactionAmerica` and `FactionGLA` sides, and Generals terrain texture names from the GeoImport fixture. The engine host provides none of these, so moving the tests would change what they test. | Geospatial tests | Unexecuted | accidental assumption | #1300 |
| `test/Panopticon.Tools.ReplaySketch.Tests/UnitContentImportIntegrationTests.cs` and `src/Panopticon.Tools.ReplaySketch.Core/Profiles/capture-mixed-source-ee2.json` | Covers only a Generals map with the EE2 maceman and requires both installs. Justified exception: the profile is an explicit stock scenario that declares its Generals map and EE2 unit. Cell c-ee2 in `ContentSourceMatrixInstalledTests` covers the same pairing as an operator cell. | Mixed-source import | Unexecuted | explicit scenario requirement | #1300 |
| `test/Panopticon.Simulation.Tests/Content/Importing/Units/Ee2UnitAdapterTests.cs`, `MaterializesAndPublishesIntoEe2Collections` and the fixture at lines 85 to 112 | Constructs `AssetStore` and `UnitConversionPolicy` with `SageGame.CncGenerals` (lines 185 and 188). The EE2 source itself is synthetic. Resolved: the fixture takes its host dialect from `PanopticonEngineDefinition.Instance.Game` at both former sites. That value is `SageGame.CncGenerals`, so behavior is unchanged. | Unit adapter tests | Unexecuted | accidental assumption | #1300 |
| `test/Panopticon.Simulation.Tests/Data/Nif/NifTestDataBuilder.cs`, `NifTestDataBuilder` class (lines 7 to 86) | Generates synthetic NIF 10.1.0.0 and 10.0.1.0 byte streams in code, with no game bytes. Justified exception: format coverage. The builder produces the two versions the reader must accept; the version is the input under test. | NIF format tests | Unexecuted | legitimate format or version check | #1300 |
| `test/Panopticon.Simulation.Tests/Content/Importing/Units/H7SyntheticIniRoster.cs`, `WriteTo` lines 172 to 182 and the roster constants (lines 17 to 51) | Writes a synthetic Generals-format INI tree (`Data/INI/Default/Object.ini`, `Armor.ini`, `Locomotor.ini`, `Weapon.ini`, `Upgrade.ini`, `Object/Synthetic.ini`) with names such as `SyntheticInfantry`, `SyntheticVehicle`, and `SyntheticRifle`. Contains no stock roster. Justified exception: format coverage. The roster checks the Generals INI dialect parser and round trip on synthetic names; it is not a stock load. | Generals-format package and roundtrip tests | Unexecuted | legitimate format or version check | #1300 |
| `test/Panopticon.Simulation.Tests/Tools/GeoImport/Card24ProofFixture.cs` (class at line 26, texture constants lines 74 and 76) and `Card24ProofFixtureTests.cs` | Generates a synthetic BCL-only float32 GeoTIFF and KML package in a temp root. Texture bindings are the Generals `GrassType1` and `AsphaltType1` block names, which are verified against the installed catalog when an installation is discoverable. Justified exception: `GrassType1` and `AsphaltType1` are Generals Terrain.ini block names in the preview texture map JSON, and `GeneratedMapPreviewTests` uses this fixture on a Generals host. Portable tests resolve the names through `KnownNameCatalog`. Only `Card24ProofFixtureTests.FixtureTextureBindings_ExistInRealInstallCatalog` (a GameFact) checks them against the installed catalog, and it is skipped when no install is present. Replacing the names needs engine-host terrain textures and changes the fixture's texture set, so the row is not small. | Geospatial package tests | Unexecuted | accidental assumption | #1300 |

## 3. Fixture selection for #1300

Portable fixtures are committed or generated in code. Operator-owned inputs are installs and proprietary data that must not enter git. Only environment variable names and existing virtual content names are recorded here. Cell results and unverified items are in the [A6 regression matrix](a6-regression-matrix.md).

### 3.1 Existing fixtures

| Fixture | Purpose | Portability and status | Matrix cells |
|---|---|---|---|
| Committed glTF directory: `static-triangle.glb`, `pbr-materials.gltf` with `.bin` and images, `rigid-scene.gltf` with `.bin`, `animated-skin.glb` | Import and runtime proof of glTF, PBR, rigid, and skin paths | Portable. M3 and M3 repeat ran `GltfRuntimeProof` over these files with zero-byte INI placeholders and no Generals content. Visual correctness not reviewed | Cells a and e (portable); cell c-gltf (operator, Generals map) |
| `Ee2UnitAdapterTests` synthetic EE2 source: in-memory `human.ddf` and `heavy_infantry1.ddf`, combat and unit CSV tables, one-byte `nifcache` placeholders for `lhi1_maceman_we` and `lhi1_maceman_am`, and one-byte `.kf` placeholders for four maceman clips. Uses `Ee2ImportPolicy` epoch 1, region `we`, and the `AcceptAllVisuals` installer | Proves adapter, materialization, and publication into the EE2 collections. Does not prove visual import or scene loading | Portable. Its `AssetStore` and `UnitConversionPolicy` take the engine host's declared dialect, `PanopticonEngineDefinition.Instance.Game`. Not exit evidence for a scene | None. Adapter level only; the scene path is cell c-ee2 |
| `NifTestDataBuilder` generated NIF 10.x byte streams | Format-level NIF reading | Portable. No game bytes. It is not a visual corpus, and no complete foreign-unit scene fixture is assembled from it | Independent glTF or NIF format path (format only) |
| `H7SyntheticIniRoster` synthetic Generals-format INI tree with synthetic names | Generals-format unit package and roundtrip coverage | Portable. Uses synthetic names only, with no stock roster. Its role is format coverage, not a Generals stock scene | Generals+Generals format coverage (not a stock load) |
| `Card24ProofFixture` BCL-only float32 GeoTIFF, KML extent, and vector package in a temp root | Geospatial package pipeline | Portable generation. Uses the Generals `GrassType1` and `AsphaltType1` names, so not yet independent exit evidence | None. Justified exception (Section 2.6, row 277) |
| Map package V1 and V2 baseline manifests | Format compatibility only | Portable. Not exit evidence | Format compatibility only |

`fixture-portable-tests.log` records 186 passed, 0 failed, and 0 skipped for the focused glTF, `Ee2UnitAdapterTests`, `H7UnitRoundTripRegressionTests`, and portable `GeneratedPackageSkirmishLoadTests` reload runs, with real installs masked and env unset; this is fixture-level evidence only, not an exit-matrix result.

### 3.2 Proposed portable promotion

Committed as the test-only fixture `SyntheticFlatMap` (`test/Panopticon.Simulation.Tests/Data/IndependentMaps/SyntheticFlatMap.cs`), registered through its own environment variable. It backs portable cells a, e, f, g, and h, and operator cell d. It is based on the MapProbe run recorded in #1296. It is not a stock map.

### 3.3 Operator-owned inputs

| Input | Source | Matrix cells |
|---|---|---|
| Generals install at `CNC_GENERALS_PATH`, with Alpine Assault and `AmericaInfantryRanger` | Operator | Cells b, c-gltf, c-ee2, d, and h |
| EE2 install at `EMPIRE_EARTH_II_PATH`, with `HeavyInfantry1` epoch 1, region `we`, and `capture-mixed-source-ee2.json` | Operator | Cell c-ee2. The existing mixed profile is a separate case (Section 2.6, row 273) |
| Zero Hour install at `CNC_GENERALS_ZH_PATH` with its Generals base | Operator | Cell h (operator and portable) |
| Independent map with Generals unit | Operator | Cell d, on the independent map from Section 3.2 |

Cells e and g cover registration order and collisions. Cells f and h cover missing companions. Cell b is the Generals+Generals stock load. Cell a is the independent glTF case, on portable fixtures.

At baseline, no exit-matrix case passed. Current cell results are in the [A6 regression matrix](a6-regression-matrix.md).

## 4. Overlaps

| Ticket or track | Overlap |
|---|---|
| #633 Generals reference adapter | Owns `GeneralsUnitAdapter` behavior. Relates to the unit defaults in Section 2.3 |
| #634 behavior parity | Relates to the stock-name and default groups in Sections 2.4 and 2.5 |
| #639 staged Generals registration | Relates to `StagedPackReader` defaults and the `UnitContentPublisher` special case |
| Track C model import ([`../track-c-external-assets.md`](../track-c-external-assets.md)) | Relates to `ExternalFormatFactory`, `ExternalAssetSourceMount`, and the model rows |
| Track H packages ([`../track-h-storage-formats.md`](../track-h-storage-formats.md)) | Relates to map package readers and package manifest defaults |
| H2a unit content import ([`../deep-dives/h2a-unit-content-import.md`](../deep-dives/h2a-unit-content-import.md)) | Relates to `GeneralsUnitImport`, `SourceContentCollections`, and the publisher |
| #1295, #1297, #1298, #1299, #1300, #1301 | Every row in Section 2 has one primary owner. Cross-ticket dependencies appear in Section 5 |

OpenProject searches for missing INI null handling, `SkirmishScripts.scb`, `PartitionCellSize`, and independent-map work found coverage in the existing A6 tickets. No new tickets were created, and no OpenProject entries were changed by this document.

## 5. Recommendations (seams, non-normative)

The points below are recommendations only. They are not design decisions.

### 5.1 #1298 startup and provider selection

Existing points: `IGameDefinition` and `GameDefinition`, `InstallationLocators`, `GameInstallation`, `IMapReader`, `MapReaderFactory`, `MapSourceKind`, `ExternalFormatFactory`.

Smallest change point: one startup selection service used by the Launcher and ScenarioBuilder that resolves map and model providers separately. This replaces adding more `First` and `FirstOrDefault` call sites.

Main risk: `Game` still drives global SageGame and content behavior, and Zero Hour base mounting must stay explicit.

### 5.2 #1297 unit and model content

Existing points: `IUnitSourceAdapter`, `SourceContentCollections`, `UnitContentPublisher`, `VisualAssetRequest`, `ImportedVisualInstaller`, `ExternalAssetSourceMount`.

Smallest change: make `StagedPackReader` and `ContentManager.LoadUnitPack` derive and propagate manifest source identity and a source-specific registry and installer, instead of Generals defaults.

Keep `GeneralsUnitAdapter` and `RetainedIniRebuilder` format-specific.

Main risks: compatibility for source-less old manifests, collision and order behavior, and visual runtime-name stability.

### 5.3 #1301 map load and scene

Existing points: `IMapReader`, `ValidatedMapInterchange` and `RuntimeBridge`, `MapFile.FromInterchange`, and the `Game.LoadMap` composition root.

Actual outcome (OP #1301): `Game.UseContentResolution` binds a `ContentResolution` to the session before the first map load. `ResolvedMapContent` resolves map references once at the `Game.LoadMap` boundary, before `SidesListUtility` and `Scene3D`. Independent references are strict and fail with path-addressed diagnostics. Source-specific map defaults come from `GeneralsMapDefaults`, and the texture and faction arguments of `MapFile.CreateFromHeights` are required. Justified exceptions: format-only readers, the Zero Hour extra partition cell, and the engine-owned `InitialCameraPosition` and `Player_N_Start` conventions. The global `AssetStore` lifetime is not redesigned.

Main risk: GameData and other global `AssetStore` singletons are consumed beyond construction, so lifetime and subsequent ticks need explicit ownership.

### 5.4 #1299 tool entry points

Existing points: `ScenarioBuilder.ResolveInstallation`, `GeneralsInstallationService`, `BenchmarkInstallationResolver`, and `WorldBuilderPreferences`.

Smallest change: adapt entry points to the #1298 selection service and keep named stock scenarios explicit.

Main risks: process-wide `CNC_GENERALS_PATH` mutation, cached installations and preferences, and existing command-line compatibility.

## 6. Identity wording review (#1295)

Searches ran with `git grep` at `2a21f3a55`, the base of the review. `<terms>` is `generals|original game|SAGE game|C&C|Command (&|and) Conquer|retail|stock`. Hits are matching lines and files; most are correct uses.

```sh
# a, source comments, source strings, documentation
git grep -n -i -E '^\s*//.*(<terms>)' 2a21f3a55 -- 'src/*.cs'
git grep -n -i -E '"[^"]*(<terms>|the game|game files|game install|CNC_GENERALS_PATH)[^"]*"' 2a21f3a55 -- 'src/*.cs'
git grep -n -i -E 'generals|SAGE|game files|game install|real game' 2a21f3a55 -- README.md 'docs/*.md' '*AGENTS.md' .github .vscode
# b
git grep -n -E 'SupportedGeneralsIniDialect|GeneralsIniLoader|GeneralsFeetToMeters|SageGame\.CncGenerals\b|ContentSource\.Generals' 2a21f3a55 -- 'src/*.cs'
# c
git grep -n -E 'GeneralsMapDefaults|DefaultSkirmishFactionTemplateNames|Generals Ranger|AIRNGR' 2a21f3a55 -- 'src/*.cs'
# d
git grep -n -i -E 'OpenSAGE|Electronic Arts' 2a21f3a55
# e
git grep -n -E 'CNC_GENERALS(_ZH)?_PATH|cnc_generals|GamePath_Generals|"generals(_zh)?"' 2a21f3a55 -- src test scripts
# f
git grep -n -i -E 'generals|original game|SAGE game' 2a21f3a55 -- docs/roadmap
```

| Category | Hits (lines / files) | Changed | Kept example |
|---|---|---|---|
| a. Engine or generic content described as Generals: comments | 294 / 162 | 7 comments | `SimulationBenchmarkCommandLine.cs`: "Scenarios require an installed Generals title." (true requirement) |
| a. Same: source strings | 167 / 66 | none found | `GeneralsInstallationService`: resolves only Generals, name kept |
| a. Same: documentation | 110 / 14 | README, developer guide, five guidance and requirements files, release text, editor launch labels | `docs/maps.md`: "Generals Maps" lists Generals maps |
| b. Format, dialect, importer, INI, W3D terms | 229 / 110 | none | `UnitPackageFormat.SupportedGeneralsIniDialect` |
| c. Game-specific diagnostics and scenarios | 51 / 18 | none | `HarnessScenarioCatalog`: "Generals Ranger model missing" |
| d. History, licenses, attribution, notices | 25 / 9 | none | `README.md` OpenSAGE origin line; license files untouched |
| e. Persisted ids, keys, option names, environment variables, serialized values | 397 / 100 | none | preference key `cnc_generals_path` |
| f. Historical roadmap, investigation and proof records | 485 / 85 | none, apart from the row 2.1 outcome and this section | this document's title |

Wrong or incomplete defaults corrected in the same review: Launcher `--game`, `--gamepath` and `--basegamepath` help; `TestHarnessConfig.MaxCameraZoomMultiplier`; `CameraControlScheme` default; `Sav2Json` game argument; `h5migrate validate` `--game-path`; the soldier cost probe's Generals requirement. Messages corrected: the content resolution "required for" wording and the repeated `CNC_GENERALS_PATH` instruction in WorldBuilder.

No symbol was renamed. `GeneralsFeetToMeters` also scales non-Generals titles, but it is a public constant with many call sites.
