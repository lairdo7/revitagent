# RevitAgent

**Let an AI assistant drive Autodesk Revit MEP/Fabrication — without ever letting it
touch the model unsupervised.**

RevitAgent exposes Revit to any [MCP](https://modelcontextprotocol.io) host (Claude
Desktop, Claude Code, or your own) as a set of **deterministic, approval-gated tools**.
The assistant can inspect anything and *propose* anything, but every write is a plan
that a human has to physically approve inside Revit before a single transaction opens.

There is no "run this code in Revit" tool. That is the entire point.

```
   AI assistant
        │  MCP (stdio)
        ▼
 RevitAgent.McpServer          no Revit references, no network port
        │  authenticated named pipe  (CurrentUserOnly + per-session secret)
        ▼
 Revit add-in
        ├─ command queue ──▶ ExternalEvent ──▶ permission gate
        ├─ plan store ─────▶ ██ HUMAN APPROVAL ██  (dockable pane)
        └─ TransactionGroup ─▶ post-validation ─▶ report / auto-rollback
```

---

## Why this exists

Fabrication-heavy MEP models contain tens of thousands of parts whose properties drift
apart over a project's life. A change like *"every duct on the return-air system moves
from a -2 in. w.g. pressure class to -4 in. w.g."* is:

- **mechanical** — the same edit, 134 times
- **error-prone by hand** — miss one part and the shop fabricates the wrong gauge
- **not scriptable naively** — Revit refuses the edit outright on a *connected* duct
  network, so parts must be disconnected, changed, and reconnected in the right order

That is a perfect task for an assistant and a terrible task to give one write access
for. RevitAgent's answer is to make the assistant's *output* a reviewable artifact — a
plan with every old→new value spelled out — and put the commit button in a human's hand,
inside Revit, rendered from the model's own ground truth rather than from the
assistant's summary of it.

## What it does today

Fifteen tools across three classes: **R** read-only · **P** produces a plan (still
read-only) · **W** writes the model (requires a prior human approval).

### Inspection (R)

| Tool | Purpose |
|---|---|
| `revit_health_check` | Connectivity across all three layers, versions, permission mode, kill-switch state. |
| `revit_get_active_document` | Title, path (policy-filtered), worksharing kind, active view, units, save state. |
| `revit_get_current_selection` | Element summaries for whatever the user has selected in the UI. |
| `revit_query_elements` | Filtered element query — category, family/type, level, workset, service, parameter value, view scope, selection. Capped. |
| `revit_get_element_details` | Every accessible parameter (instance + type) with storage type, read-only flag, raw + display value, unit ids. |
| `revit_get_fabrication_part_details` | Service, specification, product code/entry, dimensions, custom data, connector states. |
| `revit_compare_fabrication_parts` | **The discovery diff.** Reads two parts fully and returns only the fields that differ, each classified writable / read-only / fabrication-config-owned. This is how you find out *which* property actually encodes "pressure class" in a given configuration. |
| `revit_get_field_distribution` | **The audit histogram.** Scans every element matching a query and returns distinct values of one field with counts and sample ids — surfaces `131× -2WG, 3× -4WG` without knowing the bad value in advance. |
| `revit_get_permission_state` | Effective mode, limits, allow/deny lists, kill switch. |

### Proposal (P — dry runs, register an approval-gated plan)

| Tool | Purpose |
|---|---|
| `revit_propose_parameter_change` | Bulk parameter / fabrication custom-data change. Returns per-element old→new, skip reasons, warnings, `planId`. |
| `revit_propose_fabrication_field_change` | Change `Specification` or `Service` on FabricationParts by name, resolved against the document's loaded fabrication configuration. Handles connected networks (see below). |
| `revit_propose_spool_package` | Build a full shop spool: Revit assembly, `SpoolName` stamped on members, assembly views, a part-list schedule with standard columns, and a laid-out sheet. |
| `revit_rollback_last_operation` | Builds the *compensating* plan for the last executed operation from recorded old values. It is itself a normal plan — approve it like any other. |
| `revit_get_plan` | Current state of a plan: `PendingApproval` / `Approved` / `Rejected` / `Executed` / `Expired`. |

### Execution (W)

| Tool | Purpose |
|---|---|
| `revit_execute_approved_plan` | Runs an already-approved plan in a `TransactionGroup` with post-execution validation and auto-rollback. Single-use. |

## Spool packages: views and BOMs, generated

Ask for a spool and you get the whole shop package in one approved operation — not just
a grouped selection. `revit_propose_spool_package` creates:

1. **A Revit assembly** named after the spool — the spool's identity in the model —
   with `SpoolName` stamped onto every member part so parts stay traceable outside the
   assembly.
2. **Spool views.** 3D orthographic plus detail sections, from nine orientation tokens
   (`3D`, `Top`, `Bottom`, `Left`, `Right`, `Front`, `Back`, `DetailA`, `DetailB`,
   `HorizontalDetail`). Defaults to 3D + Front + Top.
3. **A part-list schedule — the BOM.** Not Revit's default column soup: the schedule is
   rebuilt to the columns a fabricator actually needs —

   | Item Number | Size | Length | Description | Fabrication Notes |
   |---|---|---|---|---|

   Each column resolves against a *list* of candidate backing fields, because
   fabrication configurations disagree about names (`Size` vs `Overall Size` vs
   `Product Size` vs `Size of Primary End`). Unpicked fields are removed, headings and
   widths are set, and the list is itemized and sorted by item number. The notes column
   is backed by the `Comments` parameter — blank by design, so the shop fills it in per
   part.
4. **A sheet, laid out.** The schedule is created first purely to *measure* its real
   bounding box, then pinned top-right inside the title-block border with the views
   given the remaining region. If the BOM is too wide for a side column, layout falls
   back to views-on-top with the schedule below, clamped to stay on-sheet rather than
   running off the border — and it warns you when a list is taller than the drawing area
   and genuinely needs splitting.

Every name the package will claim — assembly, `{spool} - 3D` and friends, schedule,
sheet number `SP-{spool}` — is resolved and collision-checked **at propose time**, so
`NAME_ALREADY_IN_USE` surfaces before approval rather than halfway through creation.
Parts already in an assembly are skipped as `ALREADY_IN_ASSEMBLY`.

Under the hood this needs three transactions inside one `TransactionGroup` — an
`AssemblyInstance` is not valid until its creating transaction commits, so naming,
stamping, and view/schedule/sheet creation each need their own. The group assimilates
into a single Revit undo entry.

> Creation operations have **no compensating rollback plan** — `rollbackAvailable` is
> `false` and undo is Revit's own Ctrl+Z. The execution report lists every created
> element and its new ElementId under `created`.

## The safety model

These are enforced in the **add-in**, behind the pipe — not in the MCP server, and not in
the tool descriptions. The MCP host is assumed hostile.

- **A human clicks Approve, in Revit.** No code path lets the MCP layer approve a plan.
  Text in the conversation is never approval.
- **The pane renders ground truth.** What the approver sees is read from the plan store
  and the model, never from the assistant's prose — so a prompt-injected summary can't
  misrepresent what is about to happen.
- **Plans are single-use and expire** (15 min default). Re-submitting gives
  `PLAN_ALREADY_EXECUTED`.
- **Five permission modes**, machine config sets a ceiling a user cannot raise:
  `ReadOnly` → `Preview` (default) → `StandardEdit` → `AdvancedFabricationEdit` →
  `Administrator`.
- **Machine kill switch** (`writesEnabled: false`) plus a per-tool allowlist/denylist.
- **Element caps** per operation; large operations require typing the affected count to
  confirm.
- **Post-execution validation**: every touched element is re-read inside the same API
  context. Value actually equals target? Element still exists? New Revit warnings?
  Any failure → `TransactionGroup.RollBack()` and the report says `rolledBack: true`.
- **Append-only, hash-chained audit log** (`prevSha256`) — gaps and edits are detectable.
- **Never modified**: linked models, foreign-owned (checked-out) elements, and the
  fabrication database / ITM content. Tools that would need the fab DB return
  `REQUIRES_FABRICATION_DATABASE` rather than faking success.
- **No network port is opened anywhere.** The pipe is `CurrentUserOnly` with a
  per-session secret under `%LOCALAPPDATA%`. Nothing runs when Revit is closed.
- **No API key lives in this system.** Authentication belongs to the MCP host.

Full analysis with threats T1–T12: [docs/threat-model.md](docs/threat-model.md).

## The interesting engineering problem

Changing a fabrication `Specification` on a **connected** duct network is the part that
does not work naively. Revit rejects the transaction with `Elements need to be
disconnected.` Getting this right took several distinct fixes, all of which are in the
code:

1. **Two-phase transactions.** One `Transaction` to disconnect + apply the field change,
   a second to reconnect, both inside one `TransactionGroup`. A single combined
   transaction commits fine for 3 parts and is rejected at 134 — Revit's commit-time
   regeneration re-derives that a reconnected-but-changed part still needs disconnecting.
   Mirrors the manual disconnect/edit/reconnect workflow a modeler would do by hand.

2. **Connectors are identified geometrically, not by index.** `Connector.Id` is a
   per-element index that is *not* stable across a geometry-affecting field change.
   `FabricationConnectorLinkService` records each joint's connector `Origin` before
   anything changes, then re-resolves afterward.

3. **Per-element optimal assignment, not nearest-first.** When a part has multiple
   connectors and several drift (a 40" elbow's bend radius is a *calculated* dimension —
   a different spec moves its endpoints), independent nearest-matching can cross-wire two
   joints onto the same port. Instead, every joint touching an element is assigned
   one-to-one by brute-forcing k-permutations of its live connectors and minimizing total
   squared distance. Fabrication parts have ≤4 connectors, so this is free.

4. **Best-effort reconnect with an honest report.** Revit sometimes *deletes and
   recreates* small fittings as a side effect of a neighbour's spec change — and the set
   of parts this happens to is not enumerable in advance. Rather than roll back a whole
   batch over one stubborn joint, execution commits the field changes plus every joint
   that did reconnect, and reports the rest as a punch list. The batch reconnect falls
   back to one-transaction-per-joint when Revit rejects the batch, so a bad joint fails
   alone.

On a production model, the full 134-part run finished with 117 parts changed and
verified, 92 of 126 joints auto-reconnected, and the remaining joints listed explicitly
for manual fix-up. A later 53-part run on the same model completed 53/53 with 41/41
joints reconnected and nothing left over.

The report never overstates this. `succeeded`, `skipped`, `failed`, `rolledBack`,
`connectorLinksRestored` and `connectorLinksFailed` are all separate fields, and the
tool description tells the assistant not to claim more than the report states.

## Install

Requires **.NET 8 SDK** and **Revit 2026** (the Revit version is an MSBuild property —
`-p:RevitVersion=2025` also works; 2024 would need a `net48` variant).

```powershell
git clone <your-fork-url> revitagent
cd revitagent
.\installer\install.ps1
```

That builds everything, copies the add-in into
`%APPDATA%\Autodesk\Revit\2026\RevitAgent\`, writes the `.addin` manifest, creates a
default user config in `Preview` mode (plans only, no execution), publishes the MCP
server to `artifacts\mcp-server\`, and prints the registration snippet.

Register the MCP server with your host:

```bash
claude mcp add revit -- "C:\path\to\artifacts\mcp-server\RevitAgent.McpServer.exe"
```

Or in `claude_desktop_config.json`:

```json
{ "mcpServers": { "revit": { "command": "C:\\path\\to\\artifacts\\mcp-server\\RevitAgent.McpServer.exe" } } }
```

To actually execute plans, raise the permission mode above `Preview` in
`C:\ProgramData\RevitAgent\config.json` — see [docs/admin-guide.md](docs/admin-guide.md).
**Config is read at add-in startup only; Revit must be restarted after editing it.**

Uninstall with `.\installer\uninstall.ps1`.

## Using it

Start Revit, open a model, then **Ribbon → Revit Agent → Approval Pane**. Leave the pane
open — it is where every approval happens.

A real session looks like this:

> **You:** Some of the return-air ductwork is on the wrong pressure class. Find out how
> inconsistent it is.

The assistant calls `revit_query_elements` to scope the return-air ducts, then
`revit_get_field_distribution` on the `Specification` field:

```
-2WG   131 parts   97.8%   (sample ids: 355805, 355832, 355971, …)
-4WG     3 parts    2.2%   (sample ids: 384354, 416591, 417456)
```

> **You:** Move all 134 to -4WG.

`revit_propose_fabrication_field_change` runs as a **dry run**. Nothing is modified. The
plan appears in the pane with every element's old→new value, the skip list with reasons,
and a warning that connected parts will be disconnected and reconnected. Because 134
exceeds the large-operation threshold, the pane makes you type the count to confirm.

You read it. You click **Approve**. The assistant then calls
`revit_execute_approved_plan`, and gets back a structured report — succeeded, skipped,
failed, warnings, validation checks, duration, whether rollback is available — which it
relays without embellishment.

If you don't like the result, `revit_rollback_last_operation` builds the compensating
plan from the recorded old values, and you approve *that* the same way.

> **Rollback caveat:** undo data lives in the Revit session. Closing Revit ends rollback
> availability (the audit log still has the old values). Creation operations such as
> spool packages have no compensating plan — use Revit's own Undo.

### Testing it without an AI in the loop

```powershell
dotnet run --project tests\RevitAgent.BridgeSmokeTest
```

Drives the whole propose → approve → execute → validate → rollback lifecycle over the
bridge pipe against a live Revit session, with no MCP server and no assistant involved.
Useful for verifying a deployment.

## Repository layout

```
src/RevitAgent.Contracts    netstandard2.0  wire DTOs, error codes, tool names, permission modes
src/RevitAgent.Core         netstandard2.0  config, hash-chained audit, plan store, validators, scheduling
src/RevitAgent.Ipc          net8.0          named-pipe bridge: client, server, framing, secret store
src/RevitAgent.McpServer    net8.0          MCP stdio server (ModelContextProtocol SDK 1.4.1)
src/RevitAgent.Addin        net8.0-windows  Revit 2026 add-in: dispatcher, handlers, approval pane
tests/RevitAgent.UnitTests                  xunit — 106 tests, no Revit required
tests/RevitAgent.BridgeSmokeTest            integration harness against a live Revit session
installer/                                  install.ps1 / uninstall.ps1 / .addin manifest
docs/                                       architecture, threat model, protocol, lifecycle
```

The layering is deliberate: `Contracts` and `Core` hold everything that is *pure* —
validation, plan state machine, audit chaining, schedule column resolution — so it is
unit-testable without Revit. The add-in holds only what genuinely needs the Revit API.
Even the approval pane's view model is tested this way (it depends on WPF interfaces,
not on `Autodesk.Revit.*`).

## Build and test

```powershell
dotnet build RevitAgent.sln -c Release
dotnet test RevitAgent.sln -c Release
```

106 unit tests, no Revit session needed. The Revit-API reference assemblies are resolved
from the local Revit install, so the add-in project needs Revit present to compile; the
seven `MSB3277` warnings it emits are the expected Revit reference-assembly version
conflicts.

## Documentation

| Doc | Contents |
|---|---|
| [docs/adr/ADR-001-architecture.md](docs/adr/ADR-001-architecture.md) | Architecture decisions: layering, IPC choice, target frameworks, SDK, rollback, privacy |
| [docs/threat-model.md](docs/threat-model.md) | Assets, trust boundaries, threats T1–T12 and their mitigations |
| [docs/ipc-protocol.md](docs/ipc-protocol.md) | Pipe protocol: handshake, framing, timeouts, versioning |
| [docs/tool-catalog.md](docs/tool-catalog.md) | Every tool: schemas, classifications, and the planned future catalog |
| [docs/operation-lifecycle.md](docs/operation-lifecycle.md) | The eight stages: Interpret → Inspect → Plan → Preview → Approve → Execute → Validate → Report |
| [docs/admin-guide.md](docs/admin-guide.md) | Deployment, machine config, kill switch, privacy, audit collection |
| [docs/open-questions.md](docs/open-questions.md) | What still needs answering before the sheet-automation milestone |

## Status and limitations

Version 0.1. Working and used against real production models, with real edges:

- **Revit 2026** is the tested target. 2025 should build; 2024 needs a `net48` variant.
- **One Revit session per user** speaks on the pipe (first wins). Multi-session support
  needs session-qualified pipe names — planned.
- **Rollback does not survive closing Revit**, and creation operations have no
  compensating plan.
- **Revit may delete and recreate small fittings** during a fabrication spec change. The
  tool detects and reports this per element; it does not yet auto-repair the gap. The
  designed fix — adopt Revit's replacement part if one appeared, otherwise pair the
  vanished fitting's two neighbours via `FabricationPart.ConnectAndCouple` — is specced
  but unbuilt.
- **The approval pane's dark theme** is styled to sit inside Revit's own dark chrome;
  it has not been exercised against every Revit theme setting.
- **General sheet automation** — the large `revit_create_sheet` / view-placement /
  numbering tool group in the catalog — is designed but not implemented; it is blocked
  on company standard profiles rather than on API work. (Spool-package sheets *are*
  implemented, they just use a self-contained layout rather than a standards profile.)

## License

MIT — see [LICENSE](LICENSE).
