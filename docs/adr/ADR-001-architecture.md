# ADR-001: RevitAgent Architecture

Status: Accepted · Date: 2026-07-15 · Owner: BIM/VDC engineering

## Context

We are building an internal product ("RevitAgent") that lets Claude (or any MCP host)
inspect and modify Autodesk Revit MEP / Fabrication models through natural language,
with human approval gating every write. It must be maintainable, auditable, and safe to
distribute company-wide. Claude must never execute arbitrary code in a model.

## Decisions

### D1 — Layered pipeline, no direct model access from the MCP server

```
Claude / MCP host
   │  MCP tool call (stdio)
   ▼
RevitAgent.McpServer          (out-of-process .NET 8 console; validates input, no Revit refs)
   │  authenticated named pipe, JSON-lines
   ▼
RevitAgent.Addin bridge       (pipe server on background thread inside Revit)
   │  command queue + ExternalEvent.Raise()
   ▼
IExternalEventHandler         (Revit API context, UI thread)
   │  permission gate → plan store → validation
   ▼
Transaction / TransactionGroup → post-validation → structured result back up the chain
```

The MCP server holds **no Revit API references** and can never touch a document.
Only the add-in, in a proper API context, executes anything. Read operations also go
through the ExternalEvent queue because the Revit API is not thread-safe even for reads.

### D2 — IPC: named pipes (chosen over loopback HTTP and WebSockets)

| Criterion | Named pipes | Loopback HTTP | WebSockets |
|---|---|---|---|
| Network exposure | None — kernel object, not a socket | Port on 127.0.0.1; visible to every local process, firewall prompts | Same as HTTP |
| OS-enforced auth | `PipeOptions.CurrentUserOnly` restricts to same user + same elevation | None built in; must implement tokens/TLS | Same as HTTP |
| Port conflicts / multi-user (Citrix, multiple Revit sessions) | Per-user pipe name, no ports | Port collision handling required | Same |
| Complexity | Low (System.IO.Pipes, built-in) | Kestrel/HttpListener inside Revit — heavy, assembly-conflict prone | Extra dependency |

**Decision:** Windows named pipes, JSON-lines framing, `CurrentUserOnly` on both ends,
plus an application-level handshake secret (random 256-bit value written by the add-in to
`%LOCALAPPDATA%\RevitAgent\bridge.secret`, rotated every Revit session). Defense in depth:
even a same-user process must read the user-profile-protected secret to speak the protocol.
No unauthenticated network port exists anywhere in the system.

### D3 — Target frameworks, configurable Revit version

- Revit 2025/2026 add-ins run on **.NET 8**; Revit ≤ 2024 runs on .NET Framework 4.8.
- Machine at hand has **Revit 2026** → default build is `net8.0-windows`, `x64`,
  referencing `RevitAPI.dll` / `RevitAPIUI.dll` from the install directory with
  `Private=false` (never copy Revit assemblies).
- `Directory.Build.props` exposes an MSBuild property `RevitVersion` (default `2026`)
  that maps to the TFM, the API directory, and a `REVIT2026`-style constant. Supporting
  2024 later means adding a `net48` mapping and a `PipeSecurity`-based pipe factory
  (`CurrentUserOnly` is .NET Core+ only); the seam for that is isolated in `RevitAgent.Ipc`.
- `RevitAgent.Contracts` and `RevitAgent.Core` target `netstandard2.0` so they compile
  unchanged for a future net48 add-in.

### D4 — MCP SDK

Official C# SDK `ModelContextProtocol` **1.4.1** (stable, verified on nuget.org
2026-07; targets net8.0/netstandard2.0), hosted with `Microsoft.Extensions.Hosting`,
stdio transport. Tools are instance classes with constructor DI, `[McpServerToolType]` /
`[McpServerTool]` attributes, and `[Description]` on every parameter.

### D5 — Deterministic tools only

There is deliberately **no** `execute_revit_code` tool. Every capability is a narrow,
strongly typed tool with: strict input schema, structured output, read/write
classification, permission level, element-count limits, dry-run, timeout, audit logging,
and typed error codes (see `docs/tool-catalog.md`). Claude composes plans out of these;
it cannot step outside them.

### D6 — Approval authority lives in Revit, not in the model conversation

A plan is approved **only** by a human clicking Approve in the Revit dockable pane.
The MCP layer cannot approve; Claude cannot approve; text in the conversation cannot
approve. `revit_execute_approved_plan` fails with `PLAN_NOT_APPROVED` unless the add-in's
own plan store recorded a UI approval. This is the primary prompt-injection firewall:
the pane renders ground truth read from the model, not Claude's description of it.

### D7 — Plan store is in-process with the add-in (authoritative)

Plans (proposed changes, old/new values, skip reasons, undo data) live in the add-in
process, keyed by GUID, with a 15-minute expiry and an atomic
`PendingApproval → Approved → Executing → Executed` state machine. This prevents
approval replay, double execution, and execution against a different document than the
one the plan was computed for (document identity is checked at execute time).

### D8 — Serialization: System.Text.Json

Single serializer across all layers; camelCase; strict DTOs in `RevitAgent.Contracts`
with nullable reference types. No `dynamic`, no untyped dictionaries in public contracts.

### D9 — Logging

- MCP server: `Microsoft.Extensions.Logging` → **stderr** (stdout is reserved for the
  MCP stdio transport) + rolling file in `%LOCALAPPDATA%\RevitAgent\logs`.
- Add-in: a small self-contained rolling file logger (`RevitAgent.Core.Logging`).
  Deliberately **no third-party logging framework inside the Revit process** — Revit
  loads all add-ins into one context and version conflicts on common packages
  (Serilog/Newtonsoft) are the #1 cause of add-in breakage.
- Audit: separate append-only JSONL stream (see D12), distinct from diagnostic logs.
- A `correlationId` is generated at the MCP tool call, carried through the pipe request,
  the queue, the transaction name, the audit record, and the response.

### D10 — Dependency injection

Full `Microsoft.Extensions.DependencyInjection` in the MCP server. In the add-in, an
explicit composition root (`AddinBootstrapper`) wires singletons manually — same
rationale as D9 (assembly isolation), plus Revit's lifecycle (OnStartup/OnShutdown)
doesn't fit generic hosting. All add-in services are constructor-injected interfaces,
so they remain unit-testable.

### D11 — Repository shape (delta from the proposed structure)

`RevitAgent.Configuration` is folded into `RevitAgent.Core.Configuration` (it is POCOs +
a loader; a separate assembly adds deployment surface without testability gain).
`RevitAgent.UI` is folded into `RevitAgent.Addin/UI` (a Revit dockable pane cannot run
outside Revit; its ViewModels are plain classes and are unit-tested from Core-level
tests via the `IPlanEvents` interface). Everything else matches the proposal.

### D12 — Rollback: compensating transactions + recorded old values

`TransactionGroup.RollBack()` only works before `Assimilate()` — we use it when
post-execution validation fails (automatic full rollback). After a committed operation,
"undo" is a **compensating plan**: the executor records every old value; rollback
generates an inverse plan that goes through the same approval pipeline. We do not drive
Revit's UI undo stack programmatically (not exposed for this purpose by the API).

### D13 — Privacy posture

Everything except the MCP host runs locally; the model never leaves the workstation
via this system. What *does* reach the external AI (Anthropic API via the Claude host):
tool results — i.e., element metadata, parameter names/values, document title, file
paths, user/workset names — plus anything the user pastes (PDFs, screenshots).
Mitigations: `dataPolicy` config (`metadataOnly` strips file paths, usernames, and
workset owners from tool results; `full` sends them), documented in
`docs/admin-guide.md`; API keys are never handled by this system at all (the Claude
host owns them); nothing secret is written to logs or the model.

## Consequences

- Two processes to deploy (add-in + MCP server) — handled by one installer script.
- Every operation round-trips the ExternalEvent queue (~idle-frame latency); acceptable,
  and it guarantees API-context correctness.
- Read tools are also queued, so a modal Revit dialog stalls the agent; surfaced via
  `REVIT_BUSY` timeout messaging rather than worked around unsafely.
