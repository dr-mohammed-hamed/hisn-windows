using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hisn.Core.Models;
using Hisn.Core.Security;
using Microsoft.Win32;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace Hisn.UI.Services;

public static class SelfControlKeyDialogHelper
{
    public static (bool Ok, string? Content, string? ErrorKey) ReadKeyFileSafely(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return (false, null, "KeyFileInvalidError");
        }

        try
        {
            var info = new FileInfo(filePath);
            if (info.Length <= 0 || info.Length > SelfControlKeyFormat.MaxFileSizeBytes)
            {
                return (false, null, "KeyFileInvalidError");
            }

            var content = File.ReadAllText(filePath, Encoding.UTF8);
            if (!SelfControlKeyFormat.TryParse(content, out var parsed, out _) || parsed is null)
            {
                return (false, null, "KeyFileInvalidError");
            }

            CryptographicOperations.ZeroMemory(parsed.SecretBytes);
            return (true, content, null);
        }
        catch
        {
            return (false, null, "KeyFileInvalidError");
        }
    }

    public static async Task<(bool Confirmed, string? KeyFileContent)> ShowKeyFileAuthorizationDialogAsync(
        IContentDialogService dialogService,
        LocalizationService loc,
        string headerKey,
        string message,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(loc);

        var flowDirection = loc.CurrentLanguage == SupportedLanguage.Arabic
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

        string? selectedContent = null;

        var dialog = new ContentDialog
        {
            Title = loc.GetString(headerKey),
            PrimaryButtonText = loc.GetString("BtnVerifyAndContinue"),
            CloseButtonText = loc.GetString("BtnCancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
            FlowDirection = flowDirection
        };

        var panel = new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 4),
            FlowDirection = flowDirection
        };

        var messageText = new System.Windows.Controls.TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(messageText);

        var statusBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = false,
            Margin = new Thickness(0, 0, 0, 12)
        };

        var dropBorder = new Border
        {
            AllowDrop = true,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(16, 14, 16, 14),
            Margin = new Thickness(0, 0, 0, 12),
            BorderBrush = Application.Current?.TryFindResource("ControlStrokeColorDefaultBrush") as Brush ?? SystemColors.ActiveBorderBrush,
            Background = Application.Current?.TryFindResource("CardBackgroundFillColorDefaultBrush") as Brush ?? Brushes.Transparent
        };

        var dropStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var fileNameText = new System.Windows.Controls.TextBlock
        {
            Text = loc.GetString("KeyFileDragDropHint"),
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10)
        };
        dropStack.Children.Add(fileNameText);

        void ApplySelectedFile(string path)
        {
            var (ok, content, errKey) = ReadKeyFileSafely(path);
            if (!ok || content is null)
            {
                selectedContent = null;
                dialog.IsPrimaryButtonEnabled = false;
                statusBar.Severity = InfoBarSeverity.Error;
                statusBar.Message = loc.GetString(errKey ?? "KeyFileInvalidError");
                statusBar.IsOpen = true;
                return;
            }

            selectedContent = content;
            dialog.IsPrimaryButtonEnabled = true;
            fileNameText.Text = Path.GetFileName(path);
            statusBar.Severity = InfoBarSeverity.Success;
            statusBar.Message = Path.GetFileName(path);
            statusBar.IsOpen = true;
        }

        dropBorder.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        };

        dropBorder.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                ApplySelectedFile(files[0]);
            }
        };

        var chooseButton = new Wpf.Ui.Controls.Button
        {
            Content = loc.GetString("BtnChooseKeyFile"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Appearance = ControlAppearance.Secondary
        };
        chooseButton.Click += (_, _) =>
        {
            var picker = new OpenFileDialog
            {
                Filter = loc.GetString("KeyFileDialogFilter"),
                CheckFileExists = true,
                Multiselect = false
            };

            if (picker.ShowDialog() == true)
            {
                ApplySelectedFile(picker.FileName);
            }
        };

        dropStack.Children.Add(chooseButton);
        dropBorder.Child = dropStack;
        panel.Children.Add(dropBorder);
        panel.Children.Add(statusBar);

        dialog.Content = panel;

        var result = await dialogService.ShowAsync(dialog, ct).ConfigureAwait(true);
        return result == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(selectedContent)
            ? (true, selectedContent)
            : (false, null);
    }

    public static async Task<(bool Confirmed, SelfControlLockMode Mode, string? KeyFileContent)> ShowActivateLockWizardAsync(
        IContentDialogService dialogService,
        LocalizationService loc,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(loc);

        var flowDirection = loc.CurrentLanguage == SupportedLanguage.Arabic
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

        var step1Dialog = new ContentDialog
        {
            Title = loc.GetString("WizardActivateTitle"),
            PrimaryButtonText = loc.GetString("BtnVerifyAndContinue"),
            CloseButtonText = loc.GetString("BtnCancel"),
            DefaultButton = ContentDialogButton.Primary,
            FlowDirection = flowDirection
        };

        var panel = new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 4),
            FlowDirection = flowDirection
        };

        var keyFileRadio = new RadioButton
        {
            Content = new System.Windows.Controls.TextBlock
            {
                Text = loc.GetString("WizardOptionKeyFileTitle"),
                TextWrapping = TextWrapping.Wrap
            },
            IsChecked = true,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        };
        var keyFileDesc = new System.Windows.Controls.TextBlock
        {
            Text = loc.GetString("WizardOptionKeyFileDesc"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24, 0, 24, 12),
            Opacity = 0.85
        };

        var keylessRadio = new RadioButton
        {
            Content = new System.Windows.Controls.TextBlock
            {
                Text = loc.GetString("WizardOptionKeylessTitle"),
                TextWrapping = TextWrapping.Wrap
            },
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        };
        var keylessDesc = new System.Windows.Controls.TextBlock
        {
            Text = loc.GetString("WizardOptionKeylessDesc"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24, 0, 24, 8),
            Opacity = 0.85
        };

        var keylessConfirmCheck = new CheckBox
        {
            Content = new System.Windows.Controls.TextBlock
            {
                Text = loc.GetString("WizardKeylessConfirmCheck"),
                TextWrapping = TextWrapping.Wrap
            },
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(24, 0, 24, 8)
        };

        void RefreshPrimaryButton()
        {
            var isKeyless = keylessRadio.IsChecked == true;
            keylessConfirmCheck.Visibility = isKeyless ? Visibility.Visible : Visibility.Collapsed;
            step1Dialog.IsPrimaryButtonEnabled = !isKeyless || keylessConfirmCheck.IsChecked == true;
        }

        keyFileRadio.Checked += (_, _) => RefreshPrimaryButton();
        keylessRadio.Checked += (_, _) => RefreshPrimaryButton();
        keylessConfirmCheck.Checked += (_, _) => RefreshPrimaryButton();
        keylessConfirmCheck.Unchecked += (_, _) => RefreshPrimaryButton();

        panel.Children.Add(keyFileRadio);
        panel.Children.Add(keyFileDesc);
        panel.Children.Add(keylessRadio);
        panel.Children.Add(keylessDesc);
        panel.Children.Add(keylessConfirmCheck);

        step1Dialog.Content = panel;
        RefreshPrimaryButton();

        var step1Result = await dialogService.ShowAsync(step1Dialog, ct).ConfigureAwait(true);
        if (step1Result != ContentDialogResult.Primary)
        {
            return (false, SelfControlLockMode.Off, null);
        }

        if (keylessRadio.IsChecked == true)
        {
            return (true, SelfControlLockMode.KeylessEmergencyOnly, null);
        }

        var (keyOk, keyContent) = await ShowCreateAndVerifyNewKeyDialogAsync(dialogService, loc, ct).ConfigureAwait(true);
        return keyOk && !string.IsNullOrWhiteSpace(keyContent)
            ? (true, SelfControlLockMode.KeyFile, keyContent)
            : (false, SelfControlLockMode.Off, null);
    }

    public static async Task<(bool Confirmed, string? KeyFileContent)> ShowCreateAndVerifyNewKeyDialogAsync(
        IContentDialogService dialogService,
        LocalizationService loc,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(loc);

        var (keyId, generatedContent) = SelfControlKeyFormat.CreateNewKeyFile();

        var saveDialog = new SaveFileDialog
        {
            Title = loc.GetString("WizardSaveKeyStepTitle"),
            FileName = $"hisn-key-{keyId}{SelfControlKeyFormat.FileExtension}",
            DefaultExt = SelfControlKeyFormat.FileExtension,
            Filter = loc.GetString("KeyFileDialogFilter"),
            AddExtension = true
        };

        if (saveDialog.ShowDialog() != true || string.IsNullOrWhiteSpace(saveDialog.FileName))
        {
            return (false, null);
        }

        await File.WriteAllTextAsync(saveDialog.FileName, generatedContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct).ConfigureAwait(true);

        var (verified, reselectedContent) = await ShowKeyFileAuthorizationDialogAsync(
            dialogService,
            loc,
            "WizardVerifyKeyStepTitle",
            loc.GetString("WizardVerifyKeyStepDesc"),
            ct).ConfigureAwait(true);

        if (!verified || string.IsNullOrWhiteSpace(reselectedContent))
        {
            return (false, null);
        }

        if (!SelfControlKeyFormat.ContentMatchesKeyId(reselectedContent, keyId) ||
            !string.Equals(reselectedContent.Trim(), generatedContent.Trim(), StringComparison.Ordinal))
        {
            var mismatchDialog = new ContentDialog
            {
                Title = loc.GetString("WizardVerifyKeyStepTitle"),
                Content = loc.GetString("WizardVerifyKeyMismatchError"),
                CloseButtonText = loc.GetString("BtnClose"),
                FlowDirection = loc.CurrentLanguage == SupportedLanguage.Arabic
                    ? FlowDirection.RightToLeft
                    : FlowDirection.LeftToRight
            };
            await dialogService.ShowAsync(mismatchDialog, ct).ConfigureAwait(true);
            return (false, null);
        }

        return (true, reselectedContent);
    }
}
