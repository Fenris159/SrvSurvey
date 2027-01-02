using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Controls;
using SrvSurvey.Desktop.Input;
using SrvSurvey.Desktop.Platform.Overlay;
using SrvSurvey.Desktop.Tests.Infrastructure;
using SrvSurvey.Desktop.Tests.ViewModels;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Tests.Presentation;

/// <summary>Checks the red glow and the notice that explain why hotkeys do nothing while key chords are off.</summary>
[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class KeyChordsNoticePresentationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"SrvSurvey-key-chords-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Every page with hotkey boxes warns while key chords are off and clears as soon as they are on.</summary>
    [AvaloniaTheory]
    [InlineData("overlay visibility", 2)]
    [InlineData("overlay shortcuts", 1)]
    [InlineData("surface mining overlays", 2)]
    [InlineData("colonization overlays", 1)]
    [InlineData("input settings", 1)]
    [InlineData("mining settings", 1)]
    public void HotkeyBoxesAndTheirPanelsWarnOnlyWhileKeyChordsAreOff(string page, int panels)
    {
        using MainWindowViewModel model = CreateModel(OverlayHostKind.Windows);
        Control view = CreatePage(page, model);
        var window = new Window
        {
            Width = 1100,
            Height = 800,
            Content = view,
        };
        window.Classes.Add("app-window");
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            AssertWarning(view, panels, expected: true);

            model.InputSettings.KeyboardEnabled = true;
            HeadlessLayout.Flush(window);
            AssertWarning(view, panels, expected: false);

            model.InputSettings.KeyboardEnabled = false;
            HeadlessLayout.Flush(window);
            AssertWarning(view, panels, expected: true);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A Mac cannot turn key chords on, so asking for that would be a warning nobody can clear.</summary>
    [AvaloniaFact]
    public void NothingWarnsWhereKeyChordsCannotBeTurnedOn()
    {
        using MainWindowViewModel model = CreateModel(OverlayHostKind.Other);
        Control view = CreatePage("input settings", model);
        var window = new Window { Content = view };
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            Assert.False(model.InputSettings.KeyboardEnabled);
            AssertWarning(view, panels: 1, expected: false);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Controller and VR buttons work without key chords, so their boxes stay normal.</summary>
    [AvaloniaFact]
    public void OnlyKeyboardAndEmptyBoxesGlowAndTheyKeepGlowingWhileFocused()
    {
        var box = new ShortcutCaptureBox { Chord = "ALT F2" };
        var window = new Window { Content = box };
        window.Classes.Add("app-window");
        ShortcutCaptureBox.SetKeyChordsOff(window, true);
        try
        {
            window.Show();
            HeadlessLayout.Flush(window);
            Assert.True(Glows(box));

            box.Chord = "B4";
            Assert.False(Glows(box));
            box.Chord = VrControllerTokens.ToToken(VrControllerButton.VrRTrigger);
            Assert.False(Glows(box));
            box.Chord = string.Empty;
            Assert.True(Glows(box));

            box.Focus();
            HeadlessLayout.Flush(window);
            Assert.True(box.IsFocused);
            Assert.True(Glows(box));
        }
        finally
        {
            window.Close();
        }
    }

    private static void AssertWarning(Control view, int panels, bool expected)
    {
        ShortcutCaptureBox[] boxes = view.GetVisualDescendants()
            .OfType<ShortcutCaptureBox>()
            .Where(box => box.IsEffectivelyVisible)
            .ToArray();
        Assert.NotEmpty(boxes);
        Assert.All(boxes, box => Assert.Equal(expected, Glows(box)));

        TextBlock[] notices = view.GetVisualDescendants()
            .OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && text.Classes.Contains("key-chords-notice"))
            .ToArray();
        Assert.Equal(expected ? panels : 0, notices.Length);
        Assert.All(notices, notice => Assert.StartsWith("* ", notice.Text, StringComparison.Ordinal));
        if (expected)
        {
            Assert.All(boxes, AssertGlowHasRoom);
        }
    }

    private static bool Glows(ShortcutCaptureBox box)
    {
        Border border = BorderOf(box);
        Color danger = Assert
            .IsType<ISolidColorBrush>(Application.Current!.FindResource("RavenDangerBrush"), exactMatch: false)
            .Color;
        bool red = (border.BorderBrush as ISolidColorBrush)?.Color == danger;
        Assert.Equal(red, border.BoxShadow.Count > 0);
        return red;
    }

    /// <summary>Checks that no clipping parent cuts the glow off at the sides; scrolling may still cut it above and below.</summary>
    private static void AssertGlowHasRoom(ShortcutCaptureBox box)
    {
        const double glow = 6;
        Border border = BorderOf(box);
        foreach (Visual parent in border.GetVisualAncestors().Where(parent => parent.ClipToBounds))
        {
            double left = border.TranslatePoint(default, parent)!.Value.X;
            Assert.True(
                left >= glow && left + border.Bounds.Width + glow <= parent.Bounds.Width,
                $"{parent.GetType().Name} cuts off the glow."
            );
        }
    }

    private static Border BorderOf(ShortcutCaptureBox box) =>
        box.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_BorderElement");

    private static Control CreatePage(string page, MainWindowViewModel model)
    {
        switch (page)
        {
            case "overlay visibility":
            case "overlay shortcuts":
                var overlays = new OverlaySettingsView { DataContext = model };
                overlays.FindControl<TabControl>("GlobalOverlaySections")!.SelectedIndex =
                    page == "overlay visibility" ? 1 : 2;
                return overlays;
            case "surface mining overlays":
                return new OverlaySettingsView(OverlaySettingsCategory.MineMap) { DataContext = model };
            case "colonization overlays":
                return new OverlaySettingsView(OverlaySettingsCategory.Colonization) { DataContext = model };
            case "input settings":
                model.SettingsWorkspace.SelectedCategory = model.SettingsWorkspace.Categories.Single(category =>
                    category.Key == "input"
                );
                var settings = new SettingsView { DataContext = model };
                settings.FindControl<Expander>("ShortcutBindingsExpander")!.IsExpanded = true;
                return settings;
            default:
                model.MiningWorkspace.SelectedTab = 7;
                return new MiningView { DataContext = model };
        }
    }

    private MainWindowViewModel CreateModel(OverlayHostKind host) =>
        MainWindowViewModelTestBuilder.Create(
            null,
            builder =>
                builder.WithInputSettings(
                    new GlobalInputSettingsViewModel(
                        new GlobalInputSettingsStore(Path.Combine(directory, "ui-settings.json")),
                        OverlayPlatformCapabilities.ForHost(host),
                        MainWindowViewModelTestBuilder.OfflineControllerDeviceProvider.Instance
                    )
                )
        );
}
