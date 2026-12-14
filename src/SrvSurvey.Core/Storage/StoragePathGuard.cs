namespace SrvSurvey.Core.Storage;

internal static class StoragePathGuard
{
    public static void ValidateFrontierId(string frontierId, string paramName = "frontierId")
    {
        if (frontierId is null)
        {
            throw new ArgumentNullException(paramName);
        }

        if (string.IsNullOrWhiteSpace(frontierId))
        {
            throw new ArgumentException("The Frontier ID cannot be empty or whitespace.", paramName);
        }
        if (
            frontierId is "." or ".."
            || !string.Equals(Path.GetFileName(frontierId), frontierId, StringComparison.Ordinal)
            || frontierId.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0
        )
        {
            throw new ArgumentException("The Frontier ID must be a folder name, not a path.", paramName);
        }
    }

    public static void RejectReparsePoint(FileSystemInfo info, string message)
    {
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(message);
        }
    }

    public static void RejectReparsePoint(string path, string message, bool throwIoException = false)
    {
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw throwIoException ? new IOException(message) : new InvalidDataException(message);
        }
    }
}
