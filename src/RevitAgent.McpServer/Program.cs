using System;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RevitAgent.Core.Configuration;
using RevitAgent.Core.Logging;
using RevitAgent.Ipc;
using RevitAgent.McpServer;
using RevitAgent.McpServer.Tools;

var builder = Host.CreateApplicationBuilder(args);

// stdout belongs to the MCP stdio transport — all logging goes to stderr + file.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

var fileLogger = new FileAgentLogger(
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevitAgent", "logs"),
    "mcp-server");
var loaded = new ConfigLoader(fileLogger).Load();

builder.Services.AddSingleton<IAgentLogger>(fileLogger);
builder.Services.AddSingleton(loaded);
builder.Services.AddSingleton(loaded.Effective);
builder.Services.AddSingleton(new SecretStore());
builder.Services.AddSingleton(sp => new BridgeClient(
    PipeNames.ForCurrentUser(),
    sp.GetRequiredService<SecretStore>(),
    "RevitAgent.McpServer/" + BridgeService.Version,
    // Use the captured logger, NOT sp.GetRequiredService — DropConnection can fire
    // during host disposal, when resolving from the provider throws ObjectDisposed.
    msg => fileLogger.Info(msg)));
builder.Services.AddSingleton<BridgeService>();

builder.Services
    .AddMcpServer(o => o.ServerInfo = new() { Name = "revit-agent", Version = BridgeService.Version })
    .WithStdioServerTransport()
    .WithTools<RevitInspectionTools>()
    .WithTools<RevitChangeTools>();

fileLogger.Info($"RevitAgent MCP server {BridgeService.Version} starting (pipe {PipeNames.ForCurrentUser()}).");
await builder.Build().RunAsync();
