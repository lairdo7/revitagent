using System;
using Autodesk.Revit.UI;

namespace RevitAgent.Addin
{
    /// <summary>Revit entry point (referenced by RevitAgent.addin).</summary>
    public sealed class App : IExternalApplication
    {
        public static AddinContext? Context { get; private set; }

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                Context = AddinContext.Create(application);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                // Startup must never crash Revit; report and stay unloaded.
                TaskDialog.Show("Revit Agent",
                    "RevitAgent failed to start and is disabled for this session.\n\n" + ex.Message);
                return Result.Failed;
            }
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            Context?.Dispose();
            Context = null;
            return Result.Succeeded;
        }
    }
}
