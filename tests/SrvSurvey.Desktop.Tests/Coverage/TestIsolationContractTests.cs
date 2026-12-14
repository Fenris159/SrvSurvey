using System.Text.RegularExpressions;

namespace SrvSurvey.Desktop.Tests.Coverage;

public sealed partial class TestIsolationContractTests
{
    [Fact]
    public void DesktopTestsDoNotConstructMainWindowViewModelWithProductionAppData()
    {
        string testRoot = Path.Combine(FindRepositoryRoot(), "tests", "SrvSurvey.Desktop.Tests");
        string[] offenders = Directory
            .EnumerateFiles(testRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => ProductionConstructorPattern().IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(testRoot, path))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(offenders);
    }

    private static string FindRepositoryRoot() => SrvSurvey.Desktop.Tests.Infrastructure.TestRepositoryRoot.Find();

    [GeneratedRegex(@"new\s+MainWindowViewModel\s*\(")]
    private static partial Regex ProductionConstructorPattern();
}
