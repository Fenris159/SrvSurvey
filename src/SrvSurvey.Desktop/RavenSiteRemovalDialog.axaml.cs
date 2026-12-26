using Avalonia.Controls;
using Avalonia.Interactivity;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop;

public sealed partial class RavenSiteRemovalDialog : Window
{
    public RavenSiteRemovalDialog() => InitializeComponent();

    public RavenSiteRemovalDialog(RavenSiteRemovalConfirmation confirmation)
        : this()
    {
        SystemText.Text = $"{confirmation.SystemName} ({confirmation.SystemAddress})";
        RemovedSites.ItemsSource = confirmation.SiteDescriptions;
        Opened += (_, _) => NoButton.Focus();
    }

    private void No_Click(object? sender, RoutedEventArgs args) => Close(false);

    private void Yes_Click(object? sender, RoutedEventArgs args) => Close(true);
}
