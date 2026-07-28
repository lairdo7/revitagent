using System.Windows.Controls;

namespace RevitAgent.Addin.UI
{
    /// <summary>Code-behind for the approval pane; all logic lives in the ViewModel.</summary>
    public partial class AgentPaneView : UserControl
    {
        public AgentPaneView(AgentPaneViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}
