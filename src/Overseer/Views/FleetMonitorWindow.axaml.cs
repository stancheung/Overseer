using Avalonia.Controls;
using Overseer.ViewModels;

namespace Overseer.Views;

public partial class FleetMonitorWindow : Window
{
    public FleetMonitorWindow()
    {
        InitializeComponent();
        Closed += (_, _) =>
        {
            if (DataContext is FleetMonitorViewModel vm)
            {
                vm.Dispose();
            }
        };
    }
}
