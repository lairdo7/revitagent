# RevitAgent Threat Model

Scope: the local pipeline (MCP host ↔ MCP server ↔ named pipe ↔ Revit add-in) plus the
data that leaves the workstation via the MCP host. Method: asset/trust-boundary analysis
with STRIDE categories.

## Assets

| Asset | Why it matters |
|---|---|
| A1. Open Revit models (central/cloud/local) | Contract deliverables; corruption = real project cost |
| A2. Company Fabrication configuration / ITM database | Shared standard; a bad write affects every project |
| A3. Audit log | Basis for trust & incident response |
| A4. Agent configuration (permissions, limits, kill switch) | Controls blast radius |
| A5. Model-derived data sent to the AI provider | Client confidentiality / NDA exposure |
| A6. Bridge handshake secret | Gates local IPC |

## Trust boundaries

```
[Anthropic cloud] ←TB1→ [Claude host app] ←TB2 (stdio)→ [MCP server] ←TB3 (pipe)→ [Revit add-in] ←TB4→ [Revit doc / Fab DB]
```

- **TB1** is outside our control; we control *what* crosses it (D13, dataPolicy).
- **The LLM output itself is untrusted input.** Everything arriving at the MCP server —
  even on behalf of the user — is treated as potentially adversarial (prompt injection
  via a PDF, a markup, an element name stored in the model by a third party, etc.).

## Threats and mitigations

| # | Threat (STRIDE) | Vector | Mitigation |
|---|---|---|---|
| T1 | Prompt injection drives a destructive edit (E/T) | Malicious text in a drawing/PDF/element parameter convinces Claude to call write tools | Writes require a plan + human approval **in the Revit pane, rendered from model ground truth**, never from Claude's prose (ADR D6). Element-count limits; deletion & fab-DB scopes need higher permission modes. |
| T2 | Approval replay / plan swap (T) | Reuse an old approval, or approve plan A and execute plan B | Plans are GUID-keyed, single-use, expire in 15 min, atomic state machine, bound to document identity captured at proposal time (ADR D7). |
| T3 | Rogue local process talks to the add-in (S/E) | Another process connects to the pipe and issues commands | `PipeOptions.CurrentUserOnly` (kernel-enforced same-user, same-elevation) + 256-bit per-session secret from the user profile. Even then, that process gains nothing beyond what the *user's own* MCP server has: reads + un-approved proposals. |
| T4 | Malicious/compromised MCP host (S/T) | A non-Claude MCP client calls tools aggressively | Same as T3 — the host is *assumed* hostile; safety lives behind the pipe, in the add-in (permission modes, approval UI, limits, audit). |
| T5 | Exfiltration of model data (I) | Over-broad tool results shipped to the AI provider | `dataPolicy=metadataOnly` default strips paths/usernames; result-size caps; no geometry streams in MVP tools; admin doc spells out exactly what crosses TB1. |
| T6 | Config tampering to bypass limits (T/E) | User edits config to raise limits or enable writes centrally disabled by IT | Security-relevant keys only honored from `%ProgramData%\RevitAgent\config.json` (admin-writable ACL); per-user config can only *lower* privileges. Kill switch: `writesEnabled=false` machine-wide. |
| T7 | Audit log tampering / gaps (R) | Delete or edit audit records | Append-only open mode, one JSONL per day, hash-chained records (`prevSha256` field); write-failure aborts the operation rather than running unaudited. Central collection is an IT deployment option. |
| T8 | Denial of service on Revit (D) | Tool-call flood freezes the session | Single-flight command queue with depth cap; per-tool timeouts; max results caps; cancellation tokens; the pipe accepts one client. |
| T9 | Worksharing damage (T) | Editing elements owned by others / auto-sync | Checkout status inspected per element; foreign-owned elements are skipped and reported; the agent never syncs, saves, closes, or relinquishes. Linked models are read-only by construction (no write tool accepts a link). |
| T10 | Fabrication DB corruption (T) | "Fix the spec" mutates shared ITM content | Hard separation of scopes: model-part edits (StandardEdit/AdvancedFabricationEdit) vs. configuration/DB edits (Administrator mode, off by default, requires backup confirmation, not implemented in MVP). Not-writable-via-API facts are reported honestly (`PARAMETER_READ_ONLY`, `REQUIRES_FABRICATION_DATABASE`). |
| T11 | Secret leakage (I) | Bridge secret logged or committed | Secret is never logged (redaction test in unit suite), regenerated each session, lives only under `%LOCALAPPDATA%`. No Anthropic API key exists anywhere in this system. |
| T12 | Stale-element TOCTOU (T) | Model changes between plan and execution | Executor re-resolves every element by `UniqueId`, re-reads current values, skips on mismatch (`STALE_ELEMENT_ID`), and post-validates inside the TransactionGroup; validation failure → full rollback. |

## Residual risks (accepted, documented)

- A user with local admin can defeat machine config and audit locally — mitigated
  organizationally (central log collection), not technically.
- Approved plans are still human judgment; the pane shows old→new values and counts,
  but a careless approval remains possible. Limits + rollback bound the damage.
- Data crossing TB1 is governed by the Anthropic commercial agreement; firms with
  stricter requirements should run `metadataOnly` and disable image/PDF workflows.
