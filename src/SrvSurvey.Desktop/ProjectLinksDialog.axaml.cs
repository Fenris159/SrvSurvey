using Avalonia.Controls;
using Avalonia.Interactivity;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop;

public sealed partial class ProjectLinksDialog : Window
{
    public ProjectLinksDialog() => InitializeComponent();

    internal ProjectLinksDialog(ProjectLinksEditor editor)
        : this()
    {
        DataContext = editor;
        Closing += (_, args) => args.Cancel = editor.Busy;
    }

    private ProjectLinksEditor Editor => (ProjectLinksEditor)DataContext!;

    private async void Search_Click(object? sender, RoutedEventArgs args) =>
        await Editor.SearchAsync(Search.Text?.Trim() ?? string.Empty);

    private void Add_Click(object? sender, RoutedEventArgs args)
    {
        Editor.Add(Available.SelectedItem as ColonizationCarrierChoice, Commander.Text?.Trim() ?? string.Empty);
        Commander.Clear();
    }

    private void Remove_Click(object? sender, RoutedEventArgs args) => Editor.Remove((sender as Button)?.DataContext);

    private void Cancel_Click(object? sender, RoutedEventArgs args) => Close();

    private async void Save_Click(object? sender, RoutedEventArgs args)
    {
        Editor.Busy = true;
        bool saved = await Editor.Owner.SaveProjectLinksAsync(Editor);
        Editor.Busy = false;
        if (saved)
        {
            Close();
        }
    }
}
