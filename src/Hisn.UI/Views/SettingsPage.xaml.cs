using System.Windows.Controls;
using Hisn.UI.ViewModels;

namespace Hisn.UI.Views;

public partial class SettingsPage : Page
{
    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;

        Loaded += (_, _) =>
        {
            if (viewModel.LoadGuardianStatusCommand.CanExecute(null))
            {
                viewModel.LoadGuardianStatusCommand.Execute(null);
            }
        };

        Unloaded += (_, _) =>
        {
            viewModel.StopUpdateProgressTimer();
        };
    }
}
