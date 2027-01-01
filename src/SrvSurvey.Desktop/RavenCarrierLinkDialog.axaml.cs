using Avalonia.Controls;
using Avalonia.Interactivity;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop;

public sealed partial class RavenCarrierLinkDialog : Window
{
    public RavenCarrierLinkDialog() => InitializeComponent();

    public RavenCarrierLinkDialog(string warning, IReadOnlyList<ColonizationCarrierChoice> choices)
        : this()
    {
        Warning.Text = warning;
        Carrier.ItemsSource = choices;
        Carrier.SelectedIndex = 0;
        Opened += (_, _) => CancelButton.Focus();
    }

    private void Cancel_Click(object? sender, RoutedEventArgs args) => Close();

    private void Repair_Click(object? sender, RoutedEventArgs args) => Close(Carrier.SelectedItem);
}
