namespace SrvSurvey.Desktop.Tests.Infrastructure;

internal static class TestRepositoryRoot
{
    private static readonly Lazy<string> Root = new(Locate);

    public static string Find() => Root.Value;

    private static string Locate()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "SrvSurvey.slnx")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }
}
