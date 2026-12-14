using System.Xml.Linq;
using SrvSurvey.Desktop.Tests.Infrastructure;

namespace SrvSurvey.Desktop.Tests.Coverage;

/// <summary>Verifies structural XAML invariants (binding null-safety and overlay typography/icon scaling) without asserting prose or pixel literals.</summary>
[Trait("Category", "SourceContract")]
public sealed class MarkupSafetyContractTests
{
    private static readonly string[] TypographyRoles =
    [
        "type-header",
        "type-title",
        "type-value",
        "type-body",
        "type-detail",
        "type-caption",
        "type-icon",
    ];

    private static readonly string[] CustomOverlayIconControls =
    [
        "BiologyRewardBandControl",
        "CanonnLogoControl",
        "DirectionalChevronControl",
        "GuardianArtifactGlyphControl",
    ];

    [Fact]
    public void OverlayPreviewBindsProgressBarsToANonNullableValue()
    {
        string markup = ReadDesktopMarkup("OverlayPositionPreviewWindow.axaml");

        Assert.Contains("Value=\"{Binding ProgressValue}\"", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Value=\"{Binding Progress}\"", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void JourneyDetailsDoNotDereferenceANullSelection()
    {
        string markup = ReadDesktopMarkup(Path.Combine("Views", "JourneysView.axaml"));

        Assert.Contains("{Binding SelectedSystemName}", markup);
        Assert.Contains("{Binding SelectedSystemAddressText}", markup);
        Assert.DoesNotContain("{Binding SelectedSystem.Name}", markup);
        Assert.DoesNotContain("{Binding SelectedSystem.Address", markup);
    }

    [Fact]
    public void OptionalSystemIdentitiesAvoidNullableIntermediateBindings()
    {
        string[] values = new[]
        {
            Load("Views", "SearchView.axaml"),
            Load("Views", "TravelView.axaml"),
            Load("Views", "CarrierRoutesView.axaml"),
            Load("Views", "BoxelView.axaml"),
            Load(null, "RouteWindow.axaml"),
        }
            .SelectMany(document =>
                document.Descendants().SelectMany(element => element.Attributes()).Select(a => a.Value)
            )
            .ToArray();

        Assert.DoesNotContain(
            values,
            value =>
                value.Contains("NextHop.SystemAddress", StringComparison.Ordinal)
                || value.Contains("SelectedCenterSystem.SystemAddress", StringComparison.Ordinal)
                || value.Contains("ParentBoxel.", StringComparison.Ordinal)
                || value.Contains("PreviousSiblingBoxel.", StringComparison.Ordinal)
                || value.Contains("CurrentHierarchyBoxel.", StringComparison.Ordinal)
                || value.Contains("NextSiblingBoxel.", StringComparison.Ordinal)
        );
        Assert.Contains("{Binding Search.CenterSystemAddress}", values);
        Assert.Contains("{Binding Route.NextHopSystemAddress}", values);
        Assert.Contains("{Binding Workspace.NextHopSystemAddress}", values);
    }

    [Fact]
    public void EveryOverlayTextHasOneIndependentTypographyRole()
    {
        string desktop = Path.Combine(TestRepositoryRoot.Find(), "src", "SrvSurvey.Desktop");

        foreach (string path in GetTypographyPresentationPaths(desktop))
        {
            var document = XDocument.Load(path);
            foreach (XElement text in document.Descendants().Where(element => element.Name.LocalName == "TextBlock"))
            {
                bool isInsideIconHost = text.Ancestors()
                    .Any(candidate =>
                        candidate.Name.LocalName == "LayoutTransformControl"
                        && (candidate.Attribute("Classes")?.Value.Split(' ') ?? []).Contains("type-icon")
                    );
                string[] classes =
                    text.Attribute("Classes")?.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
                Assert.Equal(isInsideIconHost ? 0 : 1, classes.Count(TypographyRoles.Contains));
            }
        }
    }

    [Fact]
    public void OverlayBadgesAndDrawnGlyphsParticipateInIconScaling()
    {
        string desktop = Path.Combine(TestRepositoryRoot.Find(), "src", "SrvSurvey.Desktop");

        foreach (string path in GetTypographyPresentationPaths(desktop))
        {
            var document = XDocument.Load(path);
            XElement[] badges = document
                .Descendants()
                .Where(element =>
                    element.Name.LocalName == "Border"
                    && (element.Attribute("Classes")?.Value.Split(' ') ?? []).Contains("badge")
                )
                .ToArray();
            Assert.All(badges, AssertOwnedByIconScaleHost);

            XElement[] customIcons = document
                .Descendants()
                .Where(element => CustomOverlayIconControls.Contains(element.Name.LocalName, StringComparer.Ordinal))
                .ToArray();
            Assert.All(customIcons, AssertOwnedByIconScaleHost);
        }
    }

    private static void AssertOwnedByIconScaleHost(XElement element)
    {
        XElement? host = element
            .AncestorsAndSelf()
            .FirstOrDefault(candidate =>
                candidate.Name.LocalName == "LayoutTransformControl"
                && (candidate.Attribute("Classes")?.Value.Split(' ') ?? []).Contains("type-icon")
            );
        Assert.NotNull(host);
    }

    private static IEnumerable<string> GetTypographyPresentationPaths(string desktop)
    {
        foreach (string path in Directory.GetFiles(desktop, "*OverlayPresentation.axaml"))
        {
            yield return path;
        }

        yield return Path.Combine(desktop, "Controls", "RouteBioTargetRow.axaml");
    }

    private static string ReadDesktopMarkup(string fileName) =>
        File.ReadAllText(Path.Combine(TestRepositoryRoot.Find(), "src", "SrvSurvey.Desktop", fileName));

    private static XDocument Load(string? subdirectory, string fileName)
    {
        string desktop = Path.Combine(TestRepositoryRoot.Find(), "src", "SrvSurvey.Desktop");
        string path = subdirectory is null
            ? Path.Combine(desktop, fileName)
            : Path.Combine(desktop, subdirectory, fileName);
        return XDocument.Load(path);
    }
}
