using System.Windows.Controls;
using Hisn.UI.ViewModels;

namespace Hisn.UI.Views;

public partial class HomePage : Page
{
    public HomePage(HomeViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) =>
        {
            if (viewModel.RefreshStatusCommand.CanExecute(null))
            {
                viewModel.RefreshStatusCommand.Execute(null);
            }
        };
    }
}
