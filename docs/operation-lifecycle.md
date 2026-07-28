# Natural-Language Operation Lifecycle

Every write follows the same eight stages. Read-only tools stop after stage 2.

| # | Stage | Where it runs | What happens |
|---|---|---|---|
| 1 | **Interpret** | Claude (MCP host) | The request becomes concrete tool calls. Ambiguity ("all applicable ITMs") must be resolved by *inspection*, never by guessing — the tool descriptions instruct Claude to query before proposing. |
| 2 | **Inspect** | Add-in, API context (read) | `revit_get_active_document`, `revit_query_elements`, `revit_get_element_details`, `revit_compare_fabrication_parts` gather only what the request needs; result caps keep payloads bounded. |
| 3 | **Plan** | Add-in (read, no transaction) | `revit_propose_parameter_change` resolves targets, re-reads current values, and registers an `OperationPlan`: target document identity, filters used, per-element old→new values, skip list with reasons (read-only param, foreign ownership, wrong storage type, stale id), warnings, affected count, required permission level, expiry. Nothing is modified. |
| 4 | **Preview** | Both | The full plan (dry-run report) is returned to Claude *and* pushed to the dockable pane. The pane's contents come from the plan store — model ground truth — not from Claude's summary. |
| 5 | **Approve** | Human, Revit pane | The user clicks Approve/Reject. Approval is recorded (who/when) in the plan and the audit log. No path exists for the MCP layer to approve. Plans above `largeOperationThreshold` require a type-to-confirm count. |
| 6 | **Execute** | Add-in, API context (write) | `revit_execute_approved_plan` atomically moves the plan `Approved→Executing`, re-verifies document identity and element `UniqueId`s, then runs a `TransactionGroup` ("RevitAgent: …" + correlation id) containing the edit `Transaction`. A failure preprocessor collects (never suppresses) Revit failures. Old values are recorded for rollback. |
| 7 | **Validate** | Same API context, before assimilate | Re-read every touched element: value now equals target? element still exists? new Revit warnings? counts match? On any failure → `TransactionGroup.RollBack()` — the model is untouched — and the report says so. On success → `Assimilate()`. |
| 8 | **Report** | All layers | Structured `ExecutionReport`: succeeded / skipped / failed element ids with reasons, warnings created, transaction (correlation) id, duration, `rollbackAvailable`. Written to the audit log, shown in the pane history, returned to Claude verbatim. |

**Rollback after commit** (`revit_rollback_last_operation`): generates a *compensating
plan* from the recorded old values and feeds it back into stages 4–8 (it is itself an
approved, validated, audited write). See ADR-001 D12.

**Idempotency:** proposals are pure reads; re-proposing is safe. Execution is
single-use per plan (`PLAN_ALREADY_EXECUTED` on duplicate submission). Setting a
parameter to a value it already has is reported as `skipped: alreadyTargetValue`,
making retried operations converge instead of double-applying.
