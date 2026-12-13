using System.Security.Cryptography;
using SkiaSharp;
using SrvSurvey.Core.Journal;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Platform;

namespace SrvSurvey.Desktop.Tests.Platform;

public sealed partial class ScreenshotProcessingServiceTests
{
    [Fact]
    public async Task AConcurrentPublicationPreservesBothImagesBeforeDeletingTheOriginal()
    {
        string source = Path.Combine(temporaryDirectory, "source");
        string target = Path.Combine(temporaryDirectory, "target");
        Directory.CreateDirectory(source);
        string bitmap = Path.Combine(source, "blue.bmp");
        CreateBitmap(bitmap, SKColors.Blue);
        bool collided = false;
        bool Publish(string pending, string destination)
        {
            if (!collided)
            {
                collided = true;
                using var other = new SKBitmap(320, 180);
                other.Erase(SKColors.Red);
                using SKData data = other.Encode(SKEncodedImageFormat.Png, 100);
                using FileStream stream = File.Create(destination);
                data.SaveTo(stream);
                return false;
            }
            File.Move(pending, destination, false);
            return true;
        }
        var service = new ScreenshotProcessingService(
            () => 320,
            (_, _) => Task.CompletedTask,
            tryPublishImage: Publish
        );
        ScreenshotProcessingResult result = await service.ProcessLiveAsync(
            [
                Parse(
                    """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"\\ED_Pictures\\blue.bmp","System":"Sol","Body":"Earth"}"""
                ),
            ],
            Preferences(source, target) with
            {
                AddBanner = false,
                DeleteOriginal = true,
            },
            null
        );
        ScreenshotConversion converted = Assert.Single(result.Conversions);
        Assert.True(converted.SourceDeleted);
        using var ours = SKBitmap.Decode(converted.OutputPath);
        Assert.Equal(SKColors.Blue, ours.GetPixel(100, 100));
        using var otherImage = SKBitmap.Decode(Path.Combine(target, "Sol", "Earth (2026-11-03 050653).png"));
        Assert.Equal(SKColors.Red, otherImage.GetPixel(100, 100));
        Assert.Equal(2, Directory.GetFiles(target, "*.png", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task RecoveryAfterPublicationReusesThePngBeforeDeletingItsOriginal()
    {
        string source = Path.Combine(temporaryDirectory, "source");
        string target = Path.Combine(temporaryDirectory, "target");
        string queue = Path.Combine(temporaryDirectory, "queue");
        string heldQueue = Path.Combine(temporaryDirectory, "held-queue");
        Directory.CreateDirectory(source);
        bool interruptPersistence = false;
        Task Delay(TimeSpan _, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (interruptPersistence && Directory.Exists(queue))
            {
                Directory.Move(queue, heldQueue);
                File.WriteAllText(queue, "unavailable destination");
            }
            return Task.CompletedTask;
        }
        JournalEventEnvelope entry = Parse(
            """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"\\ED_Pictures\\late.bmp","System":"Sol","Body":"Earth"}"""
        );
        ScreenshotProcessingPreferences preferences = Preferences(source, target) with
        {
            AddBanner = false,
            DeleteOriginal = true,
        };
        var service = new ScreenshotProcessingService(() => 320, Delay, queue);
        await service.ProcessLiveAsync([entry], preferences, "Original");
        string bitmap = Path.Combine(source, "late.bmp");
        CreateBitmap(bitmap, SKColors.Blue);
        interruptPersistence = true;
        ScreenshotProcessingResult interrupted = await service.ProcessLiveAsync([], preferences, "Original");
        Assert.Equal(1, interrupted.PendingCount);
        Assert.Single(interrupted.Warnings);
        Assert.True(File.Exists(bitmap));
        Assert.Single(Directory.GetFiles(target, "*.png", SearchOption.AllDirectories));
        File.Delete(queue);
        Directory.Move(heldQueue, queue);
        var restarted = new ScreenshotProcessingService(() => 320, (_, _) => Task.CompletedTask, queue);
        ScreenshotConversion converted = Assert.Single(
            (await restarted.ProcessLiveAsync([], preferences, "Original")).Conversions
        );
        Assert.True(converted.SourceDeleted);
        Assert.False(File.Exists(bitmap));
        Assert.Single(Directory.GetFiles(target, "*.png", SearchOption.AllDirectories));
        Assert.Equal(0, new ScreenshotProcessingService(pendingQueueDirectory: queue).PendingCount);
    }

    [Fact]
    public async Task RestartResumesALateCaptureWithItsOriginalFoldersAndPreferences()
    {
        string source = Path.Combine(temporaryDirectory, "source");
        string target = Path.Combine(temporaryDirectory, "target");
        string queue = Path.Combine(temporaryDirectory, "queue");
        Directory.CreateDirectory(source);
        JournalEventEnvelope entry = Parse(
            """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"\\ED_Pictures\\late.bmp","System":"Sol","Body":"Earth"}"""
        );
        ScreenshotProcessingPreferences original = Preferences(source, target) with { AddBanner = false };
        var service = new ScreenshotProcessingService(() => 320, (_, _) => Task.CompletedTask, queue);
        Assert.Equal(1, (await service.ProcessLiveAsync([entry], original, "Original")).PendingCount);
        CreateBitmap(Path.Combine(source, "late.bmp"), SKColors.Cyan);
        var restarted = new ScreenshotProcessingService(() => 320, (_, _) => Task.CompletedTask, queue);
        ScreenshotProcessingResult result = await restarted.ProcessLiveAsync(
            [],
            original with
            {
                SourceFolder = Path.Combine(temporaryDirectory, "changed-source"),
                TargetFolder = Path.Combine(temporaryDirectory, "changed-output"),
                AddBanner = true,
                DeleteOriginal = true,
            },
            "Another commander"
        );
        ScreenshotConversion converted = Assert.Single(result.Conversions);
        Assert.Equal(Path.Combine(target, "Sol", "Earth (2026-11-03 050653).png"), converted.OutputPath);
        Assert.False(converted.IncludedBanner);
        Assert.False(converted.SourceDeleted);
        Assert.True(File.Exists(Path.Combine(source, "late.bmp")));
        Assert.Empty(result.Warnings);
        Assert.Equal(0, new ScreenshotProcessingService(pendingQueueDirectory: queue).PendingCount);
        using var image = SKBitmap.Decode(converted.OutputPath);
        Assert.Equal(SKColors.Cyan, image.GetPixel(15, 15));
    }

    [Fact]
    public async Task UnchangedCorruptBmpSkipsReadinessUntilItsContentChangesEvenAfterRestart()
    {
        string source = Path.Combine(temporaryDirectory, "source");
        string target = Path.Combine(temporaryDirectory, "target");
        string queue = Path.Combine(temporaryDirectory, "queue");
        Directory.CreateDirectory(source);
        string bmp = Path.Combine(source, "bad.bmp");
        await File.WriteAllTextAsync(bmp, "not a bitmap");
        int delays = 0;
        Task Delay(TimeSpan _, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            delays++;
            return Task.CompletedTask;
        }
        var service = new ScreenshotProcessingService(() => 320, Delay, queue);
        ScreenshotProcessingPreferences preferences = Preferences(source, target) with
        {
            AddBanner = false,
            DeleteOriginal = true,
        };
        JournalEventEnvelope entry = Parse(
            """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"\\ED_Pictures\\bad.bmp","System":"Sol","Body":"Earth"}"""
        );
        Assert.Equal(1, (await service.ProcessLiveAsync([entry], preferences, null)).PendingCount);
        int afterFirstAttempt = delays;
        ScreenshotProcessingResult unchanged = await service.ProcessLiveAsync([], preferences, null);
        Assert.Empty(unchanged.Warnings);
        Assert.Equal(afterFirstAttempt, delays);
        var restarted = new ScreenshotProcessingService(() => 320, Delay, queue);
        Assert.Single((await restarted.ProcessLiveAsync([], preferences, null)).Warnings);
        Assert.Equal(afterFirstAttempt, delays);
        File.Delete(bmp);
        CreateBitmap(bmp, SKColors.Blue);
        ScreenshotConversion converted = Assert.Single(
            (await restarted.ProcessLiveAsync([], preferences, null)).Conversions
        );
        Assert.True(converted.SourceDeleted);
        Assert.False(File.Exists(bmp));
        using var image = SKBitmap.Decode(converted.OutputPath);
        Assert.Equal(SKColors.Blue, image.GetPixel(100, 100));
    }

    [Fact]
    public async Task DifferentJournalRecordIdentitiesNamingTheSameBmpProduceOneImage()
    {
        string source = Path.Combine(temporaryDirectory, "source");
        string target = Path.Combine(temporaryDirectory, "target");
        Directory.CreateDirectory(source);
        CreateBitmap(Path.Combine(source, "same.bmp"), SKColors.Blue);
        JournalEventEnvelope entry = Parse(
            """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"\\ED_Pictures\\same.bmp","System":"Sol","Body":"Earth"}"""
        );
        var service = new ScreenshotProcessingService(() => 320, (_, _) => Task.CompletedTask);
        ScreenshotProcessingPreferences preferences = Preferences(source, target) with { AddBanner = false };
        Assert.Single(
            (
                await service.ProcessLiveAsync([entry with { SourceRecordIdentity = "first" }], preferences, null)
            ).Conversions
        );
        Assert.Empty(
            (
                await service.ProcessLiveAsync([entry with { SourceRecordIdentity = "second" }], preferences, null)
            ).Conversions
        );
        Assert.Single(Directory.GetFiles(target, "*.png", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ARecordIdentityReusedInAnotherJournalFolderDoesNotSuppressItsCapture()
    {
        string first = Path.Combine(temporaryDirectory, "first");
        string second = Path.Combine(temporaryDirectory, "second");
        string target = Path.Combine(temporaryDirectory, "target");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        CreateBitmap(Path.Combine(first, "same.bmp"), SKColors.Blue);
        CreateBitmap(Path.Combine(second, "same.bmp"), SKColors.Red);
        JournalEventEnvelope entry = Parse(
            """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"\\ED_Pictures\\same.bmp","System":"Sol","Body":"Earth"}"""
        ) with
        {
            SourceRecordIdentity = "Journal.same.log:123",
        };
        var service = new ScreenshotProcessingService(() => 320, (_, _) => Task.CompletedTask);
        Assert.Single(
            (
                await service.ProcessLiveAsync(
                    [entry],
                    Preferences(first, target) with
                    {
                        AddBanner = false,
                    },
                    "First commander"
                )
            ).Conversions
        );
        ScreenshotConversion other = Assert.Single(
            (
                await service.ProcessLiveAsync(
                    [entry],
                    Preferences(second, target) with
                    {
                        AddBanner = false,
                    },
                    "Second commander"
                )
            ).Conversions
        );
        using var image = SKBitmap.Decode(other.OutputPath);
        Assert.Equal(SKColors.Red, image.GetPixel(100, 100));
        Assert.Equal(2, Directory.GetFiles(target, "*.png", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task MalformedRecoveryFilesWarnWithoutPreventingStartup()
    {
        string queue = Path.Combine(temporaryDirectory, "queue");
        Directory.CreateDirectory(queue);
        await File.WriteAllTextAsync(Path.Combine(queue, "broken.json"), "{}");
        var service = new ScreenshotProcessingService(pendingQueueDirectory: queue);
        ScreenshotProcessingResult result = await service.ProcessLiveAsync(
            [],
            Preferences(temporaryDirectory, Path.Combine(temporaryDirectory, "out")),
            null
        );
        Assert.Contains("could not be recovered", Assert.Single(result.Warnings), StringComparison.Ordinal);
        Assert.Equal(0, result.PendingCount);
        Assert.Empty(
            (
                await service.ProcessLiveAsync(
                    [],
                    Preferences(temporaryDirectory, Path.Combine(temporaryDirectory, "out")),
                    null
                )
            ).Warnings
        );
    }

    [Fact]
    public async Task UnreadableCapturesCannotStarveAReadyImageOnLaterPolls()
    {
        string source = Path.Combine(temporaryDirectory, "source");
        string output = Path.Combine(temporaryDirectory, "output");
        Directory.CreateDirectory(source);
        CreateBitmap(Path.Combine(source, "ready.bmp"), SKColors.Blue);
        JournalEventEnvelope[] events =
        [
            Parse(
                """{"timestamp":"2026-11-03T05:06:51Z","event":"Screenshot","Filename":"missing-one.bmp","System":"Sol","Body":"Earth"}"""
            ),
            Parse(
                """{"timestamp":"2026-11-03T05:06:52Z","event":"Screenshot","Filename":"missing-two.bmp","System":"Sol","Body":"Earth"}"""
            ),
            Parse(
                """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"ready.bmp","System":"Sol","Body":"Earth"}"""
            ),
        ];
        var processor = new ScreenshotProcessingService(retryDelay: (_, _) => Task.CompletedTask);
        ScreenshotProcessingPreferences preferences = Preferences(source, output) with { AddBanner = false };
        var conversions = new List<ScreenshotConversion>();
        conversions.AddRange((await processor.ProcessLiveAsync(events, preferences, "Test")).Conversions);
        for (int poll = 0; poll < 2; poll++)
        {
            conversions.AddRange((await processor.ProcessLiveAsync([], preferences, "Test")).Conversions);
        }
        Assert.Equal(
            Path.Combine(output, "Sol", "Earth (2026-11-03 050653).png"),
            Assert.Single(conversions).OutputPath
        );
        Assert.Equal(2, processor.PendingCount);
    }

    [Fact]
    public async Task AnUnreadableCompletionArchiveCannotStrandReadablePendingCaptures()
    {
        string source = Path.Combine(temporaryDirectory, "source");
        string output = Path.Combine(temporaryDirectory, "output");
        string queue = Path.Combine(temporaryDirectory, "queue");
        Directory.CreateDirectory(source);
        JournalEventEnvelope entry = Parse(
            """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"late.bmp","System":"Sol","Body":"Earth"}"""
        );
        ScreenshotProcessingPreferences preferences = Preferences(source, output) with { AddBanner = false };
        var initial = new ScreenshotProcessingService(
            retryDelay: (_, _) => Task.CompletedTask,
            pendingQueueDirectory: queue
        );
        Assert.Equal(1, (await initial.ProcessLiveAsync([entry], preferences, "Test")).PendingCount);
        CreateBitmap(Path.Combine(source, "late.bmp"), SKColors.Blue);
        string archive = Path.Combine(queue, "steam-completed");
        Directory.CreateDirectory(archive);
        IEnumerable<string> ReadRecoveryFiles(string folder) =>
            folder == archive
                ? throw new UnauthorizedAccessException("Simulated archive listing failure")
                : Directory.EnumerateFiles(folder, "*.json");

        var recovered = new ScreenshotProcessingService(
            retryDelay: (_, _) => Task.CompletedTask,
            pendingQueueDirectory: queue,
            enumerateRecoveryFiles: ReadRecoveryFiles
        );
        Assert.Equal(1, recovered.PendingCount);
        ScreenshotProcessingResult result = await recovered.ProcessLiveAsync([], preferences, "Test");
        Assert.Equal(
            Path.Combine(output, "Sol", "Earth (2026-11-03 050653).png"),
            Assert.Single(result.Conversions).OutputPath
        );
        Assert.Single(result.Warnings);
        Assert.Equal(0, recovered.PendingCount);
        Assert.True(File.Exists(Path.Combine(source, "late.bmp")));
    }

    [Fact]
    public async Task SuccessfulRemovalsDoNotRestartTheFailedPrefixBeforeEveryReadyImage()
    {
        string source = Path.Combine(temporaryDirectory, "source");
        Directory.CreateDirectory(source);
        var events = new List<JournalEventEnvelope>();
        for (int i = 0; i < 7; i++)
        {
            if (i >= 4)
            {
                CreateBitmap(Path.Combine(source, $"{i}.bmp"), SKColors.Blue);
            }
            events.Add(
                Parse(
                    $$"""{"timestamp":"2026-11-03T05:06:0{{i}}Z","event":"Screenshot","Filename":"{{i}}.bmp","System":"Sol","Body":"Earth"}"""
                )
            );
        }
        var processor = new ScreenshotProcessingService(retryDelay: (_, _) => Task.CompletedTask);
        ScreenshotProcessingPreferences preferences = Preferences(
            source,
            Path.Combine(temporaryDirectory, "output")
        ) with
        {
            AddBanner = false,
        };
        var results = new List<ScreenshotConversion>();
        for (int i = 0; i < 5; i++)
        {
            results.AddRange((await processor.ProcessLiveAsync(i == 0 ? events : [], preferences, "Test")).Conversions);
        }
        Assert.Equal(3, results.Count);
        Assert.Equal(4, processor.PendingCount);
    }

    [Fact]
    public async Task AFailedAdmissionSaveIsRetriedBeforeTheSourceArrivesAndSurvivesRestart()
    {
        string source = Path.Combine(temporaryDirectory, "source");
        Directory.CreateDirectory(source);
        string queue = Path.Combine(temporaryDirectory, "queue");
        await File.WriteAllTextAsync(queue, "blocked queue");
        var processor = new ScreenshotProcessingService(
            retryDelay: (_, _) => Task.CompletedTask,
            pendingQueueDirectory: queue
        );
        ScreenshotProcessingPreferences preferences = Preferences(
            source,
            Path.Combine(temporaryDirectory, "output")
        ) with
        {
            AddBanner = false,
        };
        JournalEventEnvelope entry = Parse(
            """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"late.bmp","System":"Sol","Body":"Earth"}"""
        );
        Assert.Equal(1, (await processor.ProcessLiveAsync([entry], preferences, "Test")).PendingCount);
        File.Delete(queue);
        await processor.ProcessLiveAsync([], preferences, "Test");
        var restarted = new ScreenshotProcessingService(
            retryDelay: (_, _) => Task.CompletedTask,
            pendingQueueDirectory: queue
        );
        Assert.Equal(1, restarted.PendingCount);
        CreateBitmap(Path.Combine(source, "late.bmp"), SKColors.Blue);
        Assert.Single((await restarted.ProcessLiveAsync([], preferences, "Test")).Conversions);
    }

    [Fact]
    public async Task ARepairedImageWithUnchangedMetadataIsEventuallyRetriedWithoutHotPolling()
    {
        string source = Path.Combine(temporaryDirectory, "source");
        Directory.CreateDirectory(source);
        string bmp = Path.Combine(source, "repaired.bmp");
        CreateBitmap(bmp, SKColors.Blue);
        byte[] valid = await File.ReadAllBytesAsync(bmp);
        await File.WriteAllBytesAsync(bmp, new byte[valid.Length]);
        var stamp = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(bmp, stamp);
        int delays = 0;
        var clock = new FollowupClock();
        var service = new ScreenshotProcessingService(
            retryDelay: (_, _) =>
            {
                delays++;
                return Task.CompletedTask;
            },
            timeProvider: clock
        );
        ScreenshotProcessingPreferences preferences = Preferences(
            source,
            Path.Combine(temporaryDirectory, "output")
        ) with
        {
            AddBanner = false,
        };
        JournalEventEnvelope entry = Parse(
            """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"repaired.bmp","System":"Sol","Body":"Earth"}"""
        );
        await service.ProcessLiveAsync([entry], preferences, "Test");
        int initial = delays;
        await service.ProcessLiveAsync([], preferences, "Test");
        Assert.Equal(initial, delays);
        await File.WriteAllBytesAsync(bmp, valid);
        File.SetLastWriteTimeUtc(bmp, stamp);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Single((await service.ProcessLiveAsync([], preferences, "Test")).Conversions);
    }

    [Fact]
    public async Task SameSecondCollisionsKeepDistinctImagesWithoutRehashingTheGrowingPrefix()
    {
        string source = Path.Combine(temporaryDirectory, "source");
        string output = Path.Combine(temporaryDirectory, "output");
        Directory.CreateDirectory(source);
        int reads = 0;
        string Hash(string path)
        {
            if (path.EndsWith(".png", StringComparison.Ordinal))
            {
                reads++;
            }
            using FileStream stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        var service = new ScreenshotProcessingService(retryDelay: (_, _) => Task.CompletedTask, readImageHash: Hash);
        ScreenshotProcessingPreferences preferences = Preferences(source, output) with { AddBanner = false };
        var conversions = new List<ScreenshotConversion>();
        for (int i = 0; i < 8; i++)
        {
            CreateBitmap(Path.Combine(source, $"{i}.bmp"), new SKColor((byte)i, (byte)(255 - i), 0));
            JournalEventEnvelope entry = Parse(
                $$"""{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"{{i}}.bmp","System":"Sol","Body":"Earth"}"""
            );
            conversions.Add(Assert.Single((await service.ProcessLiveAsync([entry], preferences, "Test")).Conversions));
        }
        Assert.Equal(8, conversions.Select(item => item.OutputPath).Distinct().Count());
        Assert.InRange(reads, 0, 8);
        CreateBitmap(Path.Combine(source, "same.bmp"), new SKColor(0, 255, 0));
        ScreenshotConversion reused = Assert.Single(
            (
                await service.ProcessLiveAsync(
                    [
                        Parse(
                            """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"same.bmp","System":"Sol","Body":"Earth"}"""
                        ),
                    ],
                    preferences,
                    "Test"
                )
            ).Conversions
        );
        Assert.Equal(conversions[0].OutputPath, reused.OutputPath);
    }

    private sealed class FollowupClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => now;

        internal void Advance(TimeSpan delay) => now += delay;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnreadableOccupiedPngsDoNotBlockPublishingADistinctCapture(bool denied)
    {
        string source = Path.Combine(temporaryDirectory, "source");
        string target = Path.Combine(temporaryDirectory, "target");
        Directory.CreateDirectory(source);
        CreateBitmap(Path.Combine(source, "first.bmp"), SKColors.Blue);
        ScreenshotProcessingPreferences preferences = Preferences(source, target) with
        {
            AddBanner = false,
            DeleteOriginal = true,
        };
        JournalEventEnvelope first = Parse(
            """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"first.bmp","System":"Sol","Body":"Earth"}"""
        );
        string occupied = Assert
            .Single(
                (
                    await new ScreenshotProcessingService(retryDelay: (_, _) => Task.CompletedTask).ProcessAsync(
                        [first],
                        preferences,
                        "Test"
                    )
                ).Conversions
            )
            .OutputPath;
        byte[] existing = await File.ReadAllBytesAsync(occupied);
        CreateBitmap(Path.Combine(source, "next.bmp"), SKColors.Green);
        string ReadHash(string path)
        {
            if (path == occupied)
            {
                if (denied)
                {
                    throw new UnauthorizedAccessException("Read protected output");
                }
                throw new IOException("Locked output");
            }
            using FileStream stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        var restarted = new ScreenshotProcessingService(
            retryDelay: (_, _) => Task.CompletedTask,
            readImageHash: ReadHash
        );
        JournalEventEnvelope next = Parse(
            """{"timestamp":"2026-11-03T05:06:53Z","event":"Screenshot","Filename":"next.bmp","System":"Sol","Body":"Earth"}"""
        );
        ScreenshotProcessingResult result = await restarted.ProcessAsync([next], preferences, "Test");
        Assert.Empty(result.Warnings);
        string output = Assert.Single(result.Conversions).OutputPath;
        Assert.Equal(Path.Combine(target, "Sol", "Earth (2026-11-03 050653) (2).png"), output);
        Assert.Equal(existing, await File.ReadAllBytesAsync(occupied));
        using var image = SKBitmap.Decode(output);
        Assert.Equal(SKColors.Green, image.GetPixel(0, 0));
        Assert.False(File.Exists(Path.Combine(source, "next.bmp")));
        Assert.Equal(0, restarted.PendingCount);
    }
}
