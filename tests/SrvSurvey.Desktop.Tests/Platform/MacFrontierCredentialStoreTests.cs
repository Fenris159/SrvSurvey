using System.Diagnostics;
using SrvSurvey.Desktop.Platform.Frontier;

namespace SrvSurvey.Desktop.Tests.Platform;

public sealed class MacFrontierCredentialStoreTests : IDisposable
{
    // Answers like /usr/bin/security, with a file beside the script as the keychain.
    private const string FakeSecurityTool = """
        #!/bin/sh
        item="$(dirname "$0")/keychain-item"
        echo "$@" >>"$(dirname "$0")/arguments"
        if [ "$1" = "-i" ]; then
            sed 's/.* -w //' >"$item"
        elif [ -f "$item" ]; then
            cat "$item"
        else
            echo "The specified item could not be found in the keychain." >&2
            exit 44
        fi
        """;

    private static readonly FrontierCredentialDocument Document = new()
    {
        Accounts = new Dictionary<string, FrontierAccountCredential>
        {
            ["F123"] = new() { AccessToken = "access-token", RefreshToken = "refresh-token" },
        },
    };

    private readonly string root = Directory
        .CreateDirectory(Path.Combine(Path.GetTempPath(), $"SrvSurvey-mac-frontier-{Guid.NewGuid():N}"))
        .FullName;

    private string FilePath => Path.Combine(root, "data", "frontier-auth.dat");

    private string KeychainItem => Path.Combine(root, "keychain-item");

    [Fact]
    public async Task TheAuthorizationIsEncryptedAndReadBackAfterARestart()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Null(await CreateStore(FakeSecurityTool).LoadAsync());

        await CreateStore(FakeSecurityTool).SaveAsync(Document);
        FrontierCredentialDocument? loaded = await CreateStore(FakeSecurityTool).LoadAsync();

        Assert.Equal("refresh-token", loaded!.Accounts["F123"].RefreshToken);
        Assert.DoesNotContain("token", await File.ReadAllTextAsync(FilePath));
        string key = (await File.ReadAllTextAsync(KeychainItem)).Trim();
        Assert.Equal(32, Convert.FromBase64String(key).Length);
        Assert.DoesNotContain(key, await File.ReadAllTextAsync(Path.Combine(root, "arguments")));
    }

    [Fact]
    public async Task SavingAgainKeepsTheKeyAndChangesTheCiphertext()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        MacFrontierCredentialStore store = CreateStore(FakeSecurityTool);
        await store.SaveAsync(Document);
        string key = await File.ReadAllTextAsync(KeychainItem);
        byte[] first = await File.ReadAllBytesAsync(FilePath);

        await store.SaveAsync(Document);

        Assert.Equal(key, await File.ReadAllTextAsync(KeychainItem));
        Assert.NotEqual(first, await File.ReadAllBytesAsync(FilePath));
    }

    [Fact]
    public async Task ADamagedFileOrAMissingKeyAsksThePlayerToConnectAgain()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        MacFrontierCredentialStore store = CreateStore(FakeSecurityTool);
        await store.SaveAsync(Document);
        byte[] saved = await File.ReadAllBytesAsync(FilePath);

        saved[^1] ^= 1;
        await File.WriteAllBytesAsync(FilePath, saved);
        await AssertUnreadableAsync(store);

        await File.WriteAllBytesAsync(FilePath, saved[..10]);
        await AssertUnreadableAsync(store);

        saved[^1] ^= 1;
        await File.WriteAllBytesAsync(FilePath, saved);
        Assert.NotNull(await store.LoadAsync());
        File.Delete(KeychainItem);
        await AssertUnreadableAsync(store);
    }

    [Theory]
    [InlineData(
        "#!/bin/sh\necho 'User interaction is not allowed.' >&2\nexit 36\n",
        "User interaction is not allowed."
    )]
    [InlineData("#!/bin/sh\necho 'not a key'\n", "Keychain Access")]
    [InlineData("#!/bin/sh\n[ \"$1\" = -i ] && echo 'The keychain is read-only.' >&2\nexit 44\n", "read-only")]
    [InlineData(null, "Keychain Access")]
    public async Task AKeychainThatCannotBeUsedLeavesNothingBehind(string? tool, string expected)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateStore(tool).SaveAsync(Document)
        );

        Assert.Contains(expected, error.Message);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public async Task ARealLoginKeychainKeepsTheKey()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        string item = $"SrvSurvey-test-{Guid.NewGuid():N}";
        var store = new MacFrontierCredentialStore(FilePath, keychainItem: item);
        try
        {
            await store.SaveAsync(Document);
            FrontierCredentialDocument? loaded = await new MacFrontierCredentialStore(
                FilePath,
                keychainItem: item
            ).LoadAsync();

            Assert.Equal("refresh-token", loaded!.Accounts["F123"].RefreshToken);
        }
        finally
        {
            using var cleanup = Process.Start("/usr/bin/security", ["delete-generic-password", "-s", item]);
            await cleanup.WaitForExitAsync();
        }
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static async Task AssertUnreadableAsync(MacFrontierCredentialStore store)
    {
        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync());
        Assert.Equal(MacFrontierCredentialStore.UnreadableMessage, error.Message);
    }

    private MacFrontierCredentialStore CreateStore(string? tool)
    {
        string path = Path.Combine(root, "security");
        if (tool is not null)
        {
            File.WriteAllText(path, tool.ReplaceLineEndings("\n"));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        return new MacFrontierCredentialStore(FilePath, path);
    }
}
