using SrvSurvey.Desktop.Input;

namespace SrvSurvey.Desktop.Tests.Input;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class VrControllerInputServiceTests
{
    [Fact]
    public void TriggersSingleAndMultiButtonVrChordsAndTracksPollingRequirement()
    {
        ShortcutCaptureSession.ResetForTesting();
        try
        {
            var bindings = GlobalInputSettings.Default.Bindings.ToDictionary();
            var service = new VrControllerInputService(GlobalInputSettings.Default with { Bindings = bindings });
            Assert.False(service.NeedsVrShortcutPolling);

            bindings[GlobalInputAction.ToggleVrOverlayInteraction] = "VrLX";
            bindings[GlobalInputAction.ResetVr] = "VrLGrip VrLY";
            service.Update(GlobalInputSettings.Default with { Bindings = bindings });
            Assert.True(service.NeedsVrShortcutPolling);

            List<GlobalInputActionTriggeredEventArgs> triggered = [];
            service.ActionTriggered += (_, args) => triggered.Add(args);

            service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: true));
            Assert.Empty(triggered);
            service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: false));

            GlobalInputActionTriggeredEventArgs first = Assert.Single(triggered);
            Assert.Equal(GlobalInputAction.ToggleVrOverlayInteraction, first.Action);
            Assert.Equal("VrLX", first.Chord);

            service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrLGrip, IsPressed: true));
            service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrLY, IsPressed: true));
            service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrLY, IsPressed: false));
            service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrLGrip, IsPressed: false));

            Assert.Equal(2, triggered.Count);
            Assert.Equal(GlobalInputAction.ResetVr, triggered[1].Action);
            Assert.Equal("VrLGrip VrLY", triggered[1].Chord);
        }
        finally
        {
            ShortcutCaptureSession.ResetForTesting();
        }
    }

    [Fact]
    public void RoutesVrButtonsToShortcutCaptureAndRespectsSuppressionAndReset()
    {
        ShortcutCaptureSession.ResetForTesting();
        try
        {
            var bindings = GlobalInputSettings.Default.Bindings.ToDictionary();
            bindings[GlobalInputAction.ToggleVrOverlayInteraction] = "VrRA";
            bool suppress = true;
            var service = new VrControllerInputService(
                GlobalInputSettings.Default with
                {
                    Bindings = bindings,
                },
                suppressShortcuts: () => suppress
            );
            List<GlobalInputActionTriggeredEventArgs> triggered = [];
            service.ActionTriggered += (_, args) => triggered.Add(args);

            // Suppressed during desktop text entry.
            service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrRA, IsPressed: true));
            service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrRA, IsPressed: false));
            Assert.Empty(triggered);

            // Active shortcut capture intercepts events with VrControllerTokens.DeviceId even without VR bindings.
            var unconfigured = new VrControllerInputService(GlobalInputSettings.Default);
            Assert.False(unconfigured.NeedsVrShortcutPolling);
            object owner = new();
            List<ControllerInputChange> captured = [];
            ShortcutCaptureSession.Begin(owner, captured.Add);
            try
            {
                Assert.True(unconfigured.NeedsVrShortcutPolling);
                suppress = false;
                service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: true));
                service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: false));
                Assert.Equal(2, captured.Count);
                Assert.All(captured, item => Assert.Equal(VrControllerTokens.DeviceId, item.DeviceId));
                Assert.Empty(triggered);
            }
            finally
            {
                ShortcutCaptureSession.End(owner);
            }

            // Reset clears in-progress held buttons so a later release does not trigger.
            suppress = false;
            service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrRA, IsPressed: true));
            service.Reset();
            service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrRA, IsPressed: false));
            Assert.Empty(triggered);

            // Native cancellation/reset event clears held buttons without firing the bound shortcut, and forwards reset to capture.
            service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrRA, IsPressed: true));
            service.ProcessButtonEvent(VrControllerButtonEvent.Reset);
            service.ProcessButtonEvent(new VrControllerButtonEvent(VrControllerButton.VrRA, IsPressed: false));
            Assert.Empty(triggered);

            ShortcutCaptureSession.Begin(owner, captured.Add);
            try
            {
                captured.Clear();
                service.ProcessButtonEvent(VrControllerButtonEvent.Reset);
                ControllerInputChange resetChange = Assert.Single(captured);
                Assert.True(resetChange.IsReset);
                Assert.Equal(VrControllerTokens.DeviceId, resetChange.DeviceId);
            }
            finally
            {
                ShortcutCaptureSession.End(owner);
            }
        }
        finally
        {
            ShortcutCaptureSession.ResetForTesting();
        }
    }
}
