using System;
using System.Text.Json;
using System.Threading.Tasks;
using RevitAgent.Contracts;
using RevitAgent.Ipc;

// Integration smoke test: talks to the LIVE Revit add-in over the bridge pipe,
// exercising the whole MVP lifecycle without Claude. Usage:
//   1. Start Revit 2026 with the RevitAgent add-in loaded and a model open.
//   2. Select one or more elements in Revit (for the propose step).
//   3. dotnet run --project tests/RevitAgent.BridgeSmokeTest
//   4. Approve the plan in the Revit Agent pane when prompted, press Enter here.

var pretty = new JsonSerializerOptions(JsonDefaults.Wire) { WriteIndented = true };
await using var client = new BridgeClient(PipeNames.ForCurrentUser(), new SecretStore(), "BridgeSmokeTest/0.1.0",
    msg => Console.WriteLine("[client] " + msg));

async Task<JsonElement?> Call(string tool, object? args, int timeoutMs = 30000)
{
    Console.WriteLine($"\n=== {tool} ===");
    var result = await client.InvokeToolAsync(tool, args, timeoutMs);
    if (result.Ok)
    {
        Console.WriteLine(result.Result == null ? "(no payload)" : JsonSerializer.Serialize(result.Result, pretty));
        return result.Result;
    }
    Console.WriteLine($"ERROR {result.Error!.Code}: {result.Error.Message}");
    return null;
}

// 1-2: connectivity + document
var health = await Call(ToolNames.HealthCheck, null);
if (health == null) return 1;
await Call(ToolNames.GetActiveDocument, null);
await Call(ToolNames.GetPermissionState, null);

// 3: selection
var selection = await Call(ToolNames.GetCurrentSelection, null);
if (selection == null) return 1;
var elements = selection.Value.GetProperty("elements");
if (elements.GetArrayLength() == 0)
{
    Console.WriteLine("\nSelect at least one element in Revit, then rerun.");
    return 1;
}
var firstId = elements[0].GetProperty("elementId").GetInt64();

// 4: inspection
await Call(ToolNames.GetElementDetails, new { elementId = firstId });
if (elements.GetArrayLength() >= 2)
{
    var secondId = elements[1].GetProperty("elementId").GetInt64();
    await Call(ToolNames.CompareFabricationParts, new { elementIdA = firstId, elementIdB = secondId });
}

// 5: query
await Call(ToolNames.QueryElements, new { selectionOnly = true, maxResults = 50 });

// 6-7: propose a harmless change (Comments) and show the dry run
var stamp = $"RevitAgent smoke test {DateTime.Now:HH:mm:ss}";
var plan = await Call(ToolNames.ProposeParameterChange, new
{
    target = new { useCurrentSelection = true },
    parameter = new { builtInParameter = "ALL_MODEL_INSTANCE_COMMENTS" },
    newValue = new { kind = "string", value = stamp },
    description = "Smoke test: set Comments on the selected elements",
}, 60000);
if (plan == null) return 1;
var planId = plan.Value.GetProperty("planId").GetString()!;

// 8: human approval in the Revit pane
Console.WriteLine($"\n>>> Approve plan {planId[..8]}… in the Revit Agent pane, then press Enter. (Enter without approving tests the refusal path.)");
Console.ReadLine();

// 9-11: execute, which validates and reports
var report = await Call(ToolNames.ExecuteApprovedPlan, new { planId }, 120000);
if (report == null)
{
    Console.WriteLine("Execution refused — expected if you did not approve. Rerun and approve to complete the test.");
    return 2;
}

// 12: build the rollback plan (requires its own approval + execution)
var rollback = await Call(ToolNames.RollbackLastOperation, null, 60000);
if (rollback != null)
{
    var rollbackId = rollback.Value.GetProperty("planId").GetString()!;
    Console.WriteLine($"\n>>> Approve ROLLBACK plan {rollbackId[..8]}… in the pane, then press Enter to restore the original values.");
    Console.ReadLine();
    await Call(ToolNames.ExecuteApprovedPlan, new { planId = rollbackId }, 120000);
}

Console.WriteLine("\nSmoke test complete.");
return 0;
