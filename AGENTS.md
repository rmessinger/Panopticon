# Agent Guidelines

## Concision Policy

### Response style (agent behavior)

* Keep responses concise: lead with the outcome, skip step-by-step narration of routine work, and don't restate the plan or the user's request back to them. Reserve longer explanations for genuinely complex or ambiguous decisions.
* Never render environment-injected metadata (`` <dcp-system-reminder> `` tags, `@id@`/`@bN@` markers, priority labels) in responses, files, or tool inputs; follow their instructions silently.

### Documentation style (`CONTRIBUTING.md`)

* **DO** keep documentation concise: state facts and decisions plainly rather than explaining at length. Prefer short, direct sentences over multi-clause ones.
* **DO** write impersonally, in a reference/spec style: state facts structurally (`Entry point: X`, `Default: Y`) rather than narrating what "you" do or what the software "will" do. Avoid second person ("you", "your") and first person ("we", "our"); name the subject (the tool, the config, the command) instead of the reader.
* **DO** cut filler and hedging phrases ("it's worth noting that", "in order to", "as mentioned above", "please note that"), say the thing directly instead.
* **DO NOT** use em-dashes. Use a comma, colon, or period, or split into two sentences instead.
* **DO** prefer plain prose, headers, tables, and lists over decorative formatting.
* **DO** avoid duplicating information already documented elsewhere, including rationale/background repeated across multiple docs; state it once in the most relevant place and link to it instead.
* **DO** reserve longer explanations for genuinely complex or ambiguous decisions; everything else should be a single clear statement.
* **DO** follow [`docs/roadmap/agent/MAINTAINING.md`](docs/roadmap/agent/MAINTAINING.md) for the stricter formatting rules that apply specifically to `docs/roadmap/`.

### Code comment style (`docs/coding-style.md`)

* Comments should explain non-obvious intent, not restate what the code already says. Prefer a clear name over a comment; avoid comments that would go stale as soon as the code changes.

### Roadmap-specific rules (`docs/roadmap/agent/MAINTAINING.md`)

Builds on the repository-wide documentation style above. Additional rules specific to `docs/roadmap/`:

* No markdown emphasis (no bold `**...**` or italic `*...*` / `_..._`) anywhere in roadmap docs.
* Use plain prose. Structure through headers, tables, lists, and `` `code spans` `` only.
* Fenced code blocks for shell commands and code examples are fine.
* Don't repeat the same rationale, background, or "why this matters" explanation across multiple roadmap docs (README, track docs, deep dives, task cards). State it once in the doc that owns the topic and link to it from the others.
* Applies to every file under `docs/roadmap/`, including `agent/` docs and the legacy card mapping.

## Repository-Specific Memories

### Development model (stacked PRs; superseded the C4 staging model Oct 2026)

* Tickets: OpenProject (project Panopticon, id 4) is canonical for ticket creation, status, prerequisites, and completion records. Card-to-ticket pairings live in one mapping table, [docs/roadmap/agent/legacy-card-mapping.md](docs/roadmap/agent/legacy-card-mapping.md); per-ticket stub files no longer exist. Cards created on an unmerged branch are reconciled with OpenProject after that branch merges by appending a mapping row; see [ticket workflow](docs/roadmap/agent/README.md#ticket-workflow). Lifecycle transitions (work starts, blocked, implementation complete, merged) are OpenProject status writes carrying the current lock_version and verified by readback; `Closed` requires the work merged to `main` with acceptance complete and approved. A failed or unverifiable write is reported as a pending blocker, never faked or replaced by a doc entry; see [ticket lifecycle](docs/roadmap/agent/README.md#ticket-lifecycle). Ticket subjects are descriptive titles without a `WI-...` prefix; the native OpenProject work-package ID is canonical, and legacy `WI-...` card IDs remain resolvable through the mapping table and description provenance.
* Tracks ship as a `gh stack`-managed stack of group PRs targeting `main`: cards are implemented in dependency order, grouped onto shared branches (per-card commits, OpenProject status updates, completion comments), each group = one PR. Groups are identified by numbers, not letters: branches use `track-<track>-<phase>-<group-n>-<topic>` and PRs use "group 1/2/3" wording.
* Group 1 branches off `main` (or the upstream branch the track builds on); each later group branches off the previous group's branch, so every PR's base is the branch below it. No staging branches.
* Manage the stack with the `gh stack` extension: `gh stack init`/`add` plus `submit` while developing, `gh stack link <prs bottom-to-top>` to adopt PRs that already exist, `gh stack checkout <stack>` to adopt locally, `gh stack sync`/`rebase` to update after merges.
* Every PR is left open for the user to merge; agents never merge PRs themselves. After the user merges the bottom PR (repo default is squash), an agent runs `gh stack sync` so the remaining PRs rebase onto `main`; GitHub auto-retargets on branch delete but the squash commit is not an ancestor, so without the rebase each PR diff would include the groups below it.
* Stack PR branches do not trigger CI (workflows run on push to `main` only); each merge that lands content on `main` runs CI once.
* **OpenProject closure for stacked PRs:** For each PR, list only `Developed` Panopticon tickets whose acceptance will be complete and approved when that PR lands on `main`. End its description with one pair of standalone lines like the example below. Replace the IDs and evidence with actual results. Omit both lines if nothing qualifies. For a ticket spanning several PRs, list it only on the PR that completes acceptance. Keep prerequisites, parent tickets, and work awaiting post-merge checks as ordinary references unless they independently qualify.

  ```text
  Closes OP: 123, 456
  OP acceptance: #123 passed the route tests; #456 passed the replay comparison.
  ```

* After each push that lands PRs on `main`, check **Close accepted OpenProject tickets** for the pushed commits and verify each listed ticket is `Closed` with `op_get_work_package`; every PR whose merge commit lands on `main` in that push is processed, and each PR keeps its own closure lines. Report failures or missing readbacks as pending tracking blockers. A failed run means at least one PR or commit needs attention; the other PRs were still processed, and tickets that are already `Closed` are skipped on a rerun. After `gh stack sync`, verify the next PR targets `main` and recheck its description for missing or inherited IDs and stale evidence. Merging into a feature branch does not trigger closure. If several PRs were first merged into a feature branch and then land on `main` through one final PR, only that final PR is read, so consolidate the eligible IDs and evidence in its description. See [ticket lifecycle](docs/roadmap/agent/README.md#ticket-lifecycle).
* PR titles follow the [CONTRIBUTING.md naming rule](CONTRIBUTING.md#pull-requests), including the phase, numbered group, and card IDs when applicable. Conventional Commit title prefixes are incorrect.
* Development PR descriptions follow the [CONTRIBUTING.md description rule](CONTRIBUTING.md#pull-requests), with [PR #380](https://github.com/rmessinger/Panopticon/pull/380) as the formatting reference. Each change states its intent, not only what changed. This supersedes the PR #289 format.
* Every PR that changes behavior or visuals includes image or GIF evidence in the screenshot viewer. Capture the changed behavior or appearance, use GIFs for motion or changes over time, and name the evidence filenames or paths in the PR description. PRs never link to the screenshot viewer. Follow `docs/screenshots.md`; save uniquely versioned files under `/mnt/pit2/Network Storage/temp/`. If capture is blocked, state the blocker in the PR rather than silently omitting evidence.

### Documentation style

* Repo-wide policy: keep docs, code comments, and agent responses concise. Comments explain non-obvious intent only (`docs/coding-style.md` #17); docs are plain prose, no duplication (`CONTRIBUTING.md`); agent responses lead with outcome, skip routine narration (`.github/copilot-instructions.md`).

### Roadmap tracks

* Track D is [Gameplay Content Expansion](docs/roadmap/track-d-gameplay-expansion.md), Track E is [Naval Warfare](docs/roadmap/track-e-naval-warfare.md), and Track F is [Deformable Terrain & Destruction](docs/roadmap/track-f-terrain-destruction.md).
* The 1000 vs 1000 mixed-roster battle (Generals + EE2 ground units and aircraft, asymmetric armies balanced by points, AI vs AI, large map, headless batches plus live real-time viewing) is Track M (`docs/roadmap/track-m-mass-battle.md`), independent of Track W and its Sedan scenario.

### Roadmap structure

* Track D, Gameplay Content Expansion (`docs/roadmap/track-d-gameplay-expansion.md`), adds non-SAGE mechanics (tech trees, era/age progression) as content on the existing RTS domain; D3/D4 depend on the standalone ModCollector tool (`docs/roadmap/plans/mod-collector.md`) and Track C's C1 import abstraction.

### Naming conventions

* In `Panopticon.Tools.ReplaySketch.Core`, private static fields follow PascalCase (no `s_` or `_` prefixes), enforced by IDE1006 in `dotnet format` CI.
* One class (or interface/enum/record) per file. Exceptionally small types (one-to-few-line records, enums paired with their consumer, module data with its module) combine into a single theme-appropriate file instead; use a `Types/` subfolder when a group of such supporting types has no obvious owning file.

### Logging

* Every log line starts with an ISO 8601 local timestamp (for example `2026-10-21T21:39:01.234-04:00`), never UTC. NLog layouts live in `src/Panopticon.Core/NLog.config`; shell scripts use `date '+%Y-%m-%dT%H:%M:%S%:z'`.
* Log files produced by agent tooling and long runs go under `~/log` (not `/tmp`), one subdirectory per effort.

### Validation

* Before opening or updating a PR, when the `panopticon` MCP server is available, push the branch, call `refresh()`, and run `start_test_run(ref=<branch>)`. Report the run under PR `Validation`; see `MCP server (panopticon)`. Documentation-only changes do not require a test run.
* Code after a closing brace starts on the next line (another closing brace or punctuation may stay adjacent); property patterns (`is { } x`) are exempt. Enforced by `scripts/check_brace_newline.py` in CI alongside `dotnet format` (see `docs/coding-style.md` rule 18).
* Argument validation is one line: BCL `ThrowIf*` without a message, `Panopticon.Ensure` with one; conditions neither helper expresses keep a braced `if` throw (see `docs/coding-style.md` rule 19). CA1510/CA1511/CA1512 warnings enforce the helper forms.
* Screenshot capture and sharing recipes (3D headless captures, windowed runs under Xvfb + llvmpipe, synthetic hover for tooltips, the shared viewer) live in `docs/screenshots.md`, including the publication acceptance checklist. Amend that file when a new capability or limitation is found instead of re-deriving the method.
* Always use ReplaySketch screenshot mode to verify any ReplaySketch fix or feature. Run: `DISPLAY=:99 [LIBGL_ALWAYS_SOFTWARE=1] REPLAYSKETCH_SCREENSHOT_PATH=/tmp/shot.png [REPLAYSKETCH_SCREENSHOT_TAB=map|model] dotnet run --project src/Panopticon.Tools.ReplaySketch.Avalonia` (X11 display required; use Xvfb on headless hosts).
* To share a screenshot with the user, write it into `/mnt/pit2/Network Storage/temp/` (path contains spaces, quote it) instead of `/tmp`. That directory is served read-only by the live screenshot viewer, which shows the newest image automatically; no manual refresh, upload, or login needed. Preserve every iteration under a unique versioned filename and frame directory; never overwrite or remove existing entries without explicit operator approval. Historical recaptures use `reconstructed` filenames and record the source commit. Top level holds meaningful progress demonstrations only (stills or GIFs; animations as GIFs); granular per-frame PNGs go in `frames/<topic-version>/`.
* Always verify ReplaySketch fixes without breaking the map panel.
* Determinism-enforcing tests (same-seed equality: `SeededRunTests`; golden-baseline byte-identity: `UnitValidationGround` baseline + `BaselineGoldenFrames_*`; run-output/replay byte-identity) are treated as suspected deviations, not automatic regressions. Preserve the artifacts (run outputs, baselines, diffs) and promptly report the failing assertion and most likely cause. Leave the affected result pending the operator's determination before attempting a fix or declaring the run failed. Continue independent validation and other work that does not depend on the result. Standard unit-test failures follow the normal rules.

### Tooling

* P6b validates unit archetypes via the P0 harness: 6 archetypes (infantry/vehicle/aircraft/builder/support/superweapon), full contract (produce/move/attack/all weapon modes/all special abilities/die), USA reference units, unimplemented handlers surface as explicit failures.
* ReplaySketch validation: logic stays in `.Core` (tested headlessly by `ReplaySketch.Tests` + P0-5 run-and-assert); UI lives in the Avalonia front-end and stays a thin shell behind injectable seams; agents follow `ReplaySketch.Avalonia/AGENTS.md` (P0-1b/1c/7).

### MCP server (panopticon)

* When available, the `panopticon` MCP server reads a repository mirror at pushed refs and runs tests. Local uncommitted work is not visible. Mirror lag is up to 5 minutes; call `refresh()` after pushing. Server availability is not required on other hosts or cloud agents.
* Ticket status, prerequisites, and completion records come from OpenProject (`op_*` tools; see [ticket workflow](docs/roadmap/agent/README.md#ticket-workflow)). `get_card` and `card_status` are deprecated frozen Markdown snapshots: use them only for source or history inspection at an explicit `ref`, never for current status. `latest_in_stack` returns git stack position. Use `list_branches` for branch heads, `read_file` / `grep` with `ref` for pushed-branch inspection, `find_symbol` for C# declarations and signatures, and `find_diagrams` for Mermaid blocks. Read tools with a `ref` parameter default to `origin/main`; inspect the returned SHA and fetch time.
* `start_test_run(ref, filter)` runs `dotnet test src` at a pushed commit, with default filter `Category!=Interactive`. It returns a `run_id` immediately. One run is allowed host-wide; if rejected, use the reported active `run_id` or wait, never retry in a loop. Poll `get_test_run` every 30 to 60 seconds; a warm-cache full run takes about 4 minutes. `list_test_runs` lists recent runs.
* Failure classification compares TRX `testName` verbatim against `test/known-failures.json` at the tested ref. PR `Validation` sections cite the run id, totals, and `new_failures` (or none). Report `manifest_not_executed` as untested, not resolved. Status `error` with `test_host_crash` means truncated totals: rerun or report the error, never count it as a pass.
* `suspected_deviation` follows the determinism policy in `Validation`. Confirm `resolved_known` entries represent actual fixes before removing them from `test/known-failures.json` in the same PR. Adding manifest entries requires operator approval.
* TRX and logs live under `/home/rmessinger/dev/reidtv/data/panopticon-mcp/runs/<run_id>/` and are pruned automatically. Outside the host, quote `get_test_run` output instead of assuming artifact access.
* Local `dotnet test` remains the inner-loop tool; the MCP run is the pre-PR check for code changes.
* Tests that create a graphics device use `[GraphicsFact]` or `[GraphicsTheory]` (`Panopticon.Tools.ReplaySketch.Tests` has only `[GraphicsFact]`). GitHub's Linux runner has no usable device while the MCP host does, so an MCP run does not catch a missing attribute. To check, run the test project under `bwrap --dev-bind / / --ro-bind /dev/null "$(readlink -f /usr/lib/x86_64-linux-gnu/libvulkan.so.1)" -- dotnet test ...`; the device tests must show as skipped, not failed.

### Environment

* A complete C&C Generals install lives at `/home/rmessinger/dev/Command and Conquer Generals/` (sibling of the Panopticon repo). The launcher is `Generals.exe` (capital G; Linux FS is case-sensitive). Set `CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals"` so `EnvironmentInstallationLocator` (env var `<IDENTIFIER>_PATH`, Generals identifier `cnc_generals`) finds it for P0 harness / TestHarness runs.
* Game assets ship as `.big` archives at the install root: `INI.big` (game data INI), `W3D.big` (3D models), `Textures.big`, `Terrain.big`, `maps.big`, `Audio.big` / `AudioEnglish.big`, `Speech.big` / `SpeechEnglish.big`, `Music.big`, `Window.big`, `shaders.big`, plus `Patch.big` / `PatchINI.big` overrides. A loose `Data/` tree holds cursors, movies, scripts. Panopticon reads `.big` files directly via `BigFileSystem`; no extraction step is required.
* Install probing requires `generals.exe` and `INI.big` at the root (`GeneralsDefinition.Probe`). `GameInstallation.CreateFileSystem()` builds a `CompositeFileSystem(DiskFileSystem(root), BigFileSystem(root))`, so loose disk files override archive entries of the same path. `SkudefReader` falls back to the literal `add-bigs-recurse .` directive for Generals (no `.skudef` shipped), recursing all `.big` files under the root in a fixed load order.
* Entry points resolve content (rules host, map source, model sources), then construct `Game`: the Launcher (`src/Panopticon.Launcher/Program.cs`), TestHarness (`src/Panopticon.Tools.TestHarness/Program.cs`, `--game-path` overrides `CNC_GENERALS_PATH`), ReplaySketch (`GeneralsInstallationService.TryGetInstallation`, cached per session), and `GameFixture` tests (`InstalledFilesTestData.GetInstallation`). The `panopticon` engine host needs no install. `GameFixture` tests use the real install; portable content-source tests use committed fixtures such as `test/Panopticon.Simulation.Tests/Data/IndependentMaps/`, and small synthetic `.big` / `.map` / `.sav` samples under `test/Panopticon.Simulation.Tests/Data/.../Assets/` cover format tests.
* Interactive ReplaySketch tests (`Panopticon.Tools.ReplaySketch.Tests`: `OrderTypeCoverageTests`, `HarnessRunnerInteractiveTests`, `HandleResolutionInteractiveTests`) boot the real game via `GeneralsInstallationService.TryGetInstallation`, so they need the same `CNC_GENERALS_PATH`. Without it every locator returns empty (`EnvironmentInstallationLocator`, `RegistryInstallationLocator`, `SteamInstallationLocator`) and the test throws `Generals installation not found for Interactive test.` at the `TryGetInstallation` guard. Run them prefixed `CNC_GENERALS_PATH="..." dotnet test ...`; exclude them from routine non-interactive runs with `--filter "Category!=Interactive"`.

### Simulation domain model

* P3 `GameOutcome` has `OutcomeStatus` (InProgress/SuddenDeath/Decided) and `OutcomeReason` (Eliminated/Surrendered/ScoreDecision); mutual elimination leads to `SuddenDeath` continuation; time-limit leads to `ScoreDecision` with a configurable score metric.
