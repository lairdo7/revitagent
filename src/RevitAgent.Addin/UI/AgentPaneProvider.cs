using System;
using Autodesk.Revit.UI;

namespace RevitAgent.Addin.UI
{
    /// <summary>Registers the WPF pane with Revit's docking framework.</summary>
    public sealed class AgentPaneProvider : IDockablePaneProvider
    {
        public static readonly DockablePaneId PaneId =
            new DockablePaneId(new Guid("7f1c1a7e-3a44-4b0e-9d2e-5a4f8f6e0c21"));

        private readonly AgentPaneView _view;

        public AgentPaneProvider(AgentPaneView view) => _view = view;

        public void SetupDockablePane(DockablePaneProviderData data)
        {
            data.FrameworkElement = _view;
            data.InitialState = new DockablePaneState
            {
                DockPosition = DockPosition.Tabbed,
                TabBehind = DockablePanes.BuiltInDockablePanes.ProjectBrowser,
            };
        }
    }
}
