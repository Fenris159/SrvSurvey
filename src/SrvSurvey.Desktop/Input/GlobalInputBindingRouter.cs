namespace SrvSurvey.Desktop.Input;

public sealed class GlobalInputBindingRouter
{
    private RouteTable routeTable = RouteTable.Empty;

    public GlobalInputBindingRouter(GlobalInputSettings settings)
    {
        Update(settings);
    }

    public bool HasVrControllerBindings => Volatile.Read(ref routeTable).HasVrControllerBindings;

    public void Update(GlobalInputSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var unqualified = new Dictionary<string, GlobalInputAction>(StringComparer.OrdinalIgnoreCase);
        var scoped = new List<DeviceScopedRoute>();
        bool hasVrBindings = false;

        foreach (GlobalInputAction action in GlobalInputActionCatalog.All.Select(definition => definition.Action))
        {
            string? configured = settings.Bindings.GetValueOrDefault(action);
            if (!InputChord.TryNormalize(configured, out string? chord))
            {
                continue;
            }

            if (InputChord.IsVrControllerChord(chord))
            {
                hasVrBindings = true;
                unqualified.TryAdd(chord, action);
                continue;
            }

            string? scopedDeviceId = settings.BindingDevices.GetValueOrDefault(action);
            if (
                !string.IsNullOrWhiteSpace(scopedDeviceId)
                && !SdlControllerDeviceProvider.IsAllControllersSelection(scopedDeviceId)
                && InputChord.IsSdlControllerChord(chord)
            )
            {
                if (
                    !scoped.Any(existing =>
                        string.Equals(existing.DeviceId, scopedDeviceId, StringComparison.Ordinal)
                        && string.Equals(existing.Chord, chord, StringComparison.OrdinalIgnoreCase)
                    )
                )
                {
                    scoped.Add(new DeviceScopedRoute(scopedDeviceId, chord, action));
                }
                continue;
            }

            unqualified.TryAdd(chord, action);
        }

        Volatile.Write(ref routeTable, new RouteTable(unqualified, scoped, hasVrBindings));
    }

    public bool TryResolve(string chord, out GlobalInputAction action) =>
        TryResolve(chord, deviceId: null, out action, device: null);

    public bool TryResolve(
        string chord,
        string? deviceId,
        out GlobalInputAction action,
        ControllerDeviceInfo? device = null
    )
    {
        action = default;
        if (!InputChord.TryNormalize(chord, out string? normalized))
        {
            return false;
        }

        RouteTable table = Volatile.Read(ref routeTable);
        if (TryResolveScoped(table.Scoped, normalized, deviceId, device, out action))
        {
            return true;
        }

        return table.Unqualified.TryGetValue(normalized, out action);
    }

    private static bool TryResolveScoped(
        IReadOnlyList<DeviceScopedRoute> scoped,
        string normalizedChord,
        string? deviceId,
        ControllerDeviceInfo? device,
        out GlobalInputAction action
    )
    {
        action = default;
        if (scoped.Count == 0 || (string.IsNullOrWhiteSpace(deviceId) && device is null))
        {
            return false;
        }

        DeviceScopedRoute? exactMatch = scoped.FirstOrDefault(route =>
            string.Equals(route.Chord, normalizedChord, StringComparison.OrdinalIgnoreCase)
            && string.Equals(route.DeviceId, deviceId, StringComparison.Ordinal)
        );
        if (exactMatch is not null)
        {
            action = exactMatch.Action;
            return true;
        }

        if (device is null)
        {
            return false;
        }

        DeviceScopedRoute? aliasMatch = scoped.FirstOrDefault(route =>
            string.Equals(route.Chord, normalizedChord, StringComparison.OrdinalIgnoreCase)
            && device.MatchesId(route.DeviceId)
        );
        if (aliasMatch is not null)
        {
            action = aliasMatch.Action;
            return true;
        }

        DeviceScopedRoute? baseMatch = scoped.FirstOrDefault(route =>
            string.Equals(route.Chord, normalizedChord, StringComparison.OrdinalIgnoreCase)
            && device.MatchesBaseId(route.DeviceId)
        );
        if (baseMatch is not null)
        {
            action = baseMatch.Action;
            return true;
        }

        return false;
    }

    private sealed record DeviceScopedRoute(string DeviceId, string Chord, GlobalInputAction Action);

    private sealed record RouteTable(
        Dictionary<string, GlobalInputAction> Unqualified,
        IReadOnlyList<DeviceScopedRoute> Scoped,
        bool HasVrControllerBindings
    )
    {
        public static RouteTable Empty { get; } =
            new(new Dictionary<string, GlobalInputAction>(StringComparer.OrdinalIgnoreCase), [], false);
    }
}
