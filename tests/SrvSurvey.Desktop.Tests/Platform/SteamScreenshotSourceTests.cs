using System.Globalization;
using SrvSurvey.Desktop.Platform;

namespace SrvSurvey.Desktop.Tests.Platform;

public sealed partial class SteamScreenshotSourceTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"SrvSurvey-steam-shots-{Guid.NewGuid():N}");

    [Theory]
    [InlineData("Steam")]
    [InlineData(".local/share/Steam")]
    [InlineData(".var/app/com.valvesoftware.Steam/.local/share/Steam")]
    public void DetectionUsesTheMostRecentSteamAccountInsteadOfAnotherAccountsScreenshots(string relativeRoot)
    {
        string root = Path.Combine(directory, relativeRoot.Replace('/', Path.DirectorySeparatorChar));
        string expected = CreateAccount(root, "42");
        CreateAccount(root, "99");
        Directory.CreateDirectory(Path.Combine(root, "config"));
        File.WriteAllText(
            Path.Combine(root, "config", "loginusers.vdf"),
            "\"users\" { \"76561197960265770\" { \"MostRecent\" \"1\" } \"76561197960265827\" { \"MostRecent\" \"0\" } }"
        );

        Assert.Equal(expected, new SteamScreenshotSource([root]).FindFolder(null));
    }

    [Fact]
    public void AmbiguousAccountsAreNotCombinedAndAMissingScreenshotFolderCanBeDetected()
    {
        string root = Path.Combine(directory, "Steam");
        string expected = CreateAccount(root, "42");
        Directory.Delete(expected, true);
        var source = new SteamScreenshotSource([root]);
        Assert.Equal(expected, source.FindFolder(null));

        CreateAccount(root, "99");
        Assert.Null(source.FindFolder(null));
    }

    [Fact]
    public void AProtonJournalSelectsItsSteamInstallationBeforeFallbackRoots()
    {
        string root = Path.Combine(directory, "custom-Steam");
        string expected = CreateAccount(root, "42");
        string journal = Path.Combine(
            root,
            "steamapps",
            "compatdata",
            "359320",
            "pfx",
            "drive_c",
            "users",
            "steamuser",
            "Saved Games",
            "Frontier Developments",
            "Elite Dangerous"
        );
        string fallback = Path.Combine(directory, "other-Steam");
        CreateAccount(fallback, "99");

        Assert.Equal(expected, new SteamScreenshotSource([fallback]).FindFolder(journal));
        Assert.Null(new SteamScreenshotSource([Path.Combine(directory, "not-installed")]).FindFolder(null));
    }

    [Fact]
    public async Task ATruncatedSteamIndexFallsBackToCaptureNamesAndAnotherGamesFolderIsRejected()
    {
        string root = Path.Combine(directory, "Steam");
        string folder = CreateAccount(root, "42");
        string journals = CreateJournal();
        await File.WriteAllBytesAsync(Path.Combine(folder, "19700101050653_1.jpg"), [1]);
        await File.WriteAllTextAsync(IndexPath(folder), "\"screenshots\" { \"359320\" {");
        var source = new SteamScreenshotSource([], TimeZoneInfo.Utc);

        SteamScreenshotBatch fallback = await source.ReadAsync(folder, journals, "F123", CancellationToken.None);
        Assert.Equal("Sol", Assert.Single(fallback.Captures).Entry.Payload.GetProperty("System").GetString());
        Assert.Single(fallback.Warnings);

        string anotherGame = Path.Combine(root, "userdata", "42", "760", "remote", "123", "screenshots");
        Directory.CreateDirectory(anotherGame);
        await File.WriteAllBytesAsync(Path.Combine(anotherGame, "19700101050653_1.jpg"), [1]);
        SteamScreenshotBatch rejected = await source.ReadAsync(anotherGame, journals, "F123", CancellationToken.None);
        Assert.Empty(rejected.Captures);
        Assert.Single(rejected.Warnings);
        Assert.True(File.Exists(Path.Combine(anotherGame, "19700101050653_1.jpg")));
    }

    [Theory]
    [InlineData("Planet", "Earth")]
    [InlineData("Station", "Sylvester Dock")]
    public async Task CaptureTimesUseTheJournalCommanderAndLocationAndExcludeOtherGamesAndUnsafePaths(
        string bodyType,
        string bodyName
    )
    {
        string folder = CreateAccount(Path.Combine(directory, "Steam"), "42");
        string journals = CreateJournal(bodyType, bodyName);
        await File.WriteAllBytesAsync(Path.Combine(folder, "first.jpg"), [1]);
        await File.WriteAllBytesAsync(Path.Combine(folder, "second.jpg"), [1]);
        await File.WriteAllBytesAsync(Path.Combine(folder, "other.jpg"), [1]);
        await File.WriteAllBytesAsync(
            Path.Combine(Directory.GetParent(folder)!.Parent!.Parent!.FullName, "outside.jpg"),
            [1]
        );
        await File.WriteAllTextAsync(
            IndexPath(folder),
            """
            "screenshots" {
              "359320" {
                "0" { "filename" "359320/screenshots/first.jpg" "creation" "18413" }
                "1" { "filename" "359320/screenshots/second.jpg" "creation" "18500" }
                "2" { "filename" "359320/screenshots/other.jpg" "creation" "18550" }
                "3" { "filename" "../outside.jpg" "creation" "18413" }
              }
              "123" { "0" { "filename" "359320/screenshots/other.jpg" "creation" "18413" } }
            }
            """
        );

        SteamScreenshotBatch batch = await new SteamScreenshotSource([], TimeZoneInfo.Utc).ReadAsync(
            folder,
            journals,
            "F123",
            CancellationToken.None
        );

        Assert.Empty(batch.Warnings);
        Assert.Collection(
            batch.Captures,
            first =>
            {
                Assert.Equal("Test", first.CommanderName);
                Assert.Equal("Sol", first.Entry.Payload.GetProperty("System").GetString());
                Assert.Equal(bodyName, first.Entry.Payload.GetProperty("Body").GetString());
                Assert.Equal(
                    DateTimeOffset.Parse("1970-01-01T05:06:53Z", CultureInfo.InvariantCulture),
                    first.Entry.Timestamp
                );
            },
            second =>
            {
                Assert.Equal("Lave", second.Entry.Payload.GetProperty("System").GetString());
                Assert.False(second.Entry.Payload.TryGetProperty("Body", out _));
            }
        );
    }

    [Fact]
    public async Task NewFilesCanBeMatchedBeforeSteamWritesItsIndexButUnmatchedAndMenuCapturesAreRetained()
    {
        string folder = CreateAccount(Path.Combine(directory, "Steam"), "42");
        string journals = CreateJournal();
        foreach (
            string name in new[]
            {
                "19700101050653_1.jpg",
                "19700101051000_1.jpg",
                "19691231000000_1.jpg",
                "unknown.jpg",
            }
        )
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, name), [1]);
        }
        var source = new SteamScreenshotSource([], TimeZoneInfo.Utc);

        SteamScreenshotBatch batch = await source.ReadAsync(folder, journals, "F123", CancellationToken.None);

        Assert.Equal("Sol", Assert.Single(batch.Captures).Entry.Payload.GetProperty("System").GetString());
        Assert.Equal(4, Directory.GetFiles(folder, "*.jpg").Length);
    }

    [Fact]
    public async Task BodyEvidenceOnlyAppliesFromItsRecordedTimeAndIsClearedOnDeparture()
    {
        string folder = CreateAccount(Path.Combine(directory, "Steam"), "42");
        string journals = Path.Combine(directory, "journals");
        Directory.CreateDirectory(journals);
        await File.WriteAllTextAsync(
            Path.Combine(journals, "Journal.1970-01-01T050000.01.log"),
            """
            {"timestamp":"1970-01-01T05:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"1970-01-01T05:00:01Z","event":"Commander","FID":"F123","Name":"Test"}
            {"timestamp":"1970-01-01T05:00:02Z","event":"Location","StarSystem":"Sol"}
            {"timestamp":"1970-01-01T05:07:00Z","event":"Screenshot","System":"Sol","Body":"Earth"}
            {"timestamp":"1970-01-01T05:08:10Z","event":"Screenshot","System":"Lave","Body":"Wrong system"}
            {"timestamp":"1970-01-01T05:08:30Z","event":"LeaveBody","StarSystem":"Sol","Body":"Earth"}
            {"timestamp":"1970-01-01T05:09:00Z","event":"FuelScoop","Total":10}
            """ + "\n"
        );
        foreach (string name in new[] { "before.jpg", "at-body.jpg", "after.jpg" })
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, name), [1]);
        }
        await File.WriteAllTextAsync(
            IndexPath(folder),
            """
            "screenshots" { "359320" {
              "0" { "filename" "359320/screenshots/before.jpg" "creation" "18413" }
              "1" { "filename" "359320/screenshots/at-body.jpg" "creation" "18500" }
              "2" { "filename" "359320/screenshots/after.jpg" "creation" "18520" }
            } }
            """
        );
        SteamScreenshotBatch batch = await new SteamScreenshotSource([], TimeZoneInfo.Utc).ReadAsync(
            folder,
            journals,
            "F123",
            CancellationToken.None
        );
        Assert.Empty(batch.Warnings);
        Assert.Collection(
            batch.Captures,
            before => Assert.False(before.Entry.Payload.TryGetProperty("Body", out _)),
            known => Assert.Equal("Earth", known.Entry.Payload.GetProperty("Body").GetString()),
            departed => Assert.False(departed.Entry.Payload.TryGetProperty("Body", out _))
        );
    }

    private string CreateJournal(string bodyType = "Planet", string bodyName = "Earth")
    {
        string journals = Path.Combine(directory, "journals");
        Directory.CreateDirectory(journals);
        File.WriteAllText(
            Path.Combine(journals, "Journal.1970-01-01T050000.01.log"),
            $$"""
            {"timestamp":"1970-01-01T05:00:00Z","event":"Fileheader","Odyssey":true}
            {"timestamp":"1970-01-01T05:00:01Z","event":"Commander","FID":"F123","Name":"Test"}
            {"timestamp":"1970-01-01T05:00:02Z","event":"Location","StarSystem":"Sol","Body":"{{bodyName}}","BodyType":"{{bodyType}}"}
            {"timestamp":"1970-01-01T05:07:00Z","event":"FSDJump","StarSystem":"Lave"}
            {"timestamp":"1970-01-01T05:09:00Z","event":"Commander","FID":"F456","Name":"Other"}
            {"timestamp":"1970-01-01T05:09:01Z","event":"Location","StarSystem":"Achenar"}
            {"timestamp":"1970-01-01T05:09:30Z","event":"Commander","FID":"F123","Name":"Test"}
            {"timestamp":"1970-01-01T05:09:31Z","event":"Location","StarSystem":"Alioth"}
            {"timestamp":"1970-01-01T05:10:00Z","event":"Music","MusicTrack":"MainMenu"}
            """ + "\n"
        );
        return journals;
    }

    internal static string CreateAccount(string root, string account)
    {
        string folder = Path.Combine(root, "userdata", account, "760", "remote", "359320", "screenshots");
        Directory.CreateDirectory(folder);
        return folder;
    }

    internal static string IndexPath(string folder) =>
        Path.Combine(Directory.GetParent(folder)!.Parent!.Parent!.FullName, "screenshots.vdf");

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndexedCapturesAcceptSourcesWithOrWithoutATrailingSeparator(bool trailing)
    {
        string folder = CreateAccount(Path.Combine(directory, "Steam"), "42");
        await File.WriteAllBytesAsync(Path.Combine(folder, "indexed.jpg"), [1]);
        await File.WriteAllTextAsync(
            IndexPath(folder),
            "\"screenshots\" { \"359320\" { \"0\" { \"filename\" \"359320/screenshots/indexed.jpg\" \"creation\" \"18413\" } } }"
        );
        SteamScreenshotBatch batch = await new SteamScreenshotSource([], TimeZoneInfo.Utc).ReadAsync(
            trailing ? folder + Path.DirectorySeparatorChar : folder,
            CreateJournal(),
            "F123",
            CancellationToken.None
        );
        Assert.Equal("Sol", Assert.Single(batch.Captures).Entry.Payload.GetProperty("System").GetString());
    }

    [Fact]
    public void ADetectedClientCannotClaimAnExternalLibraryAbsentFromItsOwnershipIndex()
    {
        string root = Path.Combine(directory, "detected-client");
        CreateAccount(root, "42");
        Directory.CreateDirectory(Path.Combine(root, "steamapps"));
        File.WriteAllText(
            Path.Combine(root, "steamapps", "libraryfolders.vdf"),
            "\"libraryfolders\" { \"0\" { \"path\" \"unrelated\" } }"
        );
        string journals = Path.Combine(
            directory,
            "unknown-owner",
            "steamapps",
            "compatdata",
            "359320",
            "pfx",
            "journals"
        );
        Directory.CreateDirectory(journals);
        Assert.Null(new SteamScreenshotSource([root]).FindFolder(journals));
    }

    [Theory]
    [InlineData("Station", "Old carrier", "New carrier")]
    [InlineData("Star", "Sol", "New carrier")]
    [InlineData("Planet", "Earth", "Earth")]
    public async Task FreshDockingReplacesOldNamedLocationsButRetainsValidPlanetContext(
        string type,
        string body,
        string expected
    )
    {
        string folder = CreateAccount(Path.Combine(directory, "Steam"), "42");
        string journals = CreateJournal(type, body);
        string journal = Path.Combine(journals, "Journal.1970-01-01T050000.01.log");
        string text = await File.ReadAllTextAsync(journal);
        text = text[..text.IndexOf("{\"timestamp\":\"1970-01-01T05:07:00Z\"", StringComparison.Ordinal)];
        await File.WriteAllTextAsync(
            journal,
            text
                + """
                {"timestamp":"1970-01-01T05:01:00Z","event":"Undocked"}
                {"timestamp":"1970-01-01T05:02:00Z","event":"Docked","StarSystem":"Sol","StationName":"New carrier"}
                {"timestamp":"1970-01-01T05:07:00Z","event":"FuelScoop","Total":10}
                """
        );
        await File.WriteAllBytesAsync(Path.Combine(folder, "19700101050653_1.jpg"), [1]);
        SteamScreenshotBatch batch = await new SteamScreenshotSource([], TimeZoneInfo.Utc).ReadAsync(
            folder,
            journals,
            "F123",
            CancellationToken.None
        );
        Assert.Equal(expected, Assert.Single(batch.Captures).Entry.Payload.GetProperty("Body").GetString());
    }

    [Fact]
    public async Task AMalformedIndexPathCannotDiscardLaterValidCaptureMetadata()
    {
        string folder = CreateAccount(Path.Combine(directory, "Steam"), "42");
        await File.WriteAllBytesAsync(Path.Combine(folder, "indexed.jpg"), [1]);
        await File.WriteAllTextAsync(
            IndexPath(folder),
            "\"screenshots\" { \"359320\" { \"0\" { \"filename\" \"bad\0.jpg\" \"creation\" \"18413\" } \"1\" { \"filename\" \"359320/screenshots/indexed.jpg\" \"creation\" \"18413\" } } }"
        );
        SteamScreenshotBatch batch = await new SteamScreenshotSource([], TimeZoneInfo.Utc).ReadAsync(
            folder,
            CreateJournal(),
            "F123",
            CancellationToken.None
        );
        Assert.Equal("Sol", Assert.Single(batch.Captures).Entry.Payload.GetProperty("System").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoricalCapturesNeedCoverageWhileTheBoundLiveSessionCanRemainQuiet(bool boundLive)
    {
        string folder = CreateAccount(Path.Combine(directory, "Steam"), "42");
        string journals = Path.Combine(directory, "coverage-journals");
        Directory.CreateDirectory(journals);
        string journal = Path.Combine(journals, "Journal.1970-01-01T050000.01.log");
        await File.WriteAllTextAsync(
            journal,
            """
            {"timestamp":"1970-01-01T05:00:00Z","event":"Fileheader","part":1}
            {"timestamp":"1970-01-01T05:00:01Z","event":"Commander","FID":"F123","Name":"Test"}
            {"timestamp":"1970-01-01T05:00:02Z","event":"Location","StarSystem":"Sol","Body":"Earth","BodyType":"Planet"}
            """
        );
        await File.WriteAllBytesAsync(Path.Combine(folder, "19700101060653_1.jpg"), [1]);
        var source = new SteamScreenshotSource([], TimeZoneInfo.Utc);
        var through = new DateTimeOffset(1970, 1, 1, 7, 0, 0, TimeSpan.Zero);
        SteamScreenshotLiveSession? live = boundLive ? new(journal, "F123", through) : null;
        SteamScreenshotBatch batch = await source.ReadAsync(folder, journals, "F123", CancellationToken.None, live);
        if (boundLive)
        {
            Assert.Equal("Earth", Assert.Single(batch.Captures).Entry.Payload.GetProperty("Body").GetString());
            Assert.Empty(
                (
                    await source.ReadAsync(
                        folder,
                        journals,
                        "F123",
                        CancellationToken.None,
                        new(journal, "F456", through)
                    )
                ).Captures
            );
            Assert.Empty(
                (
                    await source.ReadAsync(
                        folder,
                        journals,
                        "F123",
                        CancellationToken.None,
                        new(Path.Combine(journals, "another.log"), "F123", through)
                    )
                ).Captures
            );
        }
        else
        {
            Assert.Empty(batch.Captures);
        }
        await File.AppendAllTextAsync(
            journal,
            "\n{\"timestamp\":\"1970-01-01T06:07:00Z\",\"event\":\"FuelScoop\",\"Total\":10}\n"
        );
        Assert.Equal(
            "Sol",
            Assert
                .Single((await source.ReadAsync(folder, journals, "F123", CancellationToken.None)).Captures)
                .Entry.Payload.GetProperty("System")
                .GetString()
        );
        await File.AppendAllTextAsync(journal, "{\"timestamp\":\"1970-01-01T06:08:00Z\",\"event\":\"Shutdown\"}\n");
        await File.WriteAllBytesAsync(Path.Combine(folder, "19700101060900_1.jpg"), [1]);
        Assert.Single((await source.ReadAsync(folder, journals, "F123", CancellationToken.None, live)).Captures);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"users\" \"\"")]
    [InlineData("\"users\" {}")]
    [InlineData("\"users\" { \"76561197960265770\" { \"MostRecent\" \"0\" } }")]
    public void ExistingUnusableLoginMetadataNeverSelectsAnOlderAccount(string metadata)
    {
        string root = Path.Combine(directory, "Steam");
        CreateAccount(root, "42");
        Directory.CreateDirectory(Path.Combine(root, "config"));
        File.WriteAllText(Path.Combine(root, "config", "loginusers.vdf"), metadata);

        Assert.Null(new SteamScreenshotSource([root]).FindFolder(null));
    }

    [Theory]
    [InlineData("flatpak")]
    [InlineData("ambiguous")]
    [InlineData("unlisted")]
    [InlineData("invalid-index")]
    public void ExternalLibrariesMustIdentifyTheirOwningSteamClient(string ownership)
    {
        string native = Path.Combine(directory, "native");
        string flatpak = Path.Combine(directory, "flatpak");
        CreateAccount(native, "99");
        string expected = CreateAccount(flatpak, "42");
        string library = Path.Combine(directory, "external-library");
        string journal = Path.Combine(library, "steamapps", "compatdata", "359320", "pfx", "journals");
        Directory.CreateDirectory(journal);
        foreach (string root in new[] { native, flatpak })
        {
            Directory.CreateDirectory(Path.Combine(root, "steamapps"));
            bool owns =
                ownership == "ambiguous" || (ownership == "flatpak" || ownership == "invalid-index") && root == flatpak;
            string path = owns ? library : Path.Combine(directory, "unrelated");
            string escaped = path.Replace("\\", "\\\\", StringComparison.Ordinal);
            File.WriteAllText(
                Path.Combine(root, "steamapps", "libraryfolders.vdf"),
                ownership == "invalid-index" && root == native
                    ? string.Empty
                    : "\"libraryfolders\" { \"1\" { \"path\" \"" + escaped + "\" } }"
            );
        }

        Assert.Equal(
            ownership == "flatpak" ? expected : null,
            new SteamScreenshotSource([native, flatpak]).FindFolder(journal)
        );
    }

    [Theory]
    [InlineData("{")]
    [InlineData("}")]
    public async Task QuotedBracesRemainLegalAccountAndScreenshotMetadata(string caption)
    {
        string root = Path.Combine(directory, "Steam");
        string folder = CreateAccount(root, "42");
        Directory.CreateDirectory(Path.Combine(root, "config"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "config", "loginusers.vdf"),
            "\"users\" { \"76561197960265770\" { \"MostRecent\" \"1\" \"PersonaName\" \"" + caption + "\" } }"
        );
        Assert.Equal(folder, new SteamScreenshotSource([root]).FindFolder(null));
        await File.WriteAllBytesAsync(Path.Combine(folder, "indexed.jpg"), [1]);
        await File.WriteAllTextAsync(
            IndexPath(folder),
            "\"screenshots\" { \"359320\" { \"0\" { \"caption\" \""
                + caption
                + "\" \"filename\" \"359320/screenshots/indexed.jpg\" \"creation\" \"18413\" } } }"
        );
        SteamScreenshotBatch batch = await new SteamScreenshotSource([], TimeZoneInfo.Utc).ReadAsync(
            folder,
            CreateJournal(),
            "F123",
            CancellationToken.None
        );
        Assert.Empty(batch.Warnings);
        Assert.Equal("Sol", Assert.Single(batch.Captures).Entry.Payload.GetProperty("System").GetString());
    }

    [Fact]
    public async Task LinkedScreenshotStorageKeepsTheLogicalSteamIndexAndCanonicalCapturePath()
    {
        string folder = CreateAccount(Path.Combine(directory, "Steam"), "42");
        string photos = Path.Combine(directory, "photo-storage");
        Directory.CreateDirectory(photos);
        Directory.Delete(folder);
        try
        {
            Directory.CreateSymbolicLink(folder, photos);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
            Assert.Skip("Creating directory aliases requires Windows developer mode or symbolic-link privilege.");
        }
        string capture = Path.Combine(photos, "indexed.jpg");
        await File.WriteAllBytesAsync(capture, [1]);
        await File.WriteAllTextAsync(
            IndexPath(folder),
            "\"screenshots\" { \"359320\" { \"0\" { \"filename\" \"359320/screenshots/indexed.jpg\" \"creation\" \"18413\" } } }"
        );

        SteamScreenshotBatch batch = await new SteamScreenshotSource([], TimeZoneInfo.Utc).ReadAsync(
            folder,
            CreateJournal(),
            "F123",
            CancellationToken.None
        );

        Assert.Empty(batch.Warnings);
        Assert.Equal(capture, Assert.Single(batch.Captures).Entry.Payload.GetProperty("Filename").GetString());
    }

    [Fact]
    public async Task ContinuationCapturesInheritOwnershipAndRecomputeItWhenEarlierJournalDataChanges()
    {
        string folder = CreateAccount(Path.Combine(directory, "Steam"), "42");
        string journals = Path.Combine(directory, "journals");
        Directory.CreateDirectory(journals);
        string first = Path.Combine(journals, "Journal.1970-01-01T050000.01.log");
        const string initial = """
            {"timestamp":"1970-01-01T05:00:00Z","event":"Fileheader","part":1}
            {"timestamp":"1970-01-01T05:00:01Z","event":"Commander","FID":"F123","Name":"Test"}
            {"timestamp":"1970-01-01T05:00:02Z","event":"Location","StarSystem":"Sol","Body":"Earth","BodyType":"Planet"}
            {"timestamp":"1970-01-01T05:06:00Z","event":"Continued","Part":2}
            """;
        await File.WriteAllTextAsync(first, initial);
        File.SetLastWriteTimeUtc(first, new DateTime(2026, 11, 3, 10, 0, 0, DateTimeKind.Utc));
        await File.WriteAllTextAsync(
            Path.Combine(journals, "Journal.1970-01-01T050000.02.log"),
            """
            {"timestamp":"1970-01-01T05:06:01Z","event":"Fileheader","part":2}
            {"timestamp":"1970-01-01T05:06:10Z","event":"FSDJump","StarSystem":"Lave"}
            {"timestamp":"1970-01-01T05:07:00Z","event":"FuelScoop","Total":10}
            """
        );
        await File.WriteAllBytesAsync(Path.Combine(folder, "19700101050653_1.jpg"), [1]);
        var source = new SteamScreenshotSource([], TimeZoneInfo.Utc);
        SteamScreenshotBatch before = await source.ReadAsync(folder, journals, "F123", CancellationToken.None);
        Assert.Equal("Lave", Assert.Single(before.Captures).Entry.Payload.GetProperty("System").GetString());
        await File.WriteAllTextAsync(first, initial.Replace("F123", "F456", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(first, new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc));

        Assert.Empty((await source.ReadAsync(folder, journals, "F123", CancellationToken.None)).Captures);
        Assert.Equal(
            "Test",
            Assert
                .Single((await source.ReadAsync(folder, journals, "F456", CancellationToken.None)).Captures)
                .CommanderName
        );
    }

    [Theory]
    [InlineData("Journal.1970-01-01T050000.03.log")]
    [InlineData("Journal.1970-01-01T050000.02.log")]
    [InlineData("Journal.1970-01-01T050100.01.log")]
    public async Task UnrelatedOrMissingJournalPartsCannotInheritAnotherSessionsOwnership(string nextFile)
    {
        string folder = CreateAccount(Path.Combine(directory, "Steam"), "42");
        string journals = CreateJournal();
        string first = Path.Combine(journals, "Journal.1970-01-01T050000.01.log");
        string opening = await File.ReadAllTextAsync(first);
        await File.WriteAllTextAsync(
            first,
            opening[..opening.IndexOf("{\"timestamp\":\"1970-01-01T05:07:00Z\"", StringComparison.Ordinal)]
        );

        await File.WriteAllTextAsync(
            Path.Combine(journals, nextFile),
            """
            {"timestamp":"1970-01-01T05:06:01Z","event":"Fileheader","part":3}
            {"timestamp":"1970-01-01T05:06:10Z","event":"FSDJump","StarSystem":"Lave"}
            """
        );
        await File.WriteAllBytesAsync(Path.Combine(folder, "19700101050653_1.jpg"), [1]);
        Assert.Empty(
            (
                await new SteamScreenshotSource([], TimeZoneInfo.Utc).ReadAsync(
                    folder,
                    journals,
                    "F123",
                    CancellationToken.None
                )
            ).Captures
        );
    }

    [Fact]
    public async Task DockingAfterLeavingAPlanetLabelsTheStationInsteadOfTheDepartedBody()
    {
        string folder = CreateAccount(Path.Combine(directory, "Steam"), "42");
        string journals = CreateJournal();
        string path = Path.Combine(journals, "Journal.1970-01-01T050000.01.log");
        string history = await File.ReadAllTextAsync(path);
        history = history[..history.IndexOf("{\"timestamp\":\"1970-01-01T05:07:00Z\"", StringComparison.Ordinal)];
        await File.WriteAllTextAsync(
            path,
            history
                + """
                {"timestamp":"1970-01-01T05:06:00Z","event":"LeaveBody","Body":"Earth"}
                {"timestamp":"1970-01-01T05:06:10Z","event":"Docked","StarSystem":"Sol","StationName":"Test Dock"}
                {"timestamp":"1970-01-01T05:07:00Z","event":"FuelScoop","Total":10}
                """
        );
        await File.WriteAllBytesAsync(Path.Combine(folder, "19700101050653_1.jpg"), [1]);
        SteamScreenshotBatch batch = await new SteamScreenshotSource([], TimeZoneInfo.Utc).ReadAsync(
            folder,
            journals,
            "F123",
            CancellationToken.None
        );
        Assert.Equal("Test Dock", Assert.Single(batch.Captures).Entry.Payload.GetProperty("Body").GetString());
    }
}
