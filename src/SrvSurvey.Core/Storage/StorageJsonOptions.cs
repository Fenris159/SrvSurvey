using System.Text.Json;

namespace SrvSurvey.Core.Storage;

internal static class StorageJsonOptions
{
    public static JsonSerializerOptions Indented { get; } = new() { WriteIndented = true };

    public static JsonSerializerOptions Compact { get; } = new() { WriteIndented = false };

    public static JsonSerializerOptions CaseInsensitive { get; } = new() { PropertyNameCaseInsensitive = true };
}
