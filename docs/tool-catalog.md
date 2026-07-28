# MCP Tool Catalog

Conventions applying to **every** tool:

- Inputs are validated twice (MCP server, then add-in). Invalid input → `INVALID_INPUT`
  with the offending property named. Unknown properties are rejected.
- Every result and error is a structured JSON object; errors carry a stable `code`
  from `RevitAgent.Contracts.ErrorCodes` plus a human-readable message.
- Classification: **R** read-only · **P** produces a plan (read-only, registers state)
  · **W** writes the model (requires prior UI approval) — there are no other kinds.
- Write tools obey: permission mode ≥ the tool's level, machine `writesEnabled`,
  per-tool allowlist, `maxElementsPerOperation`, plan expiry, single-use execution.
- All tools: timeout + cancellation, correlation id, audit record.

## MVP tools (implemented in milestone 1)

| Tool | Class | Purpose |
|---|---|---|
| `revit_health_check` | R | MCP server ↔ add-in ↔ Revit connectivity, versions, permission mode, writesEnabled. |
| `revit_get_active_document` | R | Title, path (policy-filtered), worksharing kind (central/local/detached/cloud), active view, units, save state. |
| `revit_get_current_selection` | R | Element summaries of the current UI selection. |
| `revit_query_elements` | R | Filtered element query (see filter schema below); returns summaries, capped. |
| `revit_get_element_details` | R | All accessible parameters (instance + type) with storage type, read-only flag, raw + display value, unit/spec ids; includes fabrication details when the element is a FabricationPart. |
| `revit_get_fabrication_part_details` | R | Fabrication-specific data: service, spec, product code/entry, dimensions, custom data, connector states. |
| `revit_compare_fabrication_parts` | R | The **discovery diff**: reads everything on two elements, returns only fields that differ, each classified writable / read-only / fabrication-config-owned. Built for the ±4 in. w.g. → ±2 in. w.g. use case. |
| `revit_get_field_distribution` | R | The **audit histogram**: scans every element matching a query (uncapped, bounded at 50k) and returns the distinct values of one field — fabrication Specification/Service/Material/InsulationSpecification or any parameter — with counts, percentages and sample ids. Surfaces inconsistencies without knowing the bad value in advance. |
| `revit_propose_parameter_change` | P | Dry run for a (bulk) parameter or fabrication custom-data change; registers an approval-gated plan; returns the full old→new report. |
| `revit_get_plan` | R | Current state of a plan (PendingApproval/Approved/Rejected/Executed/…). |
| `revit_execute_approved_plan` | W | Executes an *already user-approved* plan in a TransactionGroup with validation and auto-rollback. |
| `revit_rollback_last_operation` | P | Builds the compensating plan for the last executed operation; the plan then needs normal approval + execute. |
| `revit_get_permission_state` | R | Effective permission mode, limits, allow/deny lists, kill-switch state. |

### `revit_query_elements` filter schema (all properties optional, AND-combined)

```jsonc
{
  "categories": ["OST_FabricationDuctwork"],   // BuiltInCategory names
  "fabricationOnly": true,                     // FabricationPart class filter
  "serviceName": "HVAC Supply",                // fabrication service (exact)
  "serviceAbbreviation": "SA",
  "familyName": "…", "typeName": "…",
  "levelName": "Level 2",
  "worksetName": "HVAC",
  "viewId": 123456,                            // visible-in-view scope
  "selectionOnly": false,
  "elementIds": [1,2,3],
  "parameterEquals": { "name": "Comments", "value": "X" },
  "maxResults": 500                            // hard cap 2000
}
```

### `revit_propose_parameter_change` input

```jsonc
{
  "target": { /* elementIds OR a query filter, exactly one */ },
  "parameter": {                    // exactly one identifier — most stable wins
    "builtInParameter": "ALL_MODEL_INSTANCE_COMMENTS",  // preferred: locale-proof
    "sharedParameterGuid": null,
    "name": null                    // display-name lookup; ambiguity → PARAMETER_AMBIGUOUS
  },
  "newValue": { "kind": "string|number|integer|yesNo", "value": … ,
                "unit": null },     // numbers: document display units unless a unit id is given
  "description": "why, in one line (shown to the approver)"
}
```

## Full catalog (post-MVP, designed now, implemented incrementally)

Model inspection (R): `revit_get_parameters`, `revit_get_fabrication_services`,
`revit_get_service_buttons`, `revit_get_connectors`, `revit_get_views`,
`revit_get_sheets`, `revit_get_warnings`, `revit_get_model_summary`.

Controlled modification (P→W pairs; every write is proposal + approval):
`revit_bulk_set_parameter`, `revit_update_fabrication_custom_data`,
`revit_change_fabrication_specification`, `revit_move_elements`,
`revit_align_elements`, `revit_rotate_elements`, `revit_connect_fabrication_parts`,
`revit_disconnect_parts`, `revit_create_fabrication_straight`,
`revit_create_fabrication_fitting`, `revit_delete_elements` (higher confirmation tier).

Sheets & drawings: `revit_create_sheet`, `revit_create_sheets_from_template`,
`revit_create_plan_view`, `revit_create_section_view`, `revit_create_3d_view`,
`revit_apply_view_template`, `revit_place_view_on_sheet`,
`revit_place_schedule_on_sheet`, `revit_create_schedule`, `revit_create_dimensions`,
`revit_tag_elements`, `revit_renumber_sheets`, `revit_pack_viewports`,
`revit_validate_sheet_set` — all driven by **company standard profiles**
(JSON in `%ProgramData%\RevitAgent\profiles\*.json`: title block, numbering/naming
rules, browser organization, view templates, scales, viewport types, margins, key
plans, revision policy). Standards live in config, never in code.

Drawing/image interpretation: `revit_import_route_plan` (accepts a structured route
extraction — scale, units, levels, grids, centerlines, sizes, elevations, service,
confidence per segment, source coordinates on the drawing), `revit_preview_route_plan`
(renders DirectShape/model-line overlay, no fabrication parts),
`revit_materialize_route_plan` (W, per-segment approval). Claude does the vision;
the tools only accept explicit structured plans with confidence scores, and
low-confidence segments require individual confirmation.

### Writability classification (returned by compare/propose tools)

Every field the system reports is tagged with one of:
`directlySupported` · `supportedWithLimitations` · `requiresUserInteraction` ·
`requiresFabricationDatabase` · `alternativeWorkflow` · `notSafelySupported`.
When a fabrication property is owned by the configuration (spec, service template,
product entry, ITM), the tools say so explicitly and never fake success; changes to
company Fabrication databases are Administrator-scope, out of MVP, and always require
a stated backup strategy.
