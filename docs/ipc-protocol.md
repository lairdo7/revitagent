# Bridge IPC Protocol (MCP server ↔ Revit add-in)

Transport: Windows named pipe, message = one UTF-8 JSON object per line (`\n`
terminated, no embedded newlines). Pipe direction `InOut`, async,
`PipeOptions.CurrentUserOnly` on both ends. One client at a time; the add-in hosts the
server end so it exists exactly when Revit is running.

**Pipe name:** `revitagent.v1.{sha256(machineName + '|' + userSid) first 16 hex}` —
deterministic per user+machine, no information leak, no collision across users.

**Session secret:** on `OnStartup` the add-in writes 32 random bytes (base64) to
`%LOCALAPPDATA%\RevitAgent\bridge.secret` (user-profile ACL) and deletes it on
shutdown. Clients must present it in the handshake. Rotated every Revit session.

## Handshake

```jsonc
C→S {"type":"hello","protocolVersion":1,"token":"<base64>","client":"RevitAgent.McpServer/0.1.0"}
S→C {"type":"helloOk","protocolVersion":1,"revitVersion":"2026","addinVersion":"0.1.0","permissionMode":"Preview","writesEnabled":true}
S→C {"type":"helloError","code":"AUTH_FAILED","message":"..."}   // then server closes the connection
```

Any frame before a successful handshake other than `hello` closes the connection.

## Requests / responses

```jsonc
C→S {"type":"request","id":"c7c2…","tool":"revit_query_elements","args":{…},"timeoutMs":30000}
S→C {"type":"response","id":"c7c2…","ok":true,"durationMs":184,"result":{…}}
S→C {"type":"response","id":"c7c2…","ok":false,"durationMs":3,"error":{"code":"NO_ACTIVE_DOCUMENT","message":"…","detail":null}}
S→C {"type":"event","event":"planStateChanged","data":{"planId":"…","state":"Approved"}}   // unsolicited push
```

- `id` doubles as the correlation ID: minted by the MCP tool call, present in MCP
  server logs, pipe frames, add-in logs, transaction names, and audit records.
- Responses may arrive out of order; the client correlates by `id`.
- The bridge dispatches commands to Revit **sequentially** (single ExternalEvent), so
  ordering inside Revit is FIFO regardless of pipe concurrency.
- Queue depth cap: 16 pending commands → immediate `REVIT_BUSY` error.

## Timeouts and cancellation

- Client-side deadline per request (`timeoutMs`, defaults: 30 s reads, 120 s executes).
  On expiry the client fails the MCP call with `TIMEOUT`; a subsequent late response
  frame with that id is discarded.
- `{"type":"cancel","id":"…"}` marks a queued (not yet started) command cancelled →
  it completes with `CANCELLED` without touching the model. Commands already inside a
  transaction finish or roll back atomically; they are never aborted mid-transaction.

## Connection lifecycle

- The MCP server connects lazily on first tool call and reconnects with backoff
  (0.5 s → 8 s) if Revit restarts; while disconnected every tool returns
  `BRIDGE_DISCONNECTED` with remediation text ("Start Revit / load the add-in").
- `revit_health_check` reports both hops (MCP server alive; pipe/handshake state;
  Revit version; permission mode) and is safe to poll.

## Versioning

`protocolVersion` gates the handshake (mismatch → `helloError:PROTOCOL_MISMATCH`).
Frames use additive evolution: unknown JSON properties are ignored; breaking changes
bump the version and the pipe name suffix (`.v2`).
