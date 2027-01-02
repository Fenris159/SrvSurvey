using Avalonia.Controls;
using Avalonia.Interactivity;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Views;

/// <summary>Where a mining search starts and how far it reaches, shared by every Find page.</summary>
public sealed partial class MiningSearchOrigin : UserControl
{
    public MiningSearchOrigin() => InitializeComponent();

    private void Current_Click(object? sender, RoutedEventArgs e) =>
        (DataContext as MiningSearchViewModel)?.UseCurrentLocation();
}
