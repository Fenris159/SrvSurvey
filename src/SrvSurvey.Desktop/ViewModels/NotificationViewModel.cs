using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using SrvSurvey.Core.Exploration;
using SrvSurvey.Core.Journal;
using SrvSurvey.Core.Search;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Platform;

namespace SrvSurvey.Desktop.ViewModels;

public sealed class NotificationViewModel : INotifyPropertyChanged
{
    private static readonly TimeSpan MessageDuration = TimeSpan.FromSeconds(6);
    private readonly NotificationSettingsStore settingsStore;
    private readonly TimeProvider timeProvider;
    private readonly Dictionary<string, MaterialState> materials = new(StringComparer.OrdinalIgnoreCase);
    private NotificationPreferences preferences;
    private IReadOnlyList<NotificationMessageViewModel> messages = [];
    private IReadOnlyList<NotificationMessageViewModel> visibleMessages = [];
    private string settingsStatus = string.Empty;

    public NotificationViewModel(NotificationSettingsStore settingsStore, TimeProvider? timeProvider = null)
    {
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        this.timeProvider = timeProvider ?? TimeProvider.System;
        preferences = settingsStore.Load();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool Enabled
    {
        get => preferences.Enabled;
        set => Update(preferences with { Enabled = value });
    }

    public bool MaterialCountAfterPickup
    {
        get => preferences.MaterialCountAfterPickup;
        set => Update(preferences with { MaterialCountAfterPickup = value });
    }

    public bool CargoMissionRemaining
    {
        get => preferences.CargoMissionRemaining;
        set => Update(preferences with { CargoMissionRemaining = value });
    }

    public bool CurrentBoxelSearchStatus
    {
        get => preferences.CurrentBoxelSearchStatus;
        set => Update(preferences with { CurrentBoxelSearchStatus = value });
    }

    public bool ShowNextBoxelToSearch
    {
        get => preferences.ShowNextBoxelToSearch;
        set => Update(preferences with { ShowNextBoxelToSearch = value });
    }

    public bool ShowScreenshot
    {
        get => preferences.ShowScreenshot;
        set => Update(preferences with { ShowScreenshot = value });
    }

    /// <summary>The persisted number of newest notification messages displayed in the passive overlay.</summary>
    public int VisibleMessageLimit
    {
        get => preferences.VisibleMessageLimit;
        set =>
            Update(
                preferences with
                {
                    VisibleMessageLimit = Math.Clamp(
                        value,
                        NotificationPreferences.MinimumVisibleMessageLimit,
                        NotificationPreferences.MaximumVisibleMessageLimit
                    ),
                }
            );
    }

    /// <summary>Provides the newest active messages without letting a collection burst fill the display.</summary>
    public IReadOnlyList<NotificationMessageViewModel> VisibleMessages => visibleMessages;

    public IReadOnlyList<NotificationMessageViewModel> Messages
    {
        get => messages;
        private set
        {
            if (SetField(ref messages, value))
            {
                RefreshVisibleMessages();
                OnPropertyChanged(nameof(HasMessages));
                OnPropertyChanged(nameof(ShouldShow));
            }
        }
    }

    public bool HasMessages => Messages.Count > 0;

    public bool ShouldShow => Enabled && HasMessages;

    public double ProgressPercent
    {
        get
        {
            if (Messages.Count == 0)
            {
                return 0;
            }

            double remaining = (
                Messages.Max(message => message.ExpiresAtUtc) - timeProvider.GetUtcNow()
            ).TotalMilliseconds;
            return Math.Clamp(remaining / MessageDuration.TotalMilliseconds * 100, 0, 100);
        }
    }

    public string SettingsStatus
    {
        get => settingsStatus;
        private set
        {
            if (SetField(ref settingsStatus, value))
            {
                OnPropertyChanged(nameof(HasSettingsStatus));
            }
        }
    }

    public bool HasSettingsStatus => !string.IsNullOrWhiteSpace(SettingsStatus);

    public void ApplyJournalEvents(IReadOnlyList<JournalEventEnvelope> journalEvents, bool allowNotifications)
    {
        ArgumentNullException.ThrowIfNull(journalEvents);
        foreach (JournalEventEnvelope journalEvent in journalEvents)
        {
            switch (journalEvent.EventName)
            {
                case "Materials":
                    ResetMaterials(journalEvent.Payload);
                    break;

                case "MaterialCollected":
                    ApplyMaterialCollected(journalEvent.Payload, allowNotifications);
                    break;

                case "MaterialTrade":
                    ApplyMaterialTrade(journalEvent.Payload);
                    break;

                case "TechnologyBroker":
                    ApplyTechnologyBroker(journalEvent.Payload);
                    break;

                case "CargoDepot" when allowNotifications && CargoMissionRemaining:
                    ApplyCargoDepot(journalEvent.Payload);
                    break;
            }
        }
    }

    public void ReportBoxelUpdate(
        BoxelSearchNotificationState before,
        BoxelSearchNotificationState after,
        bool hadFssAllBodiesFound,
        bool allowNotifications
    )
    {
        if (
            !allowNotifications
            || !hadFssAllBodiesFound
            || !after.IsActive
            || after.CompletionMode != BoxelCompletionMode.FssAllBodies
        )
        {
            return;
        }

        if (CurrentBoxelSearchStatus && after.TotalSystems > 0)
        {
            double progress = after.CompletedSystems / (double)after.TotalSystems;
            ShowMessage(
                "Current boxel " + (progress * 100).ToString("0", CultureInfo.InvariantCulture) + "% searched."
            );
        }

        if (
            ShowNextBoxelToSearch
            && !before.CurrentSystemsComplete
            && after.CurrentSystemsComplete
            && !string.IsNullOrWhiteSpace(after.NextSystem)
        )
        {
            ShowMessage($"Next boxel to search: {after.NextSystem}");
        }
    }

    public void ReportScreenshotResult(ScreenshotProcessingResult result, bool includedBanner)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!ShowScreenshot)
        {
            return;
        }

        foreach (ScreenshotConversion conversion in result.Conversions)
        {
            string fileName = Path.GetFileName(conversion.OutputPath);
            ShowMessage(
                conversion.IncludedBanner ?? includedBanner
                    ? $"Saved '{fileName}' with banner"
                    : $"Saved '{fileName}' with no banner"
            );
        }
    }

    public void ReportGreenGasGiantUploads(GreenGasGiantPublicationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        foreach (GreenGasGiantCandidate candidate in result.Published)
        {
            ShowMessage($"Congrats, {candidate.Tag} GGG uploaded!");
        }
    }

    public void ShowBannerPreference(bool enabled)
    {
        ShowMessage(
            enabled ? "Adding embedded banner to future screenshots" : "Future screenshots will have no embedded banner"
        );
    }

    public void ShowOverlayInteraction(bool enabled)
    {
        ShowMessage(enabled ? "Overlay mouse interaction enabled" : "Overlay mouse interaction disabled");
    }

    public void ShowMessage(string message)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        string text = message.Trim();
        DateTimeOffset expires = timeProvider.GetUtcNow() + MessageDuration;
        Messages = Messages
            .Where(existing => !string.Equals(existing.Text, text, StringComparison.Ordinal))
            .Append(new NotificationMessageViewModel(text, expires))
            .ToArray();
        OnPropertyChanged(nameof(ProgressPercent));
    }

    internal void UpdateMessage(string text, string replacement)
    {
        Messages =
            replacement.Length == 0
                ? Messages.Where(message => message.Text != text).ToArray()
                : Messages
                    .Select(message => message.Text == text ? message with { Text = replacement } : message)
                    .ToArray();
        OnPropertyChanged(nameof(ProgressPercent));
    }

    public void Refresh()
    {
        if (Messages.Count == 0)
        {
            return;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        NotificationMessageViewModel[] active = Messages.Where(message => message.ExpiresAtUtc > now).ToArray();
        if (active.Length != Messages.Count)
        {
            Messages = active;
        }

        OnPropertyChanged(nameof(ProgressPercent));
    }

    private void ResetMaterials(JsonElement root)
    {
        materials.Clear();
        foreach (string? category in new[] { "Raw", "Manufactured", "Encoded" })
        {
            if (!root.TryGetProperty(category, out JsonElement entries) || entries.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (JsonElement entry in entries.EnumerateArray())
            {
                string? name = GetString(entry, "Name");
                int? count = GetInt32(entry, "Count");
                if (string.IsNullOrWhiteSpace(name) || count is null)
                {
                    continue;
                }

                materials[GetMaterialKey(category, name)] = new MaterialState(
                    GetString(entry, "Name_Localised") ?? name,
                    Math.Max(0, count.Value)
                );
            }
        }
    }

    private void ApplyMaterialCollected(JsonElement root, bool allowNotifications)
    {
        string? category = GetString(root, "Category");
        string? name = GetString(root, "Name");
        int? count = GetInt32(root, "Count");
        if (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(name) || count is not > 0)
        {
            return;
        }

        string key = GetMaterialKey(category, name);
        MaterialState? existing = materials.GetValueOrDefault(key);
        string displayName = GetString(root, "Name_Localised") ?? existing?.DisplayName ?? name;
        int total = (int)Math.Clamp((long)(existing?.Count ?? 0) + count.Value, 0, int.MaxValue);
        materials[key] = new MaterialState(displayName, total);
        if (allowNotifications && MaterialCountAfterPickup)
        {
            ShowMessage($"Collected: {count.Value}x {displayName}, new total {total}");
        }
    }

    private void ApplyMaterialTrade(JsonElement root)
    {
        if (
            !root.TryGetProperty("Paid", out JsonElement paidElement)
            || paidElement.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("Received", out JsonElement receivedElement)
            || receivedElement.ValueKind != JsonValueKind.Object
            || TryReadMaterialAdjustment(paidElement, "Quantity") is not { } paid
            || TryReadMaterialAdjustment(receivedElement, "Quantity") is not { } received
        )
        {
            return;
        }

        string paidKey = GetMaterialKey(paid.Category, paid.Name);
        if (!materials.TryGetValue(paidKey, out MaterialState? paidState))
        {
            return;
        }

        materials[paidKey] = paidState with { Count = Math.Max(0, paidState.Count - paid.Count) };
        ApplyMaterialIncrease(received);
    }

    private void ApplyTechnologyBroker(JsonElement root)
    {
        if (!root.TryGetProperty("Materials", out JsonElement entries) || entries.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement entry in entries.EnumerateArray())
        {
            if (
                entry.ValueKind != JsonValueKind.Object
                || TryReadMaterialAdjustment(entry, "Count") is not { } material
            )
            {
                continue;
            }

            string key = GetMaterialKey(material.Category, material.Name);
            if (materials.TryGetValue(key, out MaterialState? existing))
            {
                materials[key] = existing with { Count = Math.Max(0, existing.Count - material.Count) };
            }
        }
    }

    private void ApplyMaterialIncrease(MaterialAdjustment material)
    {
        string key = GetMaterialKey(material.Category, material.Name);
        MaterialState? existing = materials.GetValueOrDefault(key);
        materials[key] = new MaterialState(
            material.DisplayName ?? existing?.DisplayName ?? material.Name,
            (int)Math.Min(int.MaxValue, (long)(existing?.Count ?? 0) + material.Count)
        );
    }

    private static MaterialAdjustment? TryReadMaterialAdjustment(JsonElement root, string countProperty)
    {
        string? category = GetString(root, "Category");
        string? name = GetString(root, "Material") ?? GetString(root, "Name");
        int? count = GetInt32(root, countProperty);
        return string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(name) || count is not > 0
            ? null
            : new MaterialAdjustment(
                category,
                name,
                GetString(root, "Material_Localised") ?? GetString(root, "Name_Localised"),
                count.Value
            );
    }

    private void ApplyCargoDepot(JsonElement root)
    {
        string? updateType = GetString(root, "UpdateType");
        int? delivered = GetInt32(root, "ItemsDelivered");
        int? total = GetInt32(root, "TotalItemsToDeliver");
        string? cargoType = GetString(root, "CargoType");
        if (
            !string.Equals(updateType, "Deliver", StringComparison.Ordinal)
            || delivered is null
            || total is null
            || delivered.Value >= total.Value
            || string.IsNullOrWhiteSpace(cargoType)
        )
        {
            return;
        }

        ShowMessage($"Deliver {cargoType}: {total.Value - delivered.Value} units remaining");
    }

    /// <summary>Updates the cached presentation rows whenever the active messages or their limit changes.</summary>
    private void RefreshVisibleMessages()
    {
        visibleMessages = OverlayListRetention.Keep(visibleMessages, Messages.TakeLast(VisibleMessageLimit).ToArray());
        OnPropertyChanged(nameof(VisibleMessages));
    }

    /// <summary>Applies preference changes, refreshes visible rows, and reports persistence failures without losing session choices.</summary>
    private void Update(NotificationPreferences updated)
    {
        if (preferences == updated)
        {
            return;
        }

        preferences = updated;
        RefreshVisibleMessages();
        OnPropertyChanged(string.Empty);
        if (!Enabled && Messages.Count > 0)
        {
            Messages = [];
        }

        try
        {
            settingsStore.Save(preferences);
            SettingsStatus = string.Empty;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SettingsStatus =
                "Notification preferences changed for this session " + "but could not be saved: " + exception.Message;
        }
    }

    private static string? GetString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static int? GetInt32(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out JsonElement value) && value.TryGetInt32(out int result)
            ? result
            : null;
    }

    private static string GetMaterialKey(string category, string name)
    {
        return category + "\0" + name;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private sealed record MaterialState(string DisplayName, int Count);

    private sealed record MaterialAdjustment(string Category, string Name, string? DisplayName, int Count);
}

public sealed record NotificationMessageViewModel(string Text, DateTimeOffset ExpiresAtUtc);

public sealed record BoxelSearchNotificationState(
    bool IsActive,
    BoxelCompletionMode CompletionMode,
    int CompletedSystems,
    int TotalSystems,
    bool CurrentSystemsComplete,
    string? NextSystem
);
