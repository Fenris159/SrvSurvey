namespace SrvSurvey.Desktop.Input;

public enum VrControllerButton
{
    VrLX = 0,
    VrLY = 1,
    VrLMenu = 2,
    VrLStick = 3,
    VrLGrip = 4,
    VrLTrigger = 5,
    VrRA = 6,
    VrRB = 7,
    VrRMenu = 8,
    VrRStick = 9,
    VrRGrip = 10,
    VrRTrigger = 11,
}

public sealed record VrControllerButtonEvent(VrControllerButton Button, bool IsPressed, bool IsReset = false)
{
    public static VrControllerButtonEvent Reset { get; } = new(default, IsPressed: false, IsReset: true);
}

public static class VrControllerTokens
{
    public const string DeviceId = ":vr-openxr";
    public const uint ResetButtonCode = 0xFFu;

    private static readonly Dictionary<string, VrControllerButton> ButtonsByName = Enum.GetValues<VrControllerButton>()
        .ToDictionary(button => button.ToString(), button => button, StringComparer.OrdinalIgnoreCase);

    public static bool TryParse(string? token, out VrControllerButton button)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            button = default;
            return false;
        }

        return ButtonsByName.TryGetValue(token, out button);
    }

    public static string ToToken(VrControllerButton button) => button.ToString();
}
