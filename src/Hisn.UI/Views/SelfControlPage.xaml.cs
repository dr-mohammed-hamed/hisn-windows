using System.Windows;
using System.Windows.Controls;
using Hisn.UI.ViewModels;

namespace Hisn.UI.Views;

public partial class SelfControlPage : Page
{
    public SelfControlPage(SelfControlViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        void OnPinCleared(object? _, EventArgs __) => GuardianPinBox.Password = string.Empty;
        Loaded += (_, _) =>
        {
            viewModel.PinInputCleared -= OnPinCleared;
            viewModel.PinInputCleared += OnPinCleared;
            if (viewModel.LoadPolicyCommand.CanExecute(null))
            {
                viewModel.LoadPolicyCommand.Execute(null);
            }
        };
        Unloaded += (_, _) => viewModel.PinInputCleared -= OnPinCleared;
    }

    private void OnGuardianPinChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SelfControlViewModel vm && sender is Wpf.Ui.Controls.PasswordBox box)
        {
            vm.GuardianPinInput = box.Password;
        }
    }
}
