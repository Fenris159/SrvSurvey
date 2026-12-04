using SrvSurvey.Desktop.Input;

namespace SrvSurvey.Desktop.Tests.Input;

public sealed class GlobalInputBindingRouterTests
{
    [Fact]
    public void ResolvesConfiguredChordAfterCanonicalization()
    {
        GlobalInputSettings settings = GlobalInputSettings.Default with
        {
            Bindings = GlobalInputSettings.Default.Bindings.ToDictionary(entry => entry.Key, entry => entry.Value),
        };
        var bindings = settings.Bindings.ToDictionary();
        bindings[GlobalInputAction.CopyNextBoxel] = "ctrl alt x";
        var router = new GlobalInputBindingRouter(settings with { Bindings = bindings });

        Assert.True(router.TryResolve("ALT CTRL X", out GlobalInputAction action));
        Assert.Equal(GlobalInputAction.CopyNextBoxel, action);
    }

    [Fact]
    public void FirstCatalogActionWinsDuplicateChord()
    {
        var bindings = GlobalInputSettings.Default.Bindings.ToDictionary();
        bindings[GlobalInputAction.ToggleAllVisibility] = "ALT X";
        bindings[GlobalInputAction.CopyNextBoxel] = "ALT X";
        var router = new GlobalInputBindingRouter(GlobalInputSettings.Default with { Bindings = bindings });

        Assert.True(router.TryResolve("ALT X", out GlobalInputAction action));
        Assert.Equal(GlobalInputAction.ToggleAllVisibility, action);
    }

    [Fact]
    public void ResolvesNamedKeysWithoutCaseSensitivity()
    {
        var bindings = GlobalInputSettings.Default.Bindings.ToDictionary();
        bindings[GlobalInputAction.ToggleAllVisibility] = "ctrl oemcomma";
        var router = new GlobalInputBindingRouter(GlobalInputSettings.Default with { Bindings = bindings });

        Assert.True(router.TryResolve("CTRL Oemcomma", out GlobalInputAction action));
        Assert.Equal(GlobalInputAction.ToggleAllVisibility, action);
    }

    [Fact]
    public void ResolvesSameButtonChordDifferentlyPerDeviceWithLegacyUnqualifiedFallback()
    {
        var bindings = GlobalInputSettings.Default.Bindings.ToDictionary();
        bindings[GlobalInputAction.ToggleAllVisibility] = "B4";
        bindings[GlobalInputAction.ToggleVrOverlayInteraction] = "B4";
        bindings[GlobalInputAction.CopyNextBoxel] = "B2";
        bindings[GlobalInputAction.ResetVr] = "VrLX";
        var bindingDevices = new Dictionary<GlobalInputAction, string>
        {
            [GlobalInputAction.ToggleAllVisibility] = "usb:231d:0200:0001:VKB Stick",
            [GlobalInputAction.ToggleVrOverlayInteraction] = "usb:3344:40cc:0001:Virpil Throttle",
        };
        var router = new GlobalInputBindingRouter(
            GlobalInputSettings.Default with
            {
                Bindings = bindings,
                BindingDevices = bindingDevices,
            }
        );

        Assert.True(router.HasVrControllerBindings);
        Assert.True(router.TryResolve("B4", "usb:231d:0200:0001:VKB Stick", out GlobalInputAction stickAction));
        Assert.Equal(GlobalInputAction.ToggleAllVisibility, stickAction);

        Assert.True(
            router.TryResolve("B4", "usb:3344:40cc:0001:Virpil Throttle", out GlobalInputAction throttleAction)
        );
        Assert.Equal(GlobalInputAction.ToggleVrOverlayInteraction, throttleAction);

        // A third controller pressing B4 does not trigger either device-scoped action.
        Assert.False(router.TryResolve("B4", "usb:045e:028e:0110:Xbox Pad", out _));
        // Unqualified controller chord B2 still resolves for any controller.
        Assert.True(router.TryResolve("B2", "usb:045e:028e:0110:Xbox Pad", out GlobalInputAction legacyAction));
        Assert.Equal(GlobalInputAction.CopyNextBoxel, legacyAction);

        // Device alias matching via ControllerDeviceInfo resolves fallback/legacy IDs too.
        var stickWithAlias = new ControllerDeviceInfo(
            "usb:231d:0200:0001:VKB Stick#uniq=abc",
            "VKB Stick",
            "FlightStick",
            1,
            LegacyPathId: "usb:231d:0200:0001:VKB Stick"
        );
        Assert.True(router.TryResolve("B4", stickWithAlias.Id, out GlobalInputAction aliasAction, stickWithAlias));
        Assert.Equal(GlobalInputAction.ToggleAllVisibility, aliasAction);
    }
}
