using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Autodesk.Revit.UI;
using RevitAgent.Addin.Bridge;
using RevitAgent.Addin.Handlers;
using RevitAgent.Addin.UI;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Configuration;
using RevitAgent.Core.Logging;
using RevitAgent.Core.Planning;
using RevitAgent.Ipc;

namespace RevitAgent.Addin
{
    /// <summary>
    /// Composition root for the add-in (explicit wiring instead of a DI container —
    /// ADR-001 D10). Owns every singleton and the shutdown order.
    /// </summary>
    public sealed class AddinContext : IDisposable
    {
        public static string AddinVersion =>
            Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

        private readonly FileAgentLogger _logger;
        private readonly SecretStore _secrets;
        private readonly BridgePipeServer _pipeServer;
        private readonly ExternalEvent _externalEvent;
        private readonly AgentPaneView _view;

        public AgentConfig Config { get; }
        public PermissionMode EffectiveMode { get; }
        public PlanStore Plans { get; }
        public IAuditLogger Audit { get; }

        private AddinContext(FileAgentLogger logger, SecretStore secrets, BridgePipeServer pipeServer,
            ExternalEvent externalEvent, AgentPaneView view, AgentConfig config,
            PermissionMode mode, PlanStore plans, IAuditLogger audit)
        {
            _logger = logger;
            _secrets = secrets;
            _pipeServer = pipeServer;
            _externalEvent = externalEvent;
            _view = view;
            Config = config;
            EffectiveMode = mode;
            Plans = plans;
            Audit = audit;
        }

        public static AddinContext Create(UIControlledApplication application)
        {
            // --- Core services ---
            var bootstrapLogger = new FileAgentLogger(DefaultDataDir("logs"), "addin");
            var loaded = new ConfigLoader(bootstrapLogger).Load();
            var config = loaded.Effective;
            var dataDir = config.DataDirectory ?? DefaultDataDir(null);
            var logger = new FileAgentLogger(Path.Combine(dataDir, "logs"), "addin", config.LogLevel);
            var audit = new FileAuditLogger(dataDir);
            var plans = new PlanStore();
            var mode = config.PermissionMode;
            var machineCeiling = loaded.MachineCeiling?.PermissionMode ?? config.PermissionMode;

            // --- UI (must exist before the pane registration below) ---
            AgentPaneViewModel? viewModel = null;
            PlanStore plansRef = plans;
            IAuditLogger auditRef = audit;
            viewModel = new AgentPaneViewModel(
                approve: planId =>
                {
                    if (plansRef.Approve(planId, Environment.UserName))
                        auditRef.Append(new AuditRecord
                        {
                            Tool = "ui",
                            EventKind = "approved",
                            PlanId = planId,
                            ApprovedBy = Environment.UserName,
                            Result = "ok",
                        });
                },
                reject: planId =>
                {
                    if (plansRef.Reject(planId))
                        auditRef.Append(new AuditRecord
                        {
                            Tool = "ui",
                            EventKind = "rejected",
                            PlanId = planId,
                            Result = "ok",
                        });
                });
            var view = new AgentPaneView(viewModel);
            application.RegisterDockablePane(AgentPaneProvider.PaneId, "Revit Agent", new AgentPaneProvider(view));
            BuildRibbon(application);

            // --- Command pipeline ---
            var handlers = new List<IBridgeCommandHandler>
            {
                new HealthCheckHandler(),
                new GetActiveDocumentHandler(),
                new GetSelectionHandler(),
                new GetPermissionStateHandler(machineCeiling),
                new GetPlanHandler(),
                new QueryElementsHandler(),
                new GetElementDetailsHandler(),
                new GetFabricationPartDetailsHandler(),
                new CompareFabricationPartsHandler(),
                new GetFieldDistributionHandler(),
                new ProposeParameterChangeHandler(),
                new ProposeFabricationFieldChangeHandler(),
                new ProposeSpoolPackageHandler(),
                new ExecutePlanHandler(),
                new RollbackLastOperationHandler(),
            };
            var queue = new CommandQueue(config.MaxQueueDepth);
            var dispatcher = new RevitCommandDispatcher(queue, handlers, config, mode, logger, audit, plans);
            var externalEvent = ExternalEvent.Create(dispatcher);

            // --- Bridge (session secret + pipe server) ---
            var secrets = new SecretStore();
            secrets.CreateNew();
            var revitVersion = application.ControlledApplication.VersionNumber;
            var sink = new BridgeRequestSink(queue, externalEvent, config, () => new PipeFrame
            {
                Type = FrameTypes.HelloOk,
                ProtocolVersion = PipeNames.ProtocolVersion,
                RevitVersion = revitVersion,
                AddinVersion = AddinVersion,
                PermissionMode = mode.ToString(),
                WritesEnabled = config.WritesEnabled,
            });
            var pipeServer = new BridgePipeServer(PipeNames.ForCurrentUser(), () => secrets.TryRead(), sink,
                message => logger.Info(message));

            // --- Plan events -> pane (marshalled) + pipe push ---
            void ToUi(Action action) => view.Dispatcher.BeginInvoke(action);
            plans.PlanRegistered += plan => ToUi(() => viewModel!.OnPlanRegistered(plan));
            plans.PlanStateChanged += plan =>
            {
                ToUi(() => viewModel!.OnPlanStateChanged(plan));
                _ = pipeServer.PushEventAsync("planStateChanged",
                    new { planId = plan.PlanId, state = plan.State.ToString() });
            };

            pipeServer.Start();
            logger.Info($"RevitAgent {AddinVersion} started. Revit {revitVersion}, mode {mode}, " +
                        $"writesEnabled={config.WritesEnabled}, pipe {PipeNames.ForCurrentUser()}.");

            return new AddinContext(logger, secrets, pipeServer, externalEvent, view, config, mode, plans, audit);
        }

        private static void BuildRibbon(UIControlledApplication application)
        {
            const string tabName = "Revit Agent";
            try { application.CreateRibbonTab(tabName); }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { /* tab already exists */ }

            var panel = application.CreateRibbonPanel(tabName, "Agent");
            var assemblyPath = Assembly.GetExecutingAssembly().Location;
            var button = (PushButton)panel.AddItem(new PushButtonData(
                "RevitAgent.ShowPane",
                "Approval\nPane",
                assemblyPath,
                typeof(Commands.ShowPaneCommand).FullName));
            button.ToolTip = "Open the Revit Agent approval pane.";
            button.LongDescription =
                "Review, approve or reject model-change plans proposed by the connected AI agent. " +
                "Nothing changes in the model until you approve it here.";

            // Ribbon icons load from PNGs beside the assembly; a missing file must degrade
            // to a blank button, never fail startup.
            var resourceDir = Path.Combine(Path.GetDirectoryName(assemblyPath)!, "Resources");
            var large = Path.Combine(resourceDir, "RevitAgent32.png");
            var small = Path.Combine(resourceDir, "RevitAgent16.png");
            try
            {
                if (File.Exists(large))
                    button.LargeImage = new System.Windows.Media.Imaging.BitmapImage(new Uri(large));
                if (File.Exists(small))
                    button.Image = new System.Windows.Media.Imaging.BitmapImage(new Uri(small));
            }
            catch (Exception)
            {
                // Corrupt/locked image file — keep the text-only button.
            }
        }

        private static string DefaultDataDir(string? sub)
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevitAgent");
            return sub == null ? root : Path.Combine(root, sub);
        }

        public void Dispose()
        {
            try { _pipeServer.Dispose(); } catch (Exception ex) { _logger.Error("Pipe server shutdown failed", ex); }
            _secrets.Delete();
            try { _externalEvent.Dispose(); } catch (Exception ex) { _logger.Error("ExternalEvent dispose failed", ex); }
            _logger.Info("RevitAgent stopped.");
            _logger.Dispose();
        }
    }
}
