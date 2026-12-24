# Agent Guide: incremental roadmap iteration

> A parallel, agent-focused companion to the [roadmap](../README.md). The roadmap states what
> to build and why; this guide states how a low-effort automated agent picks up a small, bounded
> slice and completes it safely without requiring a high-effort model to re-reason the whole design.
>
> Audience: agent-focused workflow. Human readers wanting a project overview should start with the
> [roadmap README](../README.md) and [track docs](../README.md#document-map).

---

## Why this exists

Roadmap phases (P, A, B, C) are large and design-heavy. Execution at that scale requires strong
reasoning. Most phases decompose into many small, mechanical, low-ambiguity steps: cataloging
code, replicating an existing pattern, adding a test, or applying a narrow refactor. Those steps do
not require a high-effort model when they are written down precisely. This guide decomposes them
into OpenProject tickets.

A good ticket is self-contained: a cheap agent can execute it by reading the ticket description and
the exact files it names, without roadmap-wide context.

---

## The iteration loop

Every agent working from this guide follows the same loop:

1. Pick a ticket. Take one OpenProject ticket from project Panopticon that is startable per the
   [ticket lifecycle](#ticket-lifecycle) and whose `follows` prerequisites have reached a completed
   status. Do one ticket at a time. If the ticket's description was written against types its
   prerequisites have not implemented yet, reconcile the description with the landed code before
   starting.
2. Read only what the ticket names. The ticket description lists the exact files / line ranges and
   the roadmap phase it serves. Read those. Do not go spelunking the whole codebase.
3. Make the change. Keep the diff small and surgical: scoped to the ticket's "Files likely to
   change". If the work turns out larger or more ambiguous than the ticket implies, stop and report
   (see step 6) rather than guessing.
4. Validate. Run the ticket's validation commands (and the [standard checks](#standard-validation)).
   The change is not done until they pass.
5. Update status in OpenProject. Set the ticket's status per the
   [ticket lifecycle](#ticket-lifecycle) with `op_update_work_package`, then verify the write by
   reading the ticket back. Roadmap docs are a temporary reference: update the matching phase row's
   Status in the [track doc](../README.md#tracks-at-a-glance) and the matching item(s) in the
   [implementation checklist](../implementation-checklist.md) as secondary bookkeeping; a doc entry
   never substitutes for the OpenProject write.
6. Record the result. Add an OpenProject completion comment with
   `op_add_work_package_comment` (see [Recording results](#recording-results)). This lets the next
   agent or a human continue without re-discovering the work.

> Golden rule: a ticket is a contract. If a ticket cannot be satisfied within its stated scope and
> guardrails, it is set to `On hold` with an explanation, rather than expanded to force completion.

---

## Picking work without the planning DB

The roadmap's SQL todo list lives in an orchestrator's session and is not in the repo, so agents
in fresh sessions can't see it. Rely only on OpenProject and repo artifacts:

- OpenProject project Panopticon (id 4): the source of truth for ticket status, prerequisites, and
  descriptions. Query with `op_list_work_packages` and `op_get_work_package`.
- [`legacy-card-mapping.md`](legacy-card-mapping.md): one row per ticket (canonical card ID,
  title, ticket URL). Rows carry no status.
- The Status column in each [track document](../README.md#document-map) (`Not started` /
  `In progress` / `Done`): a human-readable phase snapshot. Temporary reference only; runtime
  ticket state lives in OpenProject.

If no startable ticket matches a phase that needs advancement, a new ticket can be created (see
[Ticket workflow](#ticket-workflow) and the [template](task-card-template.md)) by decomposing that
phase into a small, high-leverage task.

---

## Ticket workflow

OpenProject is the canonical ticket system. Project: Panopticon (id 4),
https://projects.reid-corp.com/projects/panopticon. Work package URL:
`https://projects.reid-corp.com/work_packages/<id>`.

| Action | Tool |
|---|---|
| Find the ticket for a card ID (exact or alias match; legacy `WI-...` IDs resolve via description provenance and the mapping table, even after subject renames) | `op_find_card_work_package(card_id, project_id?)` |
| Create a ticket | `op_create_work_package` |
| Read a ticket | `op_get_work_package(wp_id)` |
| Change status | `op_update_work_package` |
| Add a prerequisite | `op_create_work_package_relation(wp_id, to_id, type="follows")` |
| List prerequisites | `op_list_work_package_relations(wp_id)` |
| Record completion | `op_add_work_package_comment(wp_id, comment)` |
| List statuses | `op_list_statuses` |

- `op_update_work_package` requires the current `lock_version`, which `op_get_work_package` returns for the same ticket. Read the ticket immediately before updating it.
- Ticket status, prerequisites, and completion records live only in OpenProject. Mapping rows carry no status and never mirror it.
- Create a ticket only after `op_find_card_work_package` finds none for the card ID. Never overwrite an existing ticket or reuse a card ID that belongs to another ticket; a collision is reported.
- New tickets take a descriptive subject with no card ID prefix and no `WI-...` ID allocation. The native work-package ID assigned at creation is the canonical reference once created.
- `get_card(card_id, ref)` and `card_status(track, ref)` are deprecated frozen Markdown snapshots. Use them only to inspect source or history at an explicit ref. Their payload may be stale, so never use them for current status.
- A card file created on an unmerged branch has no ticket. After that branch merges, look up its ID with `op_find_card_work_package`, create the ticket if none exists, and replace the card file with a row in [the legacy card mapping](legacy-card-mapping.md) in a follow-up change.

### Ticket lifecycle

Status names are the project's existing OpenProject statuses, listed by `op_list_statuses`; never
invent status names. Lifecycle mapping:

| Transition | Status to set | Also required |
|---|---|---|
| Work starts | `In progress` | verified readback |
| Blocked | `On hold` | comment stating the blocker and the unblock condition |
| Implementation complete on an open branch | `Developed` | completion comment per [Recording results](#recording-results) |
| Merged to main, acceptance complete and approved | `Closed` | comment citing the merged PR or merge commit and the acceptance evidence |

To opt into automatic closure, end the PR description with two standalone lines:

```text
Closes OP: 123, 456
OP acceptance: <specific test results and evidence for every listed ticket>
```

Use this only when merging will approve the cited evidence. Leave out tickets
that still need review or post-merge checks. Each PR keeps its own closure
lines. The action processes every PR whose merge commit lands on `main` in the
push, runs its own tests, and closes Developed Panopticon tickets whose
workflow allows closure. It does not wait for other Actions workflows. Merging
into a feature branch closes nothing. When several PRs are first merged into a
feature branch and then reach `main` through one final PR, only that final PR
is read, so consolidate the IDs and evidence in its description. A failed run
means at least one PR or commit needs attention; the other PRs were still
processed. Check `Close accepted OpenProject tickets`, fix the PR descriptions
or the reported commits, and rerun: tickets that are already
Closed are skipped. The `openproject-closure` environment supplies
`OPENPROJECT_TOKEN` only on `main`.

- A ticket is startable when its status is open (not `Closed`, not `Rejected`, not `On hold`) and
  every `follows` prerequisite is `Closed`. A prerequisite that is `Developed` on an open branch
  counts only when it belongs to the same planned stack, its dependency is declared, and its
  validation is recorded; a status value alone never implies this.
- `Developed` means the implementation is complete on an open branch or PR, not that the work is
  merged. Never set `Closed` from an unmerged branch: `Closed` means merged to `main` with
  acceptance complete and approved, citing the merged PR or merge commit and the acceptance
  evidence.
- Every status write follows one procedure: `op_get_work_package` for the current `lock_version`
  immediately before the update, `op_update_work_package` with it, then `op_get_work_package`
  again to confirm the new status. On a `lock_version` conflict, re-read and retry once. Only a
  confirmed readback counts as updated.
- If the OpenProject API is unavailable, a status name is rejected, or a write cannot be verified,
  report the ticket as a pending tracking blocker naming the intended transition. Never claim a
  status was updated, and never fall back to recording status only in roadmap docs.

---

## Standard validation

These apply to every code-change ticket unless the ticket says otherwise (run from the repo root):

| Check | Command | Must |
|---|---|---|
| Build | `dotnet build src` | succeed |
| Tests | `dotnet test src --filter Category!=Interactive` | pass (no new failures) |
| Format | `dotnet format src --verify-no-changes` | report no changes (run `dotnet format src` to fix) |

### Standing playability regression (P7)

The P7 end-to-end regression suite is the standing "is the game still playable?" gate. It runs
six end-state scenarios (player eliminated, player surrenders, AI surrenders, team win, mutual
elimination, sudden death, score decision) through the P0 harness, each asserting its terminal
`GameOutcome` plus the universal invariants (money never negative, no unit duplication, AI made
progress). Run it with:

```sh
dotnet test src --filter "FullyQualifiedName~P7_ScenarioMatrixTests"
```

The P6b archetype-contract scenarios are the companion gate for per-unit contracts:

```sh
dotnet test src --filter "FullyQualifiedName~P6bScenarioMatrixTests"
```

Both run under `dotnet test src --filter Category!=Interactive` (no game install required).

Investigation-only cards (read-only, produce notes) skip build/test but must still leave their
output where the card specifies.

---

## Guardrails (do not violate)

- Always-shippable. Every change must leave `dotnet build src` green and the existing games
  playable. No half-applied refactors.
- Small diffs, one card. One card per commit/PR. Don't bundle unrelated changes.
- Stay in scope. Touch only the files the card names (plus the obviously-required neighbours).
  Surprises → set the ticket to a status that marks it blocked, report, stop.
- Follow the house style. [`docs/coding-style.md`](../../coding-style.md) and the root
  `.editorconfig`; `dotnet format src` enforces it. Allman braces, 4 spaces, `_camelCase` private
  fields, `nameof` over string literals.
- Never edit generated files. Anything under `obj/`, `bin/`, or marked generated is off-limits.
- Don't invent design. If a card requires a design decision the roadmap hasn't made, stop and
  flag it for a high-effort model / the [open-questions log](../open-questions.md). Don't guess.
- ReplaySketch is the primary test/validation tool. Prefer it (and the
  [P0 command harness](../track-p-playable-baseline.md)) over inventing one-off harnesses.

---

## Recording results

A completed or blocked ticket records its result as an OpenProject comment through
`op_add_work_package_comment`: date, what changed, validation outcome, the commit SHA, the PR
number when one is open, and follow-up tickets. The status change is made separately with
`op_update_work_package` per the [ticket lifecycle](#ticket-lifecycle). Tracking for a ticket is
reported as updated only after both writes succeed and the status write is verified by readback.
The card `Status` field and the `Result:` line are retired. The repo-root `.exchange` file is a
frozen, read-only archive of pre-retirement results and is not written to.

---

## Files in this guide

| File | Purpose |
|---|---|
| [`README.md`](../README.md) | This loop and its conventions. |
| [`task-card-template.md`](task-card-template.md) | Procedure and mapping-row format for a new ticket. |
| [`legacy-card-mapping.md`](legacy-card-mapping.md) | Card-to-ticket mapping, one row per OpenProject ticket: card ID, title, ticket URL. |
| [`cards/`](cards/) | Non-ticket data file kept beside the mapping: deployment proof. |

## How to maintain this guide

- When a roadmap phase is ready to be chipped at, ensure the phase's deep-dive `Architecture
  Diagrams` section contains a class diagram and at least one sequence diagram grounded in the
  actual types and flows. Replace any placeholder stubs before a source-edit ticket is made startable.
  A read-only audit/design ticket may be made startable when its deliverable supplies the evidence or
  diagrams needed to open this gate.
- Decompose the phase into OpenProject tickets, one row per ticket in [the legacy card mapping](legacy-card-mapping.md)
  (don't wait for a full deep dive: small investigation/prep tickets are valuable early, but the
  diagrams should still precede executable tickets).
- Keep each ticket small enough for a low-effort model. If a ticket needs deep reasoning, split it
  or escalate it to a roadmap deep dive instead.
- Phase Status stays in the track doc. Ticket status changes go to OpenProject and are never
  mirrored into mapping rows.
- Ticket descriptions reference the roadmap for why; never duplicate roadmap rationale there: link
  to it.
