# Maintaining the roadmap: planning-agent protocol

> Part of the [Large-Scale Simulation Roadmap](../README.md). The procedure for
> agents (or humans) who iterate on the plan itself: adding/changing/reordering phases, recording
> decisions, introducing seams, writing deep dives. The roadmap is a set of parallel documents that
> must move together; this protocol says exactly what to propagate after every plan change so they
> never drift.
>
> Audience: agent (planning agent): this doc is a workflow protocol for agents modifying the
> roadmap. Human readers: see the [document map](../README.md#document-map) for what to read instead.

---

## The parallel documents (and their source-of-truth role)

Each artifact owns one view. A plan change usually touches several. Know which owns what:

| Document | Owns (source of truth for) |
|---|---|
| [`track-*.md`](../README.md#document-map) (P, A-H, W, M, N, R, X) | Phase definitions, goals, Milestone (definition-of-done), Status, dependencies, per-phase notes. |
| [`deep-dives/x1-imported-unit-hit-feedback.md`](../deep-dives/x1-imported-unit-hit-feedback.md) | X1 presentation policy boundary and target-hit evidence. |
| [`open-questions.md`](../open-questions.md) | The decision log (every item a settled Decision + rationale). |
| [`seams.md`](../seams.md) | The seam registry (structural + A4 experiment seams). |
| [`deep-dives/`](../deep-dives/) | Per-phase detailed designs. |
| [`deep-dives/h2a-unit-content-import.md`](../deep-dives/h2a-unit-content-import.md) | H2a unit-content import scope, design gate, and card sequence before M2. |
| [`deep-dives/h2b-metric-core.md`](../deep-dives/h2b-metric-core.md) | H2b metric conversion contract, design gate, and card sequence after H2a. |
| [`plans/macos-battle-artifacts.md`](../plans/macos-battle-artifacts.md) | G6/P6 corrective evidence, particle boundary diagrams, jet lifecycle design gate, and follow-up card dependencies. |
| [`plans/known-test-failures.md`](../plans/known-test-failures.md) | Recurring test-failure inventory, remediation sequence, and closeout gates. |
| [`plans/m5-closeout.md`](../plans/m5-closeout.md) | Track M closeout order of operations: staging of remaining phases, measurement-driven B2/B3 decision, and M5 acceptance. |
| [`plans/a6-regression-matrix.md`](../plans/a6-regression-matrix.md) | A6 exit matrix: cell definitions, test names, recorded operator results, and unverified items. Outcomes per inventory row stay in the inventory. |
| [`plans/a6-generals-dependency-inventory.md`](../plans/a6-generals-dependency-inventory.md) | A6 independent model and map sources (OpenProject #1294, inventory #1296): source of truth for the Generals-only model and map dependency inventory and the independent source-selection scope. Phase definition stays in the track doc. |
| [`current-state.md`](current-state.md) | Snapshot of the code the roadmap assumes. |
| [`agent/`](./) | Card-to-ticket mapping + the execution-agent workflow. Ticket status and completion records live in OpenProject. |
| [`README.md`](../README.md) | Index: doc map, deep-dive table, at-a-glance, guiding principles. |
| Copilot memories | Durable decisions/conventions (via `store_memory`, repository scope). |
| Session `plan.md` | The orchestrator's working notes: session-local, not in the repo. |

---

## Propagation matrix: what to update for each kind of change

Find your change type; update every box listed. Then run the [validation](#validation-every-time).

| You changed… | Must also update |
|---|---|
| Add a phase / sub-phase | track doc milestone, dependencies and notes · README at-a-glance · OpenProject phase and parent |
| Rename / renumber a phase | every doc above plus every inbound link/anchor; search the whole `docs/roadmap/` tree for the old id · mapping rows in `agent/legacy-card-mapping.md` and the OpenProject tickets referencing it · SQL todo ids (if the orchestrator tracks them) |
| Remove a phase | update the track doc, README, affected dependencies and OpenProject hierarchy |
| Change a dependency / ordering | track doc "Depends on" · OpenProject prerequisite relations |
| Change a phase's Status | reconcile the track doc phase status with OpenProject |
| Ticket status change or completion | OpenProject: `op_update_work_package` for status, `op_add_work_package_comment` for the completion record. Do not mirror status into mapping rows. |
| Card file created on a branch, once that branch merges | Reconcile per [ticket workflow](README.md#ticket-workflow): look up the ID, create the ticket if absent, and replace the card file with a row in [the legacy card mapping](legacy-card-mapping.md). |
| Make a decision (resolve an open question) | open-questions.md (write as Decision + rationale) · thread into the affected phase/deep dive · `store_memory` (repository scope) · README guiding principle if it's a principle |
| Introduce / change a seam | seams.md registry · the A4 notes in track-a · any deep dive that uses it |
| Write a deep dive | add `deep-dives/<name>.md` · link from the phase row · add an `Architecture Diagrams` placeholder section · update the phase's Phase resources row in the track doc · README Deep dives table |
| Phase ready for cheap agents | Architecture diagrams (class + sequence) complete in the phase's deep-dive `Architecture Diagrams` section: placeholder stubs must be replaced with diagrams grounded in the actual types and flows before the first source-edit ticket is made startable · a read-only audit/design ticket may be made startable when its deliverable supplies the evidence or diagrams needed to open that gate · update the Phase resources row in the track doc (remove `†`) · add implementation plan entry to `implementation/README.md` with diagram link · decompose into OpenProject tickets, one row each in [the legacy card mapping](legacy-card-mapping.md) ([ticket workflow](README.md#ticket-workflow)) · keep ticket status ↔ phase Status |
| Code drifts from assumptions | refresh current-state.md (it underpins every phase) |
| Add/rename/remove any doc | README doc map + (if a deep dive) the Deep dives table · this file's parallel-documents table |

---

## Procedure (run after every plan change)

1. Edit the owning doc(s) for your change (see the matrix).
2. Propagate to every other box the matrix lists. Do not stop at the first doc.
3. Decisions → memory. If you settled a question or set a convention, call `store_memory`
   (repository scope) and ensure `open-questions.md` shows it as a Decision.
4. Verify affected parent and prerequisite relations in OpenProject.
5. Check links. New/renamed files or anchors → verify every reference resolves.
6. Consistency sweep. Confirm the [invariants](#consistency-invariants) hold.
7. Update the session `plan.md` (if you're an orchestrator with one). But never rely on it as
   shared truth; it isn't in the repo.
8. Record the outcome of each touched ticket as an OpenProject comment and update its status, per the [ticket workflow](README.md#ticket-workflow).

---

## Consistency invariants (must always hold)

- Phase definitions and dependencies agree across track documents, the README overview and
  OpenProject. Check the roadmap page for the resulting hierarchy.
- open-questions.md has no un-resolved items unless genuinely open; resolved items are
  Decisions and are threaded into their phase.
- Every deep dive is linked from its phase row and the README Deep dives table.
- OpenProject tickets carry verifiable acceptance criteria and agree with the phase status.
- Every deep-dive for a phase that is `In progress` or `Done` has a populated `Architecture
  Diagrams` section: at minimum a class diagram showing the key types the phase introduces and
  a sequence diagram showing the primary run-time flow. Placeholder stubs are only acceptable for
  phases still `Not started`.
- No broken internal links or anchors anywhere under `docs/roadmap/`.
- Every document under `docs/roadmap/` carries an `Audience:` line in its opening blockquote.
  Valid values: `human`, `agent`, `human + agent`. New docs must include this line; see the
  [audience guide](../README.md#audience-guide) for which value to assign.

---

## Validation (every time)

```sh
# Quick internal-link existence check for a doc you edited (adjust the file)
grep -oE '\]\(([a-zA-Z0-9_./#-]+)\)' README.md
```

This is documentation only. No `dotnet` build/test is required for plan changes (that's the
[execution agents'](README.md#standard-validation) job when they implement a card).

---

## Documentation style

Builds on the repository-wide documentation style in [`CONTRIBUTING.md`](../../../CONTRIBUTING.md).
Additional rules specific to `docs/roadmap/`:

- No markdown emphasis (no bold `**...**` or italic `*...*` / `_..._`) anywhere in roadmap docs.
- Use plain prose. Structure through headers, tables, lists, and `` `code spans` `` only.
- Fenced code blocks for shell commands and code examples are fine.
- Don't repeat the same rationale, background, or "why this matters" explanation across multiple
  roadmap docs (README, track docs, deep dives, task cards). State it once in the doc that owns the
  topic and link to it from the others.
- Applies to every file under `docs/roadmap/`, including `agent/` docs and the legacy card mapping.

---

## Why this matters

Keep phase definitions, decisions and OpenProject tickets consistent.
