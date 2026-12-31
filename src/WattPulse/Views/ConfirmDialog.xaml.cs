using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using WattPulse.Services;

namespace WattPulse.Views;

public partial class ConfirmDialog : Window
{
    public MessageBoxResult Choice { get; private set; } = MessageBoxResult.Cancel;

    public ConfirmDialog(
        Window? owner,
        string title,
        string headline,
        string body,
        string saveText,
        string discardText,
        string cancelText)
    {
        InitializeComponent();

        if (owner is { IsLoaded: true })
        {
            Owner = owner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        Title = title;
        HeadlineText.Text = headline;
        BodyText.Text = body;
        SaveButton.Content = saveText;
        DiscardButton.Content = discardText;
        CancelButton.Content = cancelText;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Interop.ApplyWindows11DarkTitleBar(hwnd);
        };
    }

    public static MessageBoxResult ShowUnsavedChanges(Window owner, string language)
    {
        var dialog = new ConfirmDialog(
            owner,
            LocalizationService.T("SettingsTitle", language),
            LocalizationService.T("SettingsUnsavedTitle", language),
            LocalizationService.T("SettingsUnsavedPrompt", language),
            LocalizationService.T("SettingsSave", language),
            LocalizationService.T("SettingsDiscard", language),
            LocalizationService.T("SettingsCancel", language));
        dialog.ShowDialog();
        return dialog.Choice;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        Choice = MessageBoxResult.Yes;
        Close();
    }

    private void OnDiscardClick(object sender, RoutedEventArgs e)
    {
        Choice = MessageBoxResult.No;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Choice = MessageBoxResult.Cancel;
        Close();
    }

    private void OnDialogKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Choice = MessageBoxResult.Cancel;
            Close();
            e.Handled = true;
        }
    }
}
