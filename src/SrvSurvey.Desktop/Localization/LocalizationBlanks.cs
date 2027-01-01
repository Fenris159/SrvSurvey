using System.Globalization;
using System.Text.RegularExpressions;

namespace SrvSurvey.Desktop.Localization;

/// <summary>
/// Tells what the blanks of a text can hold. Most of them hold a name or a number, which stays as it is. A few hold a
/// label or a message of the app, which is translated.
/// </summary>
internal static class LocalizationBlanks
{
    private static readonly HashSet<string> TextsWithSomeonesWords = new(StringComparer.Ordinal)
    {
        "Active journey: {0}.",
        "Copied {0}: {1}",
        "Loaded journey: {0}.",
    };

    /// <summary>
    /// Texts that are only translated where they are built. A displayed text is not compared with them, because "Saved
    /// Trip for Canonn." and "Saved Colonia (return)." would seem to have two blanks, although they show one name.
    /// </summary>
    private static readonly HashSet<string> TextsTranslatedWhereBuilt = new(StringComparer.Ordinal)
    {
        "Discovered by {0} on {1}",
        "Saved {0} for {1}.",
        "Saved {0} ({1}).{2}",
    };

    /// <summary>Texts that end with the reason for a failure, although their own words do not mention one.</summary>
    private static readonly HashSet<string> TextsWithReason = new(StringComparer.Ordinal)
    {
        "Commander quest history: {0}",
        "Quest catalog: {0}",
        "{0}, line {1}: {2}",
    };

    /// <summary>A blank after a colon, next to a sentence before it, or in front of a sentence.</summary>
    private static readonly Regex PossibleMessage = new(
        @"(?<=: |[.!?…] ?)\{(\d+)\}|^\{(\d+)\}(?= [A-Z])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    private static readonly Regex FailureWords = new(
        @"\b(?:cannot|denied|dropped|errors?|failed|ignored|inaccessible|invalid|isolated|lost|malformed|not|paused|pending|rejected|retained|retry|skipped|stopped|unable|unavailable|unchanged|unhandled|warnings?|without)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(1)
    );

    /// <summary>
    /// Blanks that always hold a short label of the app, such as a panel name or a service. SrvSurvey.Core cannot
    /// translate a label before it goes into a text, and some status messages stay in English until they are shown.
    /// </summary>
    private static readonly Dictionary<string, int[]> Labels = new(StringComparer.Ordinal)
    {
        {
            "A {0} marker is already {1} m from that position. Bearing-and-distance placements must be more than {2} m apart; use the 'here' command to deliberately record an overlapping deposit.",
            [0]
        },
        { "Added {0} ({1} amount, {2} density) {3}. Map: {4}", [0, 1, 2, 3] },
        { "Appears in: {0}", [0] },
        { "Cancelled the {0} deposit boundary trace.", [0] },
        { "Catalogs updated this session: {0}", [0] },
        { "Choose a valid {0}.", [0] },
        { "Discord accepted the message, but its confirmation has {0}. See Diagnostics → Logs.", [0] },
        { "EDDN dropped {0} without retry: {1}", [1] },
        { "EDDN skipped FSSSignalDiscovered batch: {0}", [0] },
        { "EDDN skipped {0}: {1}", [1] },
        { "EDDN skipped {0}: {1}.", [1] },
        { "EDDN upload for {0} will retry after {1}: {2}", [2] },
        {
            "Identifies an imported route destination classified as {0}. The marker appears immediately before the body name.",
            [0]
        },
        { "Ignored legacy {0} at {1}: {2} Embedded reference data remains active.", [0] },
        { "Complete the {0} pairing steps while SrvSurvey checks the runtime.", [0] },
        { "Moved the nearest {0} marker {1} m to your current position.", [0] },
        { "No {0} marker is within {1} m of your current position.", [0] },
        { "Removed the nearest {0} marker ({1} m away).", [0] },
        { "Screenshot {0} was not converted; it remains pending and the original is retained: {1}", [0] },
        { "Screenshot {0} was not converted; the original is retained: {1}", [0] },
        { "Set the nearest {0} marker to {1} rig{2} ({3} m away).", [0] },
        { "Start {0} and complete the pairing checklist.", [0] },
        {
            "The {0} for {1} changed in another editor or instance. No changes were saved; reopen the editor to choose the desired value.",
            [0, 1]
        },
        {
            "The {0} profile value limit of {1} was exceeded by {2}. Large JSON files in systems or mining-search-cache can exceed this limit.",
            [0, 2]
        },
        {
            "The imported commander preference '{0}' was not applied because {1}. Automatic newest-journal selection remains active.",
            [1]
        },
        { "Toggle {0} visibility", [0] },
        {
            "Tracing the {0} deposit boundary. Drive its edge and return within {1} m of the starting point to finish.",
            [0]
        },
        { "Update {0} installed successfully.{1}", [1] },
        { "Update {0} was rolled back; the previous installation was restored.{1}", [1] },
        { "Wayland screen capture for {0} is turned off in Settings → Application.", [0] },
        { "When off, the {0} panel is rendered inactive and is not visible until toggled on.", [0] },
        { "{0} Platinum Spots++ results · {1} · {2}.", [2] },
        { "{0} appearance", [0] },
        { "{0} boundary complete. {1} suggested rig position{2} mapped.", [0] },
        { "{0} exceeds the carrier's {1} tonne capacity.", [0] },
        { "{0} hex color", [0] },
        { "{0} include outdated stock older than {1} days. These are estimates; verify stock before travelling.", [0] },
        { "{0} is outside the allowed range.", [0] },
        { "{0} is required.", [0] },
        {
            "{0} landable bodies for {1}. {2} nearby sell systems with short mining loops. Best sell from {3}.{4}",
            [1, 3]
        },
        { "{0} landable bodies for {1}. {2} sell systems, best viable price first. Best sell from {3}.{4}", [1, 3] },
        {
            "{0} landable bodies for {1}. {2} sell systems, daily commodity value order. Best sell from {3}.{4}",
            [1, 3]
        },
        { "{0} locations, best sell price first. {1}. {2}", [1] },
        { "{0} matching rings · {1} · {2} · online page {3}.", [2] },
        { "{0} must be a number.", [0] },
        { "{0} opacity", [0] },
        { "{0} opacity set to {1}%. Use the top ✓ to save and close.", [0] },
        { "{0} prices for {1}.{2}", [0, 1] },
        { "{0} uploaded {1} {2} in the previous 15-minute activity window.", [2] },
        { "{0} · Tier {1}: {2}", [0] },
        { "{0}: {1}, {2} g, {3} ls", [1] },
        { "{0}: {1}, {2} g, {3} ls, {4}", [1, 4] },
    };

    /// <summary>Gets every text with a blank for a label and the numbers of these blanks.</summary>
    internal static IReadOnlyDictionary<string, int[]> AllLabels => Labels;

    internal static IReadOnlyList<int> LabelsIn(string source) => Labels.GetValueOrDefault(source) ?? [];

    /// <summary>
    /// Gets the numbers of the blanks that hold a message of the app. After a colon this is only the reason for a
    /// failure, as in "Export failed: {0}", because "Loaded journey: {0}." and similar texts show a name there.
    /// </summary>
    internal static IEnumerable<int> MessagesIn(string source) =>
        CanHoldSomeonesWords(source)
            ? []
            : PossibleMessage
                .Matches(source)
                .Where(blank => HoldsMessage(source, source[..blank.Index]))
                .Select(blank => int.Parse(blank.ValueSpan.Trim("{}"), CultureInfo.InvariantCulture));

    private static bool HoldsMessage(string source, string textBefore) =>
        !textBefore.EndsWith(": ", StringComparison.Ordinal)
        || FailureWords.IsMatch(textBefore)
        || TextsWithReason.Contains(source);

    /// <summary>Gets the texts that are listed here, so that a changed text cannot leave an old entry behind.</summary>
    internal static IEnumerable<string> ListedTexts =>
        [.. TextsWithSomeonesWords, .. TextsTranslatedWhereBuilt, .. TextsWithReason, .. Labels.Keys];

    /// <summary>Gets whether a displayed text must not be compared with this text.</summary>
    internal static bool IsTranslatedWhereBuilt(string source) => TextsTranslatedWhereBuilt.Contains(source);

    /// <summary>Gets whether a blank can hold a note or a name that could read like a sentence of the app.</summary>
    internal static bool CanHoldSomeonesWords(string source) => TextsWithSomeonesWords.Contains(source);
}
