using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAgent.Addin.UI;

namespace RevitAgent.Addin.Commands
{
    /// <summary>Ribbon button: shows the Revit Agent approval pane.</summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public sealed class ShowPaneCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var pane = commandData.Application.GetDockablePane(AgentPaneProvider.PaneId);
            pane?.Show();
            return Result.Succeeded;
        }
    }
}
