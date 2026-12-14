using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Tests.Presentation;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class MiningIconTests
{
    [AvaloniaFact]
    public void PowerStateAndStationArtworkLoads()
    {
        string[] kinds =
        [
            "Stronghold",
            "Fortified",
            "Exploited",
            "Unoccupied",
            "Expansion",
            "Contested",
            "Planet",
            "RingIcy",
            "RingRocky",
            "RingMetallic",
            "RingMetalRich",
            "Hotspot",
            "ReservePristine",
            "ReserveMajor",
            "ReserveUnknown",
            "Coriolis",
            "Orbis",
            "Ocellus",
            "Asteroid",
            "SurfacePort",
            "Settlement",
            "Outpost",
        ];
        MiningIcon[] icons = kinds
            .Select(kind => new MiningIcon
            {
                Kind = kind,
                Accent = "Archon Delaine",
                Width = 16,
                Height = 16,
            })
            .ToArray();
        var panel = new WrapPanel();
        foreach (MiningIcon icon in icons)
        {
            panel.Children.Add(icon);
        }
        var window = new Window
        {
            Content = panel,
            Width = 400,
            Height = 200,
        };
        try
        {
            window.Show();
            Assert.All(icons, icon => Assert.True(icon.Bounds.Width > 0));
        }
        finally
        {
            window.Close();
        }
    }
}
