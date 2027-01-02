using System.ComponentModel;
using System.Security.Cryptography;

namespace SrvSurvey.Desktop.Platform.Frontier;

/// <summary>
/// Encrypts the Frontier authorization with a random key kept in the player's login keychain. The key is read through
/// Apple's own tool because macOS would otherwise ask for the keychain password again after every SrvSurvey update.
/// </summary>
internal sealed class MacFrontierCredentialStore(
    string path,
    string securityTool = "/usr/bin/security",
    string keychainItem = "SrvSurvey-Frontier"
) : EncryptedFileFrontierCredentialStore(path)
{
    private const string KeychainAccount = "SrvSurvey";
    private const int KeyBytes = 32;
    private const int ItemNotFoundExitCode = 44;
    internal const string KeychainUnavailableMessage =
        "SrvSurvey could not use this Mac's login keychain to protect the Frontier authorization. Unlock it in Keychain Access, then connect to Frontier again.";
    internal const string UnreadableMessage =
        "The Frontier authorization saved on this Mac could not be read. Connect to Frontier again.";

    private static int NonceBytes => AesGcm.NonceByteSizes.MaxSize;
    private static int TagBytes => AesGcm.TagByteSizes.MaxSize;

    protected override async Task<byte[]> EncryptAsync(byte[] plaintext, CancellationToken cancellationToken)
    {
        byte[] key =
            await ReadKeyAsync(cancellationToken).ConfigureAwait(false)
            ?? await CreateKeyAsync(cancellationToken).ConfigureAwait(false);
        byte[] encrypted = new byte[NonceBytes + TagBytes + plaintext.Length];
        Span<byte> nonce = encrypted.AsSpan(0, NonceBytes);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagBytes);
        aes.Encrypt(nonce, plaintext, encrypted.AsSpan(NonceBytes + TagBytes), encrypted.AsSpan(NonceBytes, TagBytes));
        return encrypted;
    }

    protected override async Task<byte[]> DecryptAsync(byte[] encrypted, CancellationToken cancellationToken)
    {
        byte[]? key = await ReadKeyAsync(cancellationToken).ConfigureAwait(false);
        if (key is null || encrypted.Length < NonceBytes + TagBytes)
        {
            throw new InvalidDataException(UnreadableMessage);
        }

        byte[] plaintext = new byte[encrypted.Length - NonceBytes - TagBytes];
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(
                encrypted.AsSpan(0, NonceBytes),
                encrypted.AsSpan(NonceBytes + TagBytes),
                encrypted.AsSpan(NonceBytes, TagBytes),
                plaintext
            );
        }
        catch (CryptographicException exception)
        {
            throw new InvalidDataException(UnreadableMessage, exception);
        }

        return plaintext;
    }

    private async Task<byte[]?> ReadKeyAsync(CancellationToken cancellationToken)
    {
        SecretToolResult result = await RunAsync(
                ["find-generic-password", "-a", KeychainAccount, "-s", keychainItem, "-w"],
                null,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (result.ExitCode == ItemNotFoundExitCode)
        {
            return null;
        }

        byte[] key = new byte[KeyBytes];
        return Convert.TryFromBase64String(result.Output.Trim(), key, out int length) && length == KeyBytes
            ? key
            : throw new InvalidOperationException($"{KeychainUnavailableMessage} {result.Error}".TrimEnd());
    }

    private async Task<byte[]> CreateKeyAsync(CancellationToken cancellationToken)
    {
        string secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyBytes));
        // "-i" takes the command from standard input, so the key never appears in the process list.
        SecretToolResult result = await RunAsync(
                ["-i"],
                $"add-generic-password -a {KeychainAccount} -s {keychainItem} -w {secret}\n",
                cancellationToken
            )
            .ConfigureAwait(false);
        return await ReadKeyAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"{KeychainUnavailableMessage} {result.Error}".TrimEnd());
    }

    private async Task<SecretToolResult> RunAsync(
        IReadOnlyList<string> arguments,
        string? standardInput,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await CredentialTool
                .RunAsync(securityTool, arguments, standardInput, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException(KeychainUnavailableMessage, exception);
        }
    }
}
