using System.Text;
using System.Text.RegularExpressions;
using SrvSurvey.Desktop.Platform.Overlay;

namespace SrvSurvey.Desktop.Configuration;

internal sealed partial class NhoeSettingsStore(string path)
{
    private readonly UiSettingsDocumentStore settings = new(path);
    private const string Section = "NhoeTelemetry";
    private const string Product = "elite-dangerous-odyssey-64";

    internal string? Folder =>
        settings.Read(root => UiSettingsJson.GetString(UiSettingsJson.GetSection(root, Section), nameof(Folder)));
    internal WaylandCaptureFeatures Features =>
        settings.Read(root =>
            (WaylandCaptureFeatures)
                UiSettingsJson.GetInt(UiSettingsJson.GetSection(root, Section), nameof(Features), 0, 0, 7)
        );

    internal void Save(string folder, WaylandCaptureFeatures features) =>
        settings.Update(root =>
        {
            System.Text.Json.Nodes.JsonObject section = UiSettingsJson.GetOrCreateVersionedSection(root, Section);
            section[nameof(Folder)] = folder;
            section[nameof(Features)] = (int)features;
        });

    internal static string? FindGame(string? journalDirectory)
    {
        for (
            DirectoryInfo? dir = journalDirectory is null ? null : new DirectoryInfo(journalDirectory);
            dir is not null;
            dir = dir.Parent
        )
        {
            if (dir.Name == "steamapps")
            {
                return Path.Combine(dir.FullName, "common", "Elite Dangerous", "Products", Product);
            }
        }
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string[] folders =
        [
            Path.Combine(programs, "Steam", "steamapps", "common", "Elite Dangerous"),
            Path.Combine(programs, "Frontier", "EDLaunch"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Frontier_Developments"
            ),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Epic Games",
                "EliteDangerous"
            ),
        ];
        return folders.Select(folder => Path.Combine(folder, "Products", Product)).FirstOrDefault(IsInstalled);
    }

    internal static bool IsInstalled(string? folder) =>
        folder is not null
        && File.Exists(Path.Combine(folder, "dinput8.dll"))
        && File.Exists(Path.Combine(folder, "nhoe.ini"));

    [GeneratedRegex(
        @"(?im)^[ \t]*\[[ \t]*Telemetry[ \t]*\][^\n]*\n(?<body>.*?)(?=^[ \t]*\[|\z)",
        RegexOptions.CultureInvariant | RegexOptions.Singleline,
        1000
    )]
    private static partial Regex TelemetrySection();

    [GeneratedRegex(@"(?im)^[ \t]*PublishEvents[ \t]*=[ \t]*(?<value>[^;#\s]*)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex PublishEvents();

    internal static bool Publishing(string folder, bool? enable = null)
    {
        string ini = Path.Combine(folder, "nhoe.ini");
        byte[] bytes = File.ReadAllBytes(ini);
        Encoding encoding = bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble) ? Encoding.Unicode : Encoding.Latin1;
        int prefix = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : encoding.GetPreamble().Length;
        string text = encoding.GetString(bytes, prefix, bytes.Length - prefix);
        Group body = TelemetrySection().Matches(text).LastOrDefault()?.Groups["body"] ?? Match.Empty;
        Group? value = PublishEvents().Matches(body.Value).LastOrDefault()?.Groups["value"];
        if (enable is null)
        {
            return value?.Value.ToUpperInvariant() is "1" or "TRUE" or "YES" or "ON";
        }
        string bit = enable.Value ? "1" : "0";
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string line = $"PublishEvents={bit}{newline}";
        string updated = value switch
        {
            not null => text.Remove(body.Index + value.Index, value.Length).Insert(body.Index + value.Index, bit),
            null when body.Success => text.Insert(body.Index, line),
            _ => $"{text}{newline}[Telemetry]{newline}{line}",
        };
        string temp = ini + "." + Path.GetRandomFileName();
        try
        {
            File.WriteAllBytes(temp, (byte[])[.. bytes[..prefix], .. encoding.GetBytes(updated)]);
            File.Move(temp, ini, true);
        }
        finally
        {
            File.Delete(temp);
        }
        return enable.Value;
    }
}
