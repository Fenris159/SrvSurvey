using SrvSurvey.Desktop.Platform.Frontier;

namespace SrvSurvey.Desktop.Tests.Platform;

public sealed class FrontierProtocolRegistrationTests
{
    [Fact]
    public void AMacCopyOutsideTheAppExplainsWhyItCannotConnect()
    {
        string contents = Directory.CreateTempSubdirectory("SrvSurvey mac app ").FullName;
        try
        {
            string executables = Directory.CreateDirectory(Path.Combine(contents, "MacOS")).FullName;
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
                FrontierProtocolRegistration.RequireMacApp(executables)
            );
            Assert.Contains("release page", error.Message);

            File.WriteAllText(Path.Combine(contents, "Info.plist"), string.Empty);
            FrontierProtocolRegistration.RequireMacApp(executables);
        }
        finally
        {
            Directory.Delete(contents, recursive: true);
        }
    }

    [Fact]
    public void TheMacAppReceivesFrontierCallbackLinks()
    {
        string plist = File.ReadAllText(
            Path.Combine(Infrastructure.TestRepositoryRoot.Find(), "packaging", "macos", "Info.plist")
        );

        Assert.Matches(
            $@"<key>CFBundleURLSchemes</key>\s*<array>\s*<string>{FrontierOAuthCallback.Scheme}</string>",
            plist
        );
    }

    /// <summary>Deleted launchers cannot take the callback, while menu-hidden launchers remain usable.</summary>
    [Theory]
    [InlineData("Hidden=true", "10-live.desktop")]
    [InlineData("NoDisplay=true", "00-hidden.desktop")]
    public async Task RegistrationSkipsDeletedLaunchersButAllowsMenuHiddenLaunchers(
        string visibility,
        string expectedFile
    )
    {
        string directory = Directory.CreateTempSubdirectory("SrvSurvey deleted launcher ").FullName;
        try
        {
            const string executable = "/Applications/SrvSurvey.AppImage";
            string canonical = await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(directory, executable);
            string hidden = Path.Combine(directory, "00-hidden.desktop");
            string content =
                $"[Desktop Entry]\nType=Application\nName=SrvSurvey-XP\n{visibility}\nTryExec={executable}\nExec={executable}\n";
            await File.WriteAllTextAsync(hidden, content);
            await File.WriteAllTextAsync(
                Path.Combine(directory, "10-live.desktop"),
                $"[Desktop Entry]\nType=Application\nName=SrvSurvey-XP\nTryExec={executable}\nExec={executable}\n"
            );

            string registered = await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(directory, executable);

            Assert.Equal(Path.Combine(directory, expectedFile), registered);
            Assert.Contains(
                "MimeType=x-scheme-handler/srvsurvey;",
                await File.ReadAllTextAsync(registered),
                StringComparison.Ordinal
            );
            Assert.DoesNotContain(
                "x-scheme-handler/srvsurvey",
                await File.ReadAllTextAsync(canonical),
                StringComparison.Ordinal
            );
            if (visibility == "Hidden=true")
            {
                Assert.Equal(content, await File.ReadAllTextAsync(hidden));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Shell wrappers retain their launch semantics while a direct canonical handler receives OAuth URLs.</summary>
    [Theory]
    [InlineData("/bin/sh -c /Applications/SrvSurvey.AppImage")]
    [InlineData("env CUSTOM=1 /bin/sh -c /Applications/SrvSurvey.AppImage")]
    public async Task RegistrationUsesCanonicalHandlerWhenAnIntegratedWrapperCannotForwardTheUrl(string command)
    {
        string directory = Directory.CreateTempSubdirectory("SrvSurvey wrapped launcher ").FullName;
        try
        {
            const string executable = "/Applications/SrvSurvey.AppImage";
            string canonical = await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(directory, executable);
            string integrated = Path.Combine(directory, "wrapped.desktop");
            string original =
                $"[Desktop Entry]\nType=Application\nName=SrvSurvey-XP\nTryExec={executable}\nExec={command}\nIcon=custom-icon\n";
            await File.WriteAllTextAsync(integrated, original);

            string registered = await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(directory, executable);

            Assert.Equal(canonical, registered);
            Assert.Equal(original, await File.ReadAllTextAsync(integrated));
            string content = await File.ReadAllTextAsync(canonical);
            Assert.Contains("Exec=\"/Applications/SrvSurvey.AppImage\" %u", content, StringComparison.Ordinal);
            Assert.Contains("MimeType=x-scheme-handler/srvsurvey;", content, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies Gear Lever's launcher is the sole callback target after an earlier OAuth registration.</summary>
    [Theory]
    [InlineData(true, "%u", "%u")]
    [InlineData(false, "%U", "%U")]
    [InlineData(false, "%f", "%u")]
    [InlineData(false, "%F", "%u")]
    [InlineData(false, "--integrated", "--integrated %u")]
    [InlineData(false, "--label=%%u", "--label=%%u %u")]
    public async Task RegistrationReusesGearLeverLauncherWithoutAddingASecondHandler(
        bool hasEarlierRegistration,
        string arguments,
        string expectedArguments
    )
    {
        string directory = Directory.CreateTempSubdirectory("SrvSurvey Gear Lever ").FullName;
        try
        {
            const string executable = "/Applications/My Survey/SrvSurvey.AppImage";
            string integrated = Path.Combine(directory, "srvsurvey-xp_123.desktop");
            string canonical = Path.Combine(directory, "io.github.fenris159.SrvSurvey.desktop");
            if (hasEarlierRegistration)
            {
                await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(directory, executable);
            }

            const string command = "Exec=env DESKTOPINTEGRATION=1 \"/Applications/My Survey/SrvSurvey.AppImage\" ";
            await File.WriteAllTextAsync(
                integrated,
                $"[Desktop Entry]\nType=Application\nName=SrvSurvey-XP\nTryExec={executable}\n{command}{arguments}\nIcon=/Applications/.icons/srvsurvey\nX-AppImage-Name=SrvSurvey\nMimeType=application/json;x-scheme-handler/srvsurvey;\n"
            );

            string registered = await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(directory, executable);
            string repeated = await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(directory, executable);

            Assert.Equal(integrated, registered);
            Assert.Equal(integrated, repeated);
            if (hasEarlierRegistration)
            {
                string portal = await File.ReadAllTextAsync(canonical);
                Assert.Contains("X-SrvSurvey-Managed=true", portal, StringComparison.Ordinal);
                Assert.Contains("NoDisplay=true", portal, StringComparison.Ordinal);
                Assert.DoesNotContain("x-scheme-handler/srvsurvey", portal, StringComparison.Ordinal);
            }
            Assert.Single(
                Directory.GetFiles(directory, "*.desktop"),
                file => File.ReadAllText(file).Contains("x-scheme-handler/srvsurvey", StringComparison.Ordinal)
            );
            string content = await File.ReadAllTextAsync(integrated);
            Assert.Contains(command + expectedArguments, await File.ReadAllLinesAsync(integrated));
            Assert.Contains("Icon=/Applications/.icons/srvsurvey", content, StringComparison.Ordinal);
            Assert.Contains("MimeType=application/json;x-scheme-handler/srvsurvey;", content, StringComparison.Ordinal);
            if (OperatingSystem.IsLinux())
            {
                string cache = await File.ReadAllTextAsync(Path.Combine(directory, "mimeinfo.cache"));
                Assert.Contains(
                    "x-scheme-handler/srvsurvey=srvsurvey-xp_123.desktop;",
                    cache,
                    StringComparison.Ordinal
                );
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies similarly named apps and action-section paths cannot hijack this installation's callback.</summary>
    [Fact]
    public async Task RegistrationLeavesOtherInstallationsAndUnrelatedLaunchersUntouched()
    {
        string directory = Directory.CreateTempSubdirectory("SrvSurvey other launchers ").FullName;
        try
        {
            string other = Path.Combine(directory, "another-srvsurvey.desktop");
            const string otherContent =
                "[Desktop Entry]\nName=SrvSurvey-XP\nTryExec=/other/SrvSurvey.AppImage\nExec=/other/SrvSurvey.AppImage %u\nMimeType=x-scheme-handler/srvsurvey;\n";
            string action = Path.Combine(directory, "action.desktop");
            const string actionContent =
                "[Desktop Entry]\nName=Unrelated\nExec=/bin/true\n\n[Desktop Action Survey]\nTryExec=/Applications/SrvSurvey.AppImage\n";
            string malformed = Path.Combine(directory, "malformed.desktop");
            const string malformedContent = "[Desktop Action Survey]\nTryExec=/Applications/SrvSurvey.AppImage\n";
            await File.WriteAllTextAsync(other, otherContent);
            await File.WriteAllTextAsync(action, actionContent);
            await File.WriteAllTextAsync(malformed, malformedContent);

            if (OperatingSystem.IsLinux())
            {
                File.CreateSymbolicLink(
                    Path.Combine(directory, "dangling.desktop"),
                    Path.Combine(directory, "missing")
                );
            }
            string registered = await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(
                directory,
                "/Applications/SrvSurvey.AppImage"
            );

            Assert.Equal("io.github.fenris159.SrvSurvey.desktop", Path.GetFileName(registered));
            Assert.Equal(otherContent, await File.ReadAllTextAsync(other));
            Assert.Equal(actionContent, await File.ReadAllTextAsync(action));
            Assert.Equal(malformedContent, await File.ReadAllTextAsync(malformed));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies a failed cache refresh is reported before the user can open an unusable authorization link.</summary>
    [Theory]
    [InlineData("/bin/false", "could not refresh")]
    [InlineData("/nonexistent/srvsurvey/update-desktop-database", "desktop-file-utils")]
    public async Task RegistrationReportsDesktopDatabaseFailure(string updaterPath, string message)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FrontierProtocolRegistration.RefreshLinuxDesktopDatabaseAsync("/tmp", updaterPath)
        );

        Assert.Contains(message, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>Verifies replacing the legacy callback entry also refreshes the desktop's MIME lookup cache.</summary>
    [Fact]
    public async Task RegistrationRefreshesStaleCallbackCache()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string directory = Directory.CreateTempSubdirectory("SrvSurvey protocol cache ").FullName;
        try
        {
            string cache = Path.Combine(directory, "mimeinfo.cache");
            await File.WriteAllTextAsync(
                cache,
                "[MIME Cache]\nx-scheme-handler/srvsurvey=io.github.fenris159.SrvSurvey.frontier-auth.desktop;\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(directory, "io.github.fenris159.SrvSurvey.frontier-auth.desktop"),
                "[Desktop Entry]\nType=Application\nName=SrvSurvey\nExec=/bin/true %u\nMimeType=x-scheme-handler/srvsurvey;\n"
            );
            await File.WriteAllTextAsync(
                Path.Combine(directory, "other.desktop"),
                "[Desktop Entry]\nType=Application\nName=Other\nExec=/bin/true %u\nMimeType=application/json;\n"
            );

            await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(directory, "/bin/true");

            string updated = await File.ReadAllTextAsync(cache);
            Assert.Contains(
                "x-scheme-handler/srvsurvey=io.github.fenris159.SrvSurvey.desktop;",
                updated,
                StringComparison.Ordinal
            );
            Assert.DoesNotContain("frontier-auth.desktop", updated, StringComparison.Ordinal);
            Assert.Contains("application/json=other.desktop;", updated, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies an installed launcher and old OAuth entry are consolidated into one current handler.</summary>
    [Fact]
    public async Task RegistrationReusesLauncherAndRemovesDuplicateHandler()
    {
        string directory = Directory.CreateTempSubdirectory("SrvSurvey-protocol-").FullName;
        try
        {
            string launcher = Path.Combine(directory, "io.github.fenris159.SrvSurvey.desktop");
            string legacy = Path.Combine(directory, "io.github.fenris159.SrvSurvey.frontier-auth.desktop");
            const string previous =
                "[Desktop Entry]\nType=Application\nName=SrvSurvey\nExec=/old/SrvSurvey %u\nTryExec=/old/SrvSurvey\nIcon=custom-icon\nCategories=Game;Utility;\nMimeType=x-scheme-handler/srvsurvey;\n\n[Desktop Action Debug]\nExec=/old/debug\n";
            await File.WriteAllTextAsync(launcher, previous);
            await File.WriteAllTextAsync(legacy, "[Desktop Entry]\nMimeType=x-scheme-handler/srvsurvey;\n");

            string registered = await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(
                directory,
                "/Applications/SrvSurvey.AppImage"
            );

            string[] handlers = Directory
                .GetFiles(directory, "*.desktop")
                .Where(path => File.ReadAllText(path).Contains("x-scheme-handler/srvsurvey", StringComparison.Ordinal))
                .ToArray();
            Assert.Single(handlers);
            Assert.Equal(launcher, registered);
            Assert.False(File.Exists(legacy));
            string updated = await File.ReadAllTextAsync(launcher);
            Assert.Contains("Exec=\"/Applications/SrvSurvey.AppImage\" %u", updated, StringComparison.Ordinal);
            Assert.Contains("TryExec=/Applications/SrvSurvey.AppImage", updated, StringComparison.Ordinal);
            Assert.Contains("Icon=custom-icon", updated, StringComparison.Ordinal);
            Assert.Contains("Categories=Game;Utility;", updated, StringComparison.Ordinal);
            Assert.Contains(
                $"[Desktop Action Debug]{Environment.NewLine}Exec=/old/debug",
                updated,
                StringComparison.Ordinal
            );
            Assert.DoesNotContain("NoDisplay=true", updated, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies unintegrated AppImages use one hidden entry and refresh it when the executable moves.</summary>
    [Fact]
    public async Task RepeatedRegistrationUsesOneHiddenCanonicalEntry()
    {
        string directory = Directory.CreateTempSubdirectory("SrvSurvey-protocol-").FullName;
        try
        {
            await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(directory, "/old/SrvSurvey.AppImage");
            string registered = await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(
                directory,
                "/Applications/My Survey/SrvSurvey.AppImage"
            );

            Assert.Single(Directory.GetFiles(directory, "*.desktop"));
            Assert.Equal("io.github.fenris159.SrvSurvey.desktop", Path.GetFileName(registered));
            string content = await File.ReadAllTextAsync(registered);
            Assert.Contains("NoDisplay=true", content, StringComparison.Ordinal);
            Assert.Contains(
                "Exec=\"/Applications/My Survey/SrvSurvey.AppImage\" %u",
                content,
                StringComparison.Ordinal
            );
            Assert.DoesNotContain("/old/", content, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies callback registration adds its MIME type without duplicating or dropping other types.</summary>
    [Theory]
    [InlineData("", "MimeType=x-scheme-handler/srvsurvey;")]
    [InlineData("MimeType=application/json;", "MimeType=application/json;x-scheme-handler/srvsurvey;")]
    [InlineData(
        "MimeType=x-scheme-handler/srvsurvey;application/json;",
        "MimeType=x-scheme-handler/srvsurvey;application/json;"
    )]
    public async Task RegistrationPreservesOtherMimeTypes(string existingMimeType, string expectedMimeType)
    {
        string directory = Directory.CreateTempSubdirectory("SrvSurvey-protocol-").FullName;
        try
        {
            string launcher = Path.Combine(directory, "io.github.fenris159.SrvSurvey.desktop");
            await File.WriteAllTextAsync(launcher, $"[Desktop Entry]\nName=SrvSurvey\n{existingMimeType}\n");

            await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(
                directory,
                "/Applications/SrvSurvey.AppImage"
            );
            string content = await File.ReadAllTextAsync(launcher);

            Assert.Contains(expectedMimeType, content, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies spaced declarations are replaced once and other MIME types and action keys survive.</summary>
    [Theory]
    [InlineData(" ")]
    [InlineData("\t")]
    [InlineData(" \t ")]
    public async Task RegistrationUpdatesDeclarationsWithWhitespace(string whitespace)
    {
        string directory = Directory.CreateTempSubdirectory("SrvSurvey-protocol-").FullName;
        try
        {
            string launcher = Path.Combine(directory, "io.github.fenris159.SrvSurvey.desktop");
            await File.WriteAllTextAsync(
                launcher,
                $"[Desktop Entry]\nName=SrvSurvey\n# Exec = keep this comment\nX-Example=Exec = keep this value\nNo delimiter\nExec{whitespace}={whitespace}/old/SrvSurvey %u\nTryExec{whitespace}={whitespace}/old/SrvSurvey\nMimeType{whitespace}={whitespace}application/json;\n\n[Desktop Action Debug]\nExec = /old/debug\n"
            );

            await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(
                directory,
                "/Applications/SrvSurvey.AppImage"
            );

            string[] lines = await File.ReadAllLinesAsync(launcher);
            string[] mainEntry = lines.TakeWhile(line => line != "[Desktop Action Debug]").ToArray();
            foreach (string key in new[] { "Exec", "TryExec", "MimeType" })
            {
                Assert.Single(mainEntry, line => line.Split('=', 2)[0].Trim() == key);
            }
            Assert.Contains("Exec=\"/Applications/SrvSurvey.AppImage\" %u", mainEntry);
            Assert.Contains("TryExec=/Applications/SrvSurvey.AppImage", mainEntry);
            Assert.Contains("MimeType=application/json;x-scheme-handler/srvsurvey;", mainEntry);
            Assert.Contains("# Exec = keep this comment", mainEntry);
            Assert.Contains("X-Example=Exec = keep this value", mainEntry);
            Assert.Contains("No delimiter", mainEntry);
            Assert.Contains("Exec = /old/debug", lines);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies executable characters use desktop-string and command quoting without changing the URL code.</summary>
    [Theory]
    [InlineData("/Applications/$Survey/SrvSurvey.AppImage", @"/Applications/\\$Survey/SrvSurvey.AppImage", "")]
    [InlineData("/Applications/`Survey`/SrvSurvey.AppImage", @"/Applications/\\`Survey\\`/SrvSurvey.AppImage", "")]
    [InlineData(
        "/Applications/100%/%u-%F-SrvSurvey.AppImage",
        "/Applications/100%%/%%u-%%F-SrvSurvey.AppImage",
        "/usr/bin/env "
    )]
    [InlineData(@"/Applications/Back\Slash/SrvSurvey.AppImage", @"/Applications/Back\\\\Slash/SrvSurvey.AppImage", "")]
    [InlineData("/Applications/\"Survey\"/SrvSurvey.AppImage", """/Applications/\\"Survey\\"/SrvSurvey.AppImage""", "")]
    public async Task RegistrationEscapesExecutableAndKeepsUrlFieldCode(
        string executable,
        string encodedExecutable,
        string commandPrefix
    )
    {
        string directory = Directory.CreateTempSubdirectory("SrvSurvey-protocol-").FullName;
        try
        {
            string launcher = await FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(directory, executable);
            string[] lines = await File.ReadAllLinesAsync(launcher);

            Assert.Contains($"Exec={commandPrefix}\"{encodedExecutable}\" %u", lines);
            Assert.Contains("TryExec=" + executable.Replace("\\", "\\\\", StringComparison.Ordinal), lines);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies a malformed launcher is reported without replacing its contents.</summary>
    [Fact]
    public async Task RegistrationRejectsMissingDesktopEntrySection()
    {
        string directory = Directory.CreateTempSubdirectory("SrvSurvey-protocol-").FullName;
        try
        {
            string launcher = Path.Combine(directory, "io.github.fenris159.SrvSurvey.desktop");
            const string original = "[Desktop Action Debug]\nExec=/debug\n";
            await File.WriteAllTextAsync(launcher, original);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                FrontierProtocolRegistration.WriteLinuxDesktopFileAsync(directory, "/Applications/SrvSurvey.AppImage")
            );

            Assert.Equal(original, await File.ReadAllTextAsync(launcher));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
