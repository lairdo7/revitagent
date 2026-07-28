# RevitAgent — IT / BIM Administrator Guide

## Components per workstation

| Component | Location | Runs |
|---|---|---|
| Revit add-in | `%APPDATA%\Autodesk\Revit\Addins\<ver>\RevitAgent\` (per-user) or `C:\ProgramData\Autodesk\Revit\Addins\<ver>\` (machine) | inside Revit |
| MCP server | `artifacts\mcp-server\RevitAgent.McpServer.exe` (deploy anywhere, e.g. `C:\Program Files\RevitAgent\`) | launched by the user's Claude host |
| Machine config | `C:\ProgramData\RevitAgent\config.json` | read at Revit startup |
| User config | `%LOCALAPPDATA%\RevitAgent\config.user.json` | may only lower privileges |
| Logs | `%LOCALAPPDATA%\RevitAgent\logs\` | rolling, diagnostic |
| Audit | `%LOCALAPPDATA%\RevitAgent\audit\audit-YYYYMMDD.jsonl` | append-only, hash-chained |

No service is installed, no network port is opened, nothing runs when Revit is closed.

## Machine configuration (the security ceiling)

Create `C:\ProgramData\RevitAgent\config.json` with NTFS ACLs allowing writes only to
administrators. Users can lower but never exceed these values:

```jsonc
{
  "schemaVersion": 1,
  "permissionMode": "StandardEdit",       // ceiling: ReadOnly | Preview | StandardEdit | AdvancedFabricationEdit | Administrator
  "writesEnabled": true,                   // KILL SWITCH: false disables every write tool company-wide
  "maxElementsPerOperation": 200,
  "largeOperationThreshold": 50,           // above this, approval requires typing the element count
  "planExpiryMinutes": 15,
  "allowedWriteTools": ["revit_execute_approved_plan"],  // null = all write tools
  "disabledTools": [],                     // hard-disable any tool by name
  "dataPolicy": "MetadataOnly"             // MetadataOnly strips paths/usernames from tool results
}
```

Defaults with **no config present**: Preview mode (plans and dry runs, no execution),
MetadataOnly, 200-element limit.

## Privacy: what leaves the workstation

The MCP server, pipe, add-in, and model stay local. Data crosses to Anthropic only as
**tool results inside the user's Claude conversation**: document title, element ids,
category/family/type names, parameter names + values, fabrication service/spec names,
counts, error messages — plus anything the user pastes themselves (PDFs, screenshots).
`dataPolicy: "MetadataOnly"` (default) additionally strips file paths, usernames, and
workset owner names. Model geometry, the .rvt file, and the fabrication database are
never transmitted by this system. There is **no Anthropic API key anywhere in
RevitAgent** — authentication belongs to the user's Claude host.

## Audit

One JSONL record per command / plan event: timestamp, user, machine, document title +
path hash, tool, correlation id, plan id, element count + up to 100 ids, permission
mode, approver, result, error code, duration. Records are hash-chained
(`prevSha256`) so gaps or edits are detectable. Recommended: collect
`%LOCALAPPDATA%\RevitAgent\audit\*` centrally (e.g. via your log agent) daily.

## Operations

- **Disable everything now:** set `"writesEnabled": false` machine-wide (read tools
  keep working), or `"disabledTools": ["*"]` is NOT supported — remove the manifest to
  fully stop the add-in.
- **Update:** overwrite the add-in folder + MCP server exe; versions are SemVer and
  the handshake reports both sides. Protocol changes bump the pipe name (`.v2`), so a
  mismatched pair fails closed with a clear error.
- **Health check:** users ask Claude for `revit_health_check`, or run
  `tests\RevitAgent.BridgeSmokeTest` for a full pipeline test without Claude.
- **Uninstall:** `installer\uninstall.ps1` (add `-PurgeData` only if your retention
  policy allows deleting audit files).

## Known limits (v0.1)

- One Revit session per user per machine speaks on the pipe (first wins); multi-session
  support is a planned v0.2 change (session-qualified pipe names).
- Rollback data lives in the Revit session; closing Revit ends rollback availability
  (the audit log still records old values).
- Fabrication database / ITM content is never modified — tools that would need it
  report `REQUIRES_FABRICATION_DATABASE` instead.
