using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SrvSurvey.Core.Updates;

namespace SrvSurvey.Core.Tests.Updates;

public sealed class LinuxPackageInstallationTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), $"SrvSurvey-linux-pkg-tests-{Guid.NewGuid():N}");

    public LinuxPackageInstallationTests()
    {
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DetectParsesDebianAndAurMarkersAndIgnoresInvalidFiles()
    {
        Assert.Null(LinuxPackageInstallation.Detect(null));
        Assert.Null(LinuxPackageInstallation.Detect(" "));
        Assert.Null(LinuxPackageInstallation.Detect(tempDir));

        string markerPath = Path.Combine(tempDir, LinuxPackageInstallation.MetadataFileName);

        File.WriteAllText(
            markerPath,
            """
            {
              "schemaVersion": 1,
              "packageManager": "deb",
              "packageName": "srvsurvey",
              "launcherPath": "/usr/bin/srvsurvey"
            }
            """
        );
        LinuxPackageInstallationInfo? deb = LinuxPackageInstallation.Detect(tempDir);
        Assert.NotNull(deb);
        Assert.Equal(LinuxPackageManagerKind.Deb, deb.PackageManager);
        Assert.Equal("srvsurvey", deb.PackageName);
        Assert.Equal("/usr/bin/srvsurvey", deb.LauncherPath);

        File.WriteAllText(
            markerPath,
            """
            {
              "schemaVersion": 1,
              "packageManager": "aur",
              "packageName": "srvsurvey-rc-bin",
              "launcherPath": "relative/not-allowed"
            }
            """
        );
        LinuxPackageInstallationInfo? aur = LinuxPackageInstallation.Detect(tempDir);
        Assert.NotNull(aur);
        Assert.Equal(LinuxPackageManagerKind.Aur, aur.PackageManager);
        Assert.Equal("srvsurvey-rc-bin", aur.PackageName);
        Assert.Null(aur.LauncherPath);

        File.WriteAllText(markerPath, """{"schemaVersion":2,"packageManager":"deb","packageName":"srvsurvey"}""");
        Assert.Null(LinuxPackageInstallation.Detect(tempDir));

        File.WriteAllText(markerPath, """{"schemaVersion":1,"packageManager":"rpm","packageName":"srvsurvey"}""");
        Assert.Null(LinuxPackageInstallation.Detect(tempDir));

        File.WriteAllText(markerPath, """{"schemaVersion":1,"packageManager":"deb","packageName":""}""");
        Assert.Null(LinuxPackageInstallation.Detect(tempDir));

        File.WriteAllText(markerPath, "not-json");
        Assert.Null(LinuxPackageInstallation.Detect(tempDir));
    }

    [Fact]
    public void ResolvePreferredLauncherPathHonorsAppImagePrecedenceAndFileExistence()
    {
        string markerPath = Path.Combine(tempDir, LinuxPackageInstallation.MetadataFileName);
        string launcherPath = Path.Combine(tempDir, "srvsurvey");
        File.WriteAllText(
            markerPath,
            JsonSerializer.Serialize(
                new
                {
                    schemaVersion = 1,
                    packageManager = "deb",
                    packageName = "srvsurvey",
                    launcherPath,
                }
            )
        );

        Assert.Null(
            LinuxPackageInstallation.ResolvePreferredLauncherPath("/opt/SrvSurvey.AppImage", tempDir, _ => true)
        );
        Assert.Equal(
            launcherPath,
            LinuxPackageInstallation.ResolvePreferredLauncherPath(null, tempDir, path => path == launcherPath)
        );
        Assert.Null(LinuxPackageInstallation.ResolvePreferredLauncherPath(null, tempDir, _ => false));
    }

    [Fact]
    public void ResolveRuntimeIdentifierSelectsPackageSpecificTargets()
    {
        var deb = new LinuxPackageInstallationInfo(LinuxPackageManagerKind.Deb, "srvsurvey", "/usr/bin/srvsurvey");
        var aur = new LinuxPackageInstallationInfo(LinuxPackageManagerKind.Aur, "srvsurvey-bin", "/usr/bin/srvsurvey");

        Assert.Equal(
            "win-x64",
            CrossPlatformReleaseClient.ResolveRuntimeIdentifier(Architecture.X64, true, false, null, null)
        );
        Assert.Equal(
            CrossPlatformReleaseClient.LinuxX64AppImageRuntimeIdentifier,
            CrossPlatformReleaseClient.ResolveRuntimeIdentifier(
                Architecture.X64,
                false,
                true,
                "/home/user/SrvSurvey.AppImage",
                deb
            )
        );
        Assert.Equal(
            CrossPlatformReleaseClient.LinuxX64DebRuntimeIdentifier,
            CrossPlatformReleaseClient.ResolveRuntimeIdentifier(Architecture.X64, false, true, null, deb)
        );
        Assert.Equal(
            "linux-x64",
            CrossPlatformReleaseClient.ResolveRuntimeIdentifier(Architecture.X64, false, true, null, aur)
        );
        Assert.Equal(
            "linux-x64",
            CrossPlatformReleaseClient.ResolveRuntimeIdentifier(Architecture.X64, false, true, null, null)
        );
        Assert.Throws<PlatformNotSupportedException>(() =>
            CrossPlatformReleaseClient.ResolveRuntimeIdentifier(Architecture.Arm64, false, true, null, deb)
        );
        Assert.Throws<PlatformNotSupportedException>(() =>
            CrossPlatformReleaseClient.ResolveRuntimeIdentifier(Architecture.X64, false, false, null, null)
        );
    }

    [Fact]
    public async Task ReleaseClientReadsIndexedDebianPackageAndPreservesSchema2Compatibility()
    {
        const string version = "2.1.3.0-rc.78";
        string debSha = new('e', 64);
        string indexJson = $$"""
            {
              "schemaVersion": 2,
              "product": "SrvSurvey.XP",
              "version": "{{version}}",
              "packages": [
                {
                  "runtimeIdentifier": "win-x64",
                  "archive": "SrvSurvey-XP-{{version}}-win-x64.zip",
                  "archiveType": "zip",
                  "size": 100,
                  "sha256": "{{new string('a', 64)}}"
                },
                {
                  "runtimeIdentifier": "linux-x64",
                  "archive": "SrvSurvey-XP-{{version}}-linux-x64.tar.gz",
                  "archiveType": "tar.gz",
                  "size": 200,
                  "sha256": "{{new string('b', 64)}}"
                },
                {
                  "runtimeIdentifier": "linux-x64-appimage",
                  "archive": "SrvSurvey-XP-{{version}}-x86_64.AppImage",
                  "archiveType": "appimage",
                  "size": 300,
                  "sha256": "{{new string('c', 64)}}"
                }
              ],
              "distributionPackages": [
                {
                  "runtimeIdentifier": "linux-x64-deb",
                  "archive": "SrvSurvey-XP-{{version}}-amd64.deb",
                  "archiveType": "deb",
                  "size": 400,
                  "sha256": "{{debSha}}"
                }
              ]
            }
            """;
        byte[] indexBytes = Encoding.UTF8.GetBytes(indexJson);
        string releasesJson = $$"""
            [
              {
                "draft": false,
                "prerelease": true,
                "tag_name": "xp2-v{{version}}",
                "html_url": "https://github.com/Fenris159/SrvSurvey/releases/tag/xp2-v{{version}}",
                "body": "Release notes",
                "assets": [
                  { "name": "release-index.json", "size": {{indexBytes.Length}}, "browser_download_url": "https://example.test/release-index.json" },
                  { "name": "SrvSurvey-XP-{{version}}-win-x64.zip", "size": 100, "browser_download_url": "https://example.test/win.zip" },
                  { "name": "SrvSurvey-XP-{{version}}-linux-x64.tar.gz", "size": 200, "browser_download_url": "https://example.test/linux.tar.gz" },
                  { "name": "SrvSurvey-XP-{{version}}-x86_64.AppImage", "size": 300, "browser_download_url": "https://example.test/app.AppImage" },
                  { "name": "SrvSurvey-XP-{{version}}-amd64.deb", "size": 400, "browser_download_url": "https://example.test/app.deb" }
                ]
              }
            ]
            """;

        using var http = new HttpClient(
            new StubHandler(uri =>
                uri.AbsoluteUri.EndsWith("release-index.json", StringComparison.Ordinal)
                    ? indexBytes
                    : Encoding.UTF8.GetBytes(releasesJson)
            )
        );
        var client = new CrossPlatformReleaseClient(
            http,
            new Uri("https://example.test/releases"),
            new Uri("https://example.test/releases")
        );

        CrossPlatformRelease? debRelease = await client.GetLatestAsync(
            CrossPlatformReleaseClient.LinuxX64DebRuntimeIdentifier,
            ReleaseChannel.Development
        );
        Assert.NotNull(debRelease);
        Assert.Equal(CrossPlatformReleaseClient.LinuxX64DebRuntimeIdentifier, debRelease.Package.RuntimeIdentifier);
        Assert.Equal($"SrvSurvey-XP-{version}-amd64.deb", debRelease.Package.ArchiveName);
        Assert.Equal("deb", debRelease.Package.ArchiveType);
        Assert.Equal(400, debRelease.Package.Size);
        Assert.Equal(debSha, debRelease.Package.Sha256);

        // Existing AppImage and portable clients read the exact same release index cleanly.
        CrossPlatformRelease? appImageRelease = await client.GetLatestAsync(
            CrossPlatformReleaseClient.LinuxX64AppImageRuntimeIdentifier,
            ReleaseChannel.Development
        );
        Assert.NotNull(appImageRelease);
        Assert.Equal("appimage", appImageRelease.Package.ArchiveType);
    }

    [Fact]
    public async Task ReleaseClientFallsBackToTarballWhenOlderSchema2ReleaseLacksDistributionPackages()
    {
        const string version = "2.1.3.0-rc.77.30";
        string indexJson = $$"""
            {
              "schemaVersion": 2,
              "product": "SrvSurvey.XP",
              "version": "{{version}}",
              "packages": [
                {
                  "runtimeIdentifier": "win-x64",
                  "archive": "SrvSurvey-XP-{{version}}-win-x64.zip",
                  "archiveType": "zip",
                  "size": 100,
                  "sha256": "{{new string('a', 64)}}"
                },
                {
                  "runtimeIdentifier": "linux-x64",
                  "archive": "SrvSurvey-XP-{{version}}-linux-x64.tar.gz",
                  "archiveType": "tar.gz",
                  "size": 200,
                  "sha256": "{{new string('b', 64)}}"
                },
                {
                  "runtimeIdentifier": "linux-x64-appimage",
                  "archive": "SrvSurvey-XP-{{version}}-x86_64.AppImage",
                  "archiveType": "appimage",
                  "size": 300,
                  "sha256": "{{new string('c', 64)}}"
                }
              ]
            }
            """;
        byte[] indexBytes = Encoding.UTF8.GetBytes(indexJson);
        string releasesJson = $$"""
            [
              {
                "draft": false,
                "prerelease": true,
                "tag_name": "xp2-v{{version}}",
                "html_url": "https://github.com/Fenris159/SrvSurvey/releases/tag/xp2-v{{version}}",
                "body": "Legacy release notes",
                "assets": [
                  { "name": "release-index.json", "size": {{indexBytes.Length}}, "browser_download_url": "https://example.test/release-index.json" },
                  { "name": "SrvSurvey-XP-{{version}}-win-x64.zip", "size": 100, "browser_download_url": "https://example.test/win.zip" },
                  { "name": "SrvSurvey-XP-{{version}}-linux-x64.tar.gz", "size": 200, "browser_download_url": "https://example.test/linux.tar.gz" },
                  { "name": "SrvSurvey-XP-{{version}}-x86_64.AppImage", "size": 300, "browser_download_url": "https://example.test/app.AppImage" }
                ]
              }
            ]
            """;

        using var http = new HttpClient(
            new StubHandler(uri =>
                uri.AbsoluteUri.EndsWith("release-index.json", StringComparison.Ordinal)
                    ? indexBytes
                    : Encoding.UTF8.GetBytes(releasesJson)
            )
        );
        var client = new CrossPlatformReleaseClient(
            http,
            new Uri("https://example.test/releases"),
            new Uri("https://example.test/releases")
        );

        CrossPlatformRelease? release = await client.GetLatestAsync(
            CrossPlatformReleaseClient.LinuxX64DebRuntimeIdentifier,
            ReleaseChannel.Development
        );
        Assert.NotNull(release);
        Assert.Equal("linux-x64", release.Package.RuntimeIdentifier);
    }

    [Fact]
    public async Task ReleaseClientRejectsMalformedDistributionPackagesArray()
    {
        const string version = "2.1.3.0-rc.78";
        string indexJson = $$"""
            {
              "schemaVersion": 2,
              "product": "SrvSurvey.XP",
              "version": "{{version}}",
              "packages": [
                {
                  "runtimeIdentifier": "win-x64",
                  "archive": "SrvSurvey-XP-{{version}}-win-x64.zip",
                  "archiveType": "zip",
                  "size": 100,
                  "sha256": "{{new string('a', 64)}}"
                },
                {
                  "runtimeIdentifier": "linux-x64",
                  "archive": "SrvSurvey-XP-{{version}}-linux-x64.tar.gz",
                  "archiveType": "tar.gz",
                  "size": 200,
                  "sha256": "{{new string('b', 64)}}"
                },
                {
                  "runtimeIdentifier": "linux-x64-appimage",
                  "archive": "SrvSurvey-XP-{{version}}-x86_64.AppImage",
                  "archiveType": "appimage",
                  "size": 300,
                  "sha256": "{{new string('c', 64)}}"
                }
              ],
              "distributionPackages": "invalid"
            }
            """;
        byte[] indexBytes = Encoding.UTF8.GetBytes(indexJson);
        string releasesJson = $$"""
            [
              {
                "draft": false,
                "prerelease": true,
                "tag_name": "xp2-v{{version}}",
                "html_url": "https://github.com/Fenris159/SrvSurvey/releases/tag/xp2-v{{version}}",
                "assets": [
                  { "name": "release-index.json", "size": {{indexBytes.Length}}, "browser_download_url": "https://example.test/release-index.json" },
                  { "name": "SrvSurvey-XP-{{version}}-win-x64.zip", "size": 100, "browser_download_url": "https://example.test/win.zip" },
                  { "name": "SrvSurvey-XP-{{version}}-linux-x64.tar.gz", "size": 200, "browser_download_url": "https://example.test/linux.tar.gz" },
                  { "name": "SrvSurvey-XP-{{version}}-x86_64.AppImage", "size": 300, "browser_download_url": "https://example.test/app.AppImage" }
                ]
              }
            ]
            """;

        using var http = new HttpClient(
            new StubHandler(uri =>
                uri.AbsoluteUri.EndsWith("release-index.json", StringComparison.Ordinal)
                    ? indexBytes
                    : Encoding.UTF8.GetBytes(releasesJson)
            )
        );
        var client = new CrossPlatformReleaseClient(
            http,
            new Uri("https://example.test/releases"),
            new Uri("https://example.test/releases")
        );

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.GetLatestAsync(CrossPlatformReleaseClient.LinuxX64DebRuntimeIdentifier, ReleaseChannel.Development)
        );
    }

    [Fact]
    public async Task DownloadServiceDownloadsAndVerifiesDebianPackage()
    {
        byte[] payload = "!<arch>\nfake-deb-payload"u8.ToArray();
        string sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var version = ReleaseVersion.Parse("2.1.3.0-rc.78");
        var package = new CrossPlatformReleasePackage(
            CrossPlatformReleaseClient.LinuxX64DebRuntimeIdentifier,
            "SrvSurvey-XP-2.1.3.0-rc.78-amd64.deb",
            "deb",
            payload.Length,
            sha256,
            new Uri("https://example.test/SrvSurvey-XP-2.1.3.0-rc.78-amd64.deb")
        );

        using var http = new HttpClient(new StubHandler(_ => payload));
        var service = new ReleasePackageDownloadService(http);

        ReleasePackageDownloadResult downloaded = await service.DownloadAsync(version, package, tempDir);

        Assert.True(downloaded.Downloaded);
        Assert.Equal(payload.Length, downloaded.Size);
        Assert.Equal(sha256, downloaded.Sha256);
        Assert.True(File.Exists(downloaded.ArchivePath));
    }

    private sealed class StubHandler(Func<Uri, byte[]> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            byte[] content = respond(request.RequestUri!);
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) }
            );
        }
    }
}
