using System.Windows;
using System.Windows.Controls;
using Hisn.UI.ViewModels;

namespace Hisn.UI.Views;

public partial class SettingsPage : Page
{
    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        void OnPinsCleared(object? _, EventArgs __)
        {
            CurrentPinBox.Password = string.Empty;
            NewPinBox.Password = string.Empty;
            PausePinBox.Password = string.Empty;
            UninstallPinBox.Password = string.Empty;
        }

        Loaded += (_, _) =>
        {
            viewModel.PinInputsCleared -= OnPinsCleared;
            viewModel.PinInputsCleared += OnPinsCleared;
            if (viewModel.LoadGuardianStatusCommand.CanExecute(null))
            {
                viewModel.LoadGuardianStatusCommand.Execute(null);
            }
        };
        Unloaded += (_, _) =>
        {
            viewModel.PinInputsCleared -= OnPinsCleared;
            viewModel.StopUpdateProgressTimer();
        };
    }

    private void OnCurrentPinChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && sender is Wpf.Ui.Controls.PasswordBox box)
        {
            vm.CurrentPinInput = box.Password;
        }
    }

    private void OnNewPinChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && sender is Wpf.Ui.Controls.PasswordBox box)
        {
            vm.NewPinInput = box.Password;
        }
    }

    private void OnPausePinChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && sender is Wpf.Ui.Controls.PasswordBox box)
        {
            vm.PausePinInput = box.Password;
        }
    }

    private void OnUninstallPinChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && sender is Wpf.Ui.Controls.PasswordBox box)
        {
            vm.UninstallPinInput = box.Password;
        }
    }
}
