namespace SrvSurvey.Desktop.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AvaloniaHeadlessTestCollection
{
    private AvaloniaHeadlessTestCollection() { }

    public const string Name = "Avalonia headless interaction";
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WaylandCaptureTestGroup
{
    private WaylandCaptureTestGroup() { }

    public const string Name = "Wayland capture static state";
}
