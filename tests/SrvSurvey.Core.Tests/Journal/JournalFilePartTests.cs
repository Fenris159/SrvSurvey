using SrvSurvey.Core.Journal;

namespace SrvSurvey.Core.Tests.Journal;

public sealed class JournalFilePartTests
{
    [Theory]
    [InlineData("Journal.2026-10-01T120000.02.log", 2, "Journal.2026-10-01T120000.01.log")]
    [InlineData("Journal.2026-10-01T120000.002.log", 2, "Journal.2026-10-01T120000.001.log")]
    [InlineData("Journal.2026-10-01T120000.100.log", 100, "Journal.2026-10-01T120000.99.log")]
    public void ContinuationsResolveThePreviousFilenameWithoutChangingItsPadding(
        string filename,
        int number,
        string previous
    )
    {
        Assert.True(
            JournalEventEnvelope.TryParse(
                $$"""{"event":"Fileheader","part":{{number}}}""",
                out JournalEventEnvelope? header,
                out _
            )
        );
        var part = JournalFilePart.Read(Path.Combine(Path.GetTempPath(), filename), header);
        Assert.NotNull(part);
        Assert.Equal(previous, Path.GetFileName(part.PreviousPath));
        Assert.Equal(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), Path.GetDirectoryName(part.PreviousPath));
    }

    [Fact]
    public void SeriesKeyNormalizesMultiPartJournalsAndDistinguishesDistinctFiles()
    {
        string directory = Path.GetTempPath();
        string part1 = Path.Combine(directory, "Journal.2026-11-17T180000.01.log");
        string part2 = Path.Combine(directory, "Journal.2026-11-17T180000.02.log");
        string nextSession = Path.Combine(directory, "Journal.2026-11-18T180000.01.log");
        string plainFile = Path.Combine(directory, "custom.log");

        Assert.Null(JournalFilePart.GetSeriesKey(null));
        Assert.Null(JournalFilePart.GetSeriesKey("   "));
        Assert.Equal(JournalFilePart.GetSeriesKey(part1), JournalFilePart.GetSeriesKey(part2));
        Assert.NotEqual(JournalFilePart.GetSeriesKey(part1), JournalFilePart.GetSeriesKey(nextSession));
        Assert.Equal(
            OperatingSystem.IsWindows() ? Path.GetFullPath(plainFile).ToUpperInvariant() : Path.GetFullPath(plainFile),
            JournalFilePart.GetSeriesKey(plainFile)
        );
        Assert.Equal(1, JournalFilePart.GetPartNumber(part1));
        Assert.Equal(2, JournalFilePart.GetPartNumber(part2));
        Assert.Null(JournalFilePart.GetPartNumber(plainFile));
        Assert.Null(JournalFilePart.GetPartNumber(null));
    }
}
