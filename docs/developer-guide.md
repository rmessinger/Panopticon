# Developer Guide

## Building the repository

Panopticon uses the standard .NET Core tooling. Install the tools and build normally (dotnet build).

Required: the .NET 10 SDK.

### Windows

Solution file: `src/Panopticon.sln`, openable directly in Visual Studio.

### Linux & MacOS

Build via the .NET Core CLI:

```shell
cd src
dotnet build
```

Also works on Windows as an alternative to Visual Studio.

#### Linux dependencies

- .NET 10 SDK
- `libc`
- `libsdl2`
- `libopenal`

##### .NET 10 SDK

Minimum SDK: 10.0.100 (see `global.json`). Install via the [official Linux installation guide](https://learn.microsoft.com/en-us/dotnet/core/install/linux), or a distro package if preferred: [Ubuntu](https://learn.microsoft.com/en-us/dotnet/core/install/linux-ubuntu-install?tabs=dotnet10&pivots=os-linux-ubuntu-2404), [Fedora](https://learn.microsoft.com/en-us/dotnet/core/install/linux-fedora?tabs=dotnet10).

##### `libc`

- APT based: `sudo apt install libc-dev`
- RPM based: `sudo dnf install glibc-devel`.

Some distros or package managers may install the file libdl.so.2 and not libdl.so. This can be remedied via a symlink ([source](https://github.com/mellinoe/veldrid/issues/143#issuecomment-446096640)):

- use `ldconfig -p | grep libdl` to dtermine the location of `libdl.so.2` (or similar)
- `sudo ln -s </path/to/libdl.so.2> </same/path/libdl.so>`

```shell
➜  ~ ldconfig -p | grep libdl
  libdl.so.2 (libc6,x86-64) => /lib/x86_64-linux-gnu/libdl.so.2
➜  ~ sudo ln -s /lib/x86_64-linux-gnu/libdl.so.2 libdl.so
➜  ~ ls -l /lib/x86_64-linux-gnu | grep libdl
-rw-r--r--  1 root root         8 Oct  7 01:13 libdl.a
lrwxrwxrwx  1 root root        32 Nov  6 00:12 libdl.so -> /lib/x86_64-linux-gnu/libdl.so.2
-rw-r--r--  1 root root     14480 Oct  7 01:13 libdl.so.2
➜  ~ 
```

##### `libsdl2`

- APT based: `sudo apt install libsdl2-dev`
- RPM based: `sudo dnf install sdl2-compat-devel`

##### `openal`

- APT based: `sudo apt install libopenal-dev`
- RPM based: `sudo apt install openal-soft-devel`

## Running without an installed game

The Panopticon engine host (provider id `panopticon`) needs no installed game and ships no game content. Commands run from the repository root and use the committed independent map in `test/Panopticon.Simulation.Tests/Data/IndependentMaps/PanopticonFlat`. Verified on Linux with a Vulkan GPU and no display server.

```shell
dotnet build src/Panopticon.sln
dotnet run --project src/Panopticon.Tools.TestHarness -- \
  --run-map test/Panopticon.Simulation.Tests/Data/IndependentMaps/PanopticonFlat/Package \
  --map-source a6flat=test/Panopticon.Simulation.Tests/Data/IndependentMaps/PanopticonFlat/Source \
  --frames 30 --capture frame.png --output result.json
```

Expected result:

- Exit code 0.
- `result.json` (also printed): `rulesHost` `panopticon`, `mapSource` `a6flat`, `modelSources` empty, `frames` 30, `finalFrame` 30, `objectCount` 1.
- `frame.png`: flat terrain with one road and one lake.
- `INI file not found, skipping` warnings are expected: the engine host has no game INI files.

The `GltfRuntimeProof` scenario renders the committed glTF fixtures on the same host: see the [TestHarness guide](../src/Panopticon.Tools.TestHarness/AGENTS.md#gltfruntimeproof-scenario).

## Running with installed games

Installation discovery order: explicit path, environment variable, then a single discovered install (Windows registry or Steam). An invalid or ambiguous installation is an error.

| Provider id | Content | `--game` value | Environment variable | Supplies |
|---|---|---|---|---|
| `panopticon` | Panopticon engine | none | none | rules |
| `generals` | C&C Generals | `CncGenerals` | `CNC_GENERALS_PATH` | models, maps, rules |
| `generals_zh` | C&C Generals Zero Hour (requires Generals) | `CncGeneralsZeroHour` | `CNC_GENERALS_ZH_PATH` | models, maps, rules |
| `bfme` | Battle for Middle-earth | `Bfme` | `BFME_PATH` | models, maps, rules |
| `bfme2` | Battle for Middle-earth II | `Bfme2` | `BFME2_PATH` | models, maps, rules |
| `bfme2_rotwk` | The Rise of the Witch-king (requires Battle for Middle-earth II) | `Bfme2Rotwk` | `BFME2_ROTWK_PATH` | models, maps, rules |
| `ee2` | Empire Earth II | none | `EMPIRE_EARTH_II_PATH` | models |

The Launcher lists the status of every provider with `--list-sources`.

| Feature | Needs |
|---|---|
| Launcher main menu and skirmish | An installed SAGE title |
| TestHarness `--run-map` on the engine host, `GltfRuntimeProof`, `PbrMaterialProof` | No installation |
| Other built-in TestHarness scenarios | Generals. Import proofs also need their source game (`EMPIRE_EARTH_II_PATH`, `SHOGUN2_PATH`, `RON_PATH`, `RISE_OF_LEGENDS_PATH`, `AOE3DE_PATH`) |
| ReplaySketch map preview, validation, export, and Play in Game | Generals. ReplaySketch starts without it, with these features off and a reason shown |
| WorldBuilder 3D viewport and terrain import | Generals. WorldBuilder starts without it, with these features off and a reason shown |
| Simulation benchmarks | Generals |
| `GeoImport` preview and package, `H5Migrate convert-ini` | Generals |
| `Sav2Json` | The title of the save file |
| Tests marked `[GameFact(SageGame.X)]` | Title X; skipped without it |

### Launcher

Entry point: `Panopticon.Launcher`. No default game. With exactly one installed title the Launcher starts it; with several it lists them and exits. `--game <value>` (for example `--game Bfme`) chooses a title. Without `--game` and content source options, `--gamepath` or a current directory holding a title selects that title first.

An independent map starts with `--map-source <id>=<directory> --map <map or package path>`. `--model-source <id>` mounts a model provider, `--list-sources` lists providers, and `--help` lists all options.

Skirmish maps of titles other than Generals and Zero Hour need `--players` with `faction:<name>` for every player.

### Limits

- The Launcher and `--run-map` publish no units from model sources. Foreign units on maps run only in tests and TestHarness scenarios.
- No importer for independent rules exists. The engine host uses the Generals INI dialect.
- The Launcher with an independent map has not been verified on a physical display.

### Developer Mode

Toggle: `F11` inside the launcher. Function: engine-internals display, for debugging.

## Units

Runtime distance unit: meters. Positions, lengths, bounds, and translations are meters; authored
rates are meters per second; per-logic-frame values are meters per logic frame (acceleration:
meters per logic frame squared). Angles, health, damage, costs, ratios, cells, and pixels are not
lengths and carry no conversion.

Source conversion applies once at each source boundary, with the inverse on legacy write:

| Boundary | Meters per source unit |
|---|---|
| Generals INI parse, map read/write, W3D/glTF/NIF import, replay and save read/write | 0.3048 (one foot; `UnitConversionPolicy.GeneralsFeetToMeters`) |
| BFME, BFME II, RotWK | 0.3048, provisional compatibility scale, not a measured calibration |
| EE2 unit import | similarity scale of the profile source distance: mixed profile 12 x 0.3048 = 3.6576 m; reference profiles 18.2505 x 0.3048 = 5.5627524 m |
| Generated map packages (geospatial import): the interchange, the package converter, and building metadata stay in game units; `RuntimeBridge` converts object positions and building meshes | 0.3048 (the Generals scale) |

Entry point: `UnitConversionPolicy` in
`src/Panopticon.Simulation/Content/Importing/Units/Materialization/UnitConversionPolicy.cs`,
declared per game by `SourceUnitPolicy` with no default fallthrough. Design and seam inventory:
[the H2b metric deep dive](roadmap/deep-dives/h2b-metric-core.md).
