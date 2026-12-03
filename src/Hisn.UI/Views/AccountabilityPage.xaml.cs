using System.Windows.Controls;
using Hisn.UI.ViewModels;

namespace Hisn.UI.Views;

public partial class AccountabilityPage : Page
{
    public AccountabilityPage(AccountabilityViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
