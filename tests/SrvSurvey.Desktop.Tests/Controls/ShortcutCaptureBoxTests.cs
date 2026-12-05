using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SrvSurvey.Desktop.Controls;
using SrvSurvey.Desktop.Input;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Tests.Controls;

[Collection(AvaloniaHeadlessTestCollection.Name)]
public sealed class ShortcutCaptureBoxTests
{
    [AvaloniaFact]
    public void UsesTheStandardTextBoxThemeAndRendersAtUsableSize()
    {
        var capture = new ShortcutCaptureBox { Width = 220, Chord = "CTRL K" };
        var window = new Window { Content = capture };
        try
        {
            window.Show();

            Assert.Equal(typeof(TextBox), capture.GetType().BaseType);
            Assert.Equal(220, capture.Bounds.Width);
            Assert.True(capture.Bounds.Height >= 20);
            Assert.Equal("CTRL K", capture.Text);
            WriteableBitmap? frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            string? outputPath = Environment.GetEnvironmentVariable("SRVSURVEY_SHORTCUT_CAPTURE_RENDER_OUTPUT");
            if (!string.IsNullOrWhiteSpace(outputPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                frame.Save(outputPath, PngBitmapEncoderOptions.Default);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void HeldCombinationPreviewsLiveAndCommitsAfterEveryKeyIsReleased()
    {
        var capture = new ShortcutCaptureBox { Chord = "ALT X" };

        capture.BeginCapture();
        capture.CaptureKeyDown(Key.LeftCtrl);
        Assert.Equal("CTRL", capture.Text);
        Assert.Equal("ALT X", capture.Chord);
        capture.CaptureKeyDown(Key.LeftShift);
        capture.CaptureKeyDown(Key.K);
        Assert.Equal("CTRL SHIFT K", capture.Text);
        Assert.Equal("ALT X", capture.Chord);

        capture.CaptureKeyUp(Key.K);
        capture.CaptureKeyUp(Key.LeftShift);
        Assert.True(capture.IsCapturing);
        Assert.Equal("ALT X", capture.Chord);
        capture.CaptureKeyUp(Key.LeftCtrl);

        Assert.False(capture.IsCapturing);
        Assert.Equal("CTRL SHIFT K", capture.Chord);
        Assert.Equal("CTRL SHIFT K", capture.Text);
    }

    [AvaloniaTheory]
    [InlineData(Key.F5, KeyModifiers.Control | KeyModifiers.Alt, "ALT CTRL F5")]
    [InlineData(Key.F5, KeyModifiers.Control, "CTRL F5")]
    [InlineData(Key.Q, KeyModifiers.Alt | KeyModifiers.Shift, "ALT SHIFT Q")]
    [InlineData(Key.D1, KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Shift, "ALT CTRL SHIFT D1")]
    public void CapturesModifiersReportedOnTheKeyEvent(Key key, KeyModifiers modifiers, string expected)
    {
        var capture = new ShortcutCaptureBox { Chord = "ALT X" };
        capture.BeginCapture();

        capture.RaiseEvent(
            new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = key,
                KeyModifiers = modifiers,
            }
        );
        capture.RaiseEvent(
            new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyUpEvent,
                Key = key,
                KeyModifiers = modifiers,
            }
        );

        Assert.Equal(expected, capture.Chord);
    }

    [AvaloniaFact]
    public void EscapeCancelsAndDeleteOrBackspaceClears()
    {
        var capture = new ShortcutCaptureBox { Chord = "ALT X" };

        capture.BeginCapture();
        capture.CaptureKeyDown(Key.LeftCtrl);
        capture.CaptureKeyDown(Key.Escape);
        Assert.False(capture.IsCapturing);
        Assert.Equal("ALT X", capture.Chord);
        Assert.Equal("ALT X", capture.Text);

        capture.BeginCapture();
        capture.CaptureKeyDown(Key.Delete);
        Assert.Empty(capture.Chord);

        capture.Chord = "SHIFT Y";
        capture.BeginCapture();
        capture.CaptureKeyDown(Key.Back);
        Assert.Empty(capture.Chord);
    }

    [AvaloniaFact]
    public void SpecialKeysUseGlobalHookChordNames()
    {
        var capture = new ShortcutCaptureBox();

        capture.BeginCapture();
        capture.CaptureKeyDown(Key.LeftCtrl);
        capture.CaptureKeyDown(Key.OemPlus);
        capture.CaptureKeyUp(Key.OemPlus);
        capture.CaptureKeyUp(Key.LeftCtrl);

        Assert.Equal("CTRL +", capture.Chord);
    }

    [AvaloniaFact]
    public void CommittedChordWritesThroughTheTwoWayViewModelBinding()
    {
        string saved = string.Empty;
        var viewModel = new InputBindingViewModel(
            GlobalInputActionCatalog.Get(GlobalInputAction.MapZoomIn),
            "CTRL +",
            (_, chord) => saved = chord
        );
        var capture = new ShortcutCaptureBox();
        capture.Bind(
            ShortcutCaptureBox.ChordProperty,
            new Binding(nameof(InputBindingViewModel.Chord)) { Source = viewModel, Mode = BindingMode.TwoWay }
        );

        capture.BeginCapture();
        capture.CaptureKeyDown(Key.LeftAlt);
        capture.CaptureKeyDown(Key.Z);
        capture.CaptureKeyUp(Key.Z);
        capture.CaptureKeyUp(Key.LeftAlt);

        Assert.Equal("ALT Z", viewModel.Chord);
        Assert.Equal("ALT Z", saved);
    }

    [AvaloniaFact]
    public void ControllerChordPreviewsAndWritesThroughTheBinding()
    {
        string saved = string.Empty;
        var viewModel = new InputBindingViewModel(
            GlobalInputActionCatalog.Get(GlobalInputAction.MapZoomIn),
            "CTRL +",
            (_, chord) => saved = chord
        );
        var capture = new ShortcutCaptureBox();
        capture.Bind(
            ShortcutCaptureBox.ChordProperty,
            new Binding(nameof(InputBindingViewModel.Chord)) { Source = viewModel, Mode = BindingMode.TwoWay }
        );

        capture.BeginCapture();
        Assert.True(ShortcutCaptureSession.TryCapture(new ControllerInputChange("B2", IsPressed: true)));
        Assert.True(ShortcutCaptureSession.TryCapture(new ControllerInputChange("B1", IsPressed: true)));
        Assert.Equal("B1 B2", capture.Text);
        Assert.Equal("CTRL +", capture.Chord);

        Assert.True(ShortcutCaptureSession.TryCapture(new ControllerInputChange("B2", IsPressed: false)));

        Assert.False(capture.IsCapturing);
        Assert.Equal("B1 B2", viewModel.Chord);
        Assert.Equal("B1 B2", saved);
    }

    [AvaloniaFact]
    public void ControllerCaptureLocksFirstDeviceSavesDeviceIdSupportsSameChordRebindAndRevertsBothOnEscape()
    {
        string savedChord = string.Empty;
        string? savedDeviceId = null;
        var viewModel = new InputBindingViewModel(
            GlobalInputActionCatalog.Get(GlobalInputAction.ToggleVrOverlayInteraction),
            "CTRL +",
            deviceId: null,
            (_, chord, deviceId) =>
            {
                savedChord = chord;
                savedDeviceId = deviceId;
            }
        );
        var capture = new ShortcutCaptureBox();
        capture.Bind(
            ShortcutCaptureBox.ChordProperty,
            new Binding(nameof(InputBindingViewModel.Chord)) { Source = viewModel, Mode = BindingMode.TwoWay }
        );
        capture.Bind(
            ShortcutCaptureBox.DeviceIdProperty,
            new Binding(nameof(InputBindingViewModel.DeviceId)) { Source = viewModel, Mode = BindingMode.TwoWay }
        );

        // Stray release before any press is ignored; once stick presses B4, throttle noise is ignored.
        capture.BeginCapture();
        Assert.True(
            ShortcutCaptureSession.TryCapture(new ControllerInputChange("B9", IsPressed: false, "device-noise"))
        );
        Assert.True(
            ShortcutCaptureSession.TryCapture(new ControllerInputChange("B4", IsPressed: true, "device-stick"))
        );
        Assert.True(
            ShortcutCaptureSession.TryCapture(new ControllerInputChange("B1", IsPressed: true, "device-throttle"))
        );
        Assert.True(
            ShortcutCaptureSession.TryCapture(new ControllerInputChange("B1", IsPressed: false, "device-throttle"))
        );
        Assert.True(capture.IsCapturing);
        Assert.Equal("B4", capture.Text);

        Assert.True(
            ShortcutCaptureSession.TryCapture(new ControllerInputChange("B4", IsPressed: false, "device-stick"))
        );
        Assert.False(capture.IsCapturing);
        Assert.Equal("B4", viewModel.Chord);
        Assert.Equal("device-stick", viewModel.DeviceId);
        Assert.Equal("B4", savedChord);
        Assert.Equal("device-stick", savedDeviceId);

        // Rebinding the exact same button B4 on a different controller updates DeviceId.
        capture.BeginCapture();
        Assert.True(
            ShortcutCaptureSession.TryCapture(new ControllerInputChange("B4", IsPressed: true, "device-throttle"))
        );
        Assert.True(
            ShortcutCaptureSession.TryCapture(new ControllerInputChange("B4", IsPressed: false, "device-throttle"))
        );
        Assert.Equal("B4", viewModel.Chord);
        Assert.Equal("device-throttle", viewModel.DeviceId);
        Assert.Equal("device-throttle", savedDeviceId);

        // Escape after commit reverts both Chord and DeviceId back to device-stick.
        capture.CaptureKeyDown(Key.Escape);
        Assert.Equal("B4", viewModel.Chord);
        Assert.Equal("device-stick", viewModel.DeviceId);
        Assert.Equal("device-stick", savedDeviceId);

        // Focus-loss reset during VR capture clears preview without committing, then allows a fresh capture.
        capture.BeginCapture();
        Assert.True(
            ShortcutCaptureSession.TryCapture(
                new ControllerInputChange("VrLGrip", IsPressed: true, VrControllerTokens.DeviceId)
            )
        );
        Assert.True(
            ShortcutCaptureSession.TryCapture(
                new ControllerInputChange(string.Empty, IsPressed: false, VrControllerTokens.DeviceId, IsReset: true)
            )
        );
        Assert.True(capture.IsCapturing);
        Assert.Equal("B4", viewModel.Chord);

        // Capturing an OpenXR VR controller chord saves VrLGrip VrLX and clears SDL DeviceId.
        capture.BeginCapture();
        Assert.True(
            ShortcutCaptureSession.TryCapture(
                new ControllerInputChange("VrLGrip", IsPressed: true, VrControllerTokens.DeviceId)
            )
        );
        Assert.True(
            ShortcutCaptureSession.TryCapture(
                new ControllerInputChange("VrLX", IsPressed: true, VrControllerTokens.DeviceId)
            )
        );
        Assert.True(
            ShortcutCaptureSession.TryCapture(
                new ControllerInputChange("VrLX", IsPressed: false, VrControllerTokens.DeviceId)
            )
        );
        Assert.Equal("VrLGrip VrLX", viewModel.Chord);
        Assert.Null(viewModel.DeviceId);
        Assert.Equal("VrLGrip VrLX", savedChord);
        Assert.Null(savedDeviceId);

        // SDL controller disconnect mid-capture resets the per-instance lock so a reconnected SDL instance can capture.
        var initialPad = new ControllerDeviceInfo("usb:045e:028e:0110:Xbox Pad", "Xbox Pad", "Gamepad", 11);
        var reconnectedPad = new ControllerDeviceInfo("usb:045e:028e:0110:Xbox Pad", "Xbox Pad", "Gamepad", 12);
        capture.BeginCapture();
        Assert.True(
            ShortcutCaptureSession.TryCapture(
                new ControllerInputChange("B4", IsPressed: true, initialPad.Id, initialPad.Name, initialPad)
            )
        );
        Assert.Equal("B4", capture.Text);
        // Reset from a different SDL instance does not unlock instance 11.
        Assert.True(
            ShortcutCaptureSession.TryCapture(
                new ControllerInputChange(
                    string.Empty,
                    IsPressed: false,
                    "other",
                    Device: new ControllerDeviceInfo("other", string.Empty, string.Empty, 99),
                    IsReset: true
                )
            )
        );
        Assert.Equal("B4", capture.Text);
        // Disconnect reset matching instance 11 unlocks capture so reconnected instance 12 can commit B2.
        Assert.True(
            ShortcutCaptureSession.TryCapture(
                new ControllerInputChange(
                    string.Empty,
                    IsPressed: false,
                    initialPad.Id,
                    Device: new ControllerDeviceInfo(initialPad.Id, string.Empty, string.Empty, initialPad.InstanceId),
                    IsReset: true
                )
            )
        );
        Assert.True(capture.IsCapturing);
        Assert.True(
            ShortcutCaptureSession.TryCapture(
                new ControllerInputChange("B2", IsPressed: true, reconnectedPad.Id, reconnectedPad.Name, reconnectedPad)
            )
        );
        Assert.True(
            ShortcutCaptureSession.TryCapture(
                new ControllerInputChange(
                    "B2",
                    IsPressed: false,
                    reconnectedPad.Id,
                    reconnectedPad.Name,
                    reconnectedPad
                )
            )
        );
        Assert.False(capture.IsCapturing);
        Assert.Equal("B2", viewModel.Chord);
        Assert.Equal(reconnectedPad.Id, viewModel.DeviceId);

        // An SDL wildcard reset does not disturb an in-progress VR capture, but unlocks an SDL capture.
        capture.BeginCapture();
        Assert.True(
            ShortcutCaptureSession.TryCapture(
                new ControllerInputChange("VrLX", IsPressed: true, VrControllerTokens.DeviceId)
            )
        );
        Assert.True(
            ShortcutCaptureSession.TryCapture(
                new ControllerInputChange(
                    string.Empty,
                    IsPressed: false,
                    SdlControllerDeviceProvider.AllControllersId,
                    IsReset: true
                )
            )
        );
        Assert.Equal("VrLX", capture.Text);
        Assert.True(
            ShortcutCaptureSession.TryCapture(
                new ControllerInputChange("VrLX", IsPressed: false, VrControllerTokens.DeviceId)
            )
        );
        Assert.Equal("VrLX", viewModel.Chord);
        Assert.Null(viewModel.DeviceId);
        ShortcutCaptureSession.ResetForTesting();
    }

    [AvaloniaFact]
    public void SecondEscapeReleasesFocusAfterCancellingCapture()
    {
        var capture = new ShortcutCaptureBox { Chord = "ALT X" };
        var window = new Window { Content = capture };
        try
        {
            window.Show();
            capture.Focus();
            capture.CaptureKeyDown(Key.LeftCtrl);

            capture.CaptureKeyDown(Key.Escape);
            Assert.True(capture.IsFocused);
            Assert.False(capture.IsCapturing);
            Assert.Equal("ALT X", capture.Chord);

            capture.CaptureKeyDown(Key.Escape);

            Assert.False(capture.IsFocused);
            Assert.False(capture.IsCapturing);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CommittedEntryDoesNotRestartUntilItIsClickedAgain()
    {
        var capture = new ShortcutCaptureBox { Chord = "ALT X" };
        var window = new Window { Content = capture };
        try
        {
            window.Show();
            capture.Focus();
            capture.CaptureKeyDown(Key.LeftCtrl);
            capture.CaptureKeyDown(Key.K);
            capture.CaptureKeyUp(Key.K);
            capture.CaptureKeyUp(Key.LeftCtrl);
            Assert.False(capture.IsCapturing);
            Assert.True(capture.IsFocused);

            capture.CaptureKeyDown(Key.Z);

            Assert.False(capture.IsCapturing);
            Assert.Equal("CTRL K", capture.Chord);
            Assert.Equal("CTRL K", capture.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ClickingNonFocusableSpaceCancelsCaptureAndReleasesFocus()
    {
        var capture = new ShortcutCaptureBox { Height = 36, Chord = "ALT X" };
        var window = new Window
        {
            Width = 320,
            Height = 200,
            Content = new StackPanel
            {
                Children =
                {
                    capture,
                    new Border { Height = 120, Background = Brushes.Transparent },
                },
            },
        };
        try
        {
            window.Show();
            capture.Focus();
            capture.CaptureKeyDown(Key.LeftCtrl);
            Assert.True(capture.IsCapturing);

            window.MouseDown(new Point(20, 100), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(new Point(20, 100), MouseButton.Left, RawInputModifiers.None);

            Assert.False(capture.IsCapturing);
            Assert.False(capture.IsFocused);
            Assert.Equal("ALT X", capture.Chord);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EscapeAfterCommitRevertsBeforeASecondEscapeReleasesFocus()
    {
        var capture = new ShortcutCaptureBox { Chord = "ALT X" };
        var window = new Window { Content = capture };
        try
        {
            window.Show();
            capture.Focus();
            capture.CaptureKeyDown(Key.LeftCtrl);
            capture.CaptureKeyDown(Key.K);
            capture.CaptureKeyUp(Key.K);
            capture.CaptureKeyUp(Key.LeftCtrl);
            Assert.Equal("CTRL K", capture.Chord);
            Assert.True(capture.IsFocused);

            capture.CaptureKeyDown(Key.Escape);

            Assert.Equal("ALT X", capture.Chord);
            Assert.Equal("ALT X", capture.Text);
            Assert.True(capture.IsFocused);
            Assert.False(capture.IsCapturing);

            capture.CaptureKeyDown(Key.Escape);
            Assert.False(capture.IsFocused);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ClickingNonFocusableSpaceAfterCommitAcceptsAndReleasesFocus()
    {
        var capture = new ShortcutCaptureBox { Height = 36, Chord = "ALT X" };
        var window = new Window
        {
            Width = 320,
            Height = 200,
            Content = new StackPanel
            {
                Children =
                {
                    capture,
                    new Border { Height = 120, Background = Brushes.Transparent },
                },
            },
        };
        try
        {
            window.Show();
            capture.Focus();
            capture.CaptureKeyDown(Key.LeftCtrl);
            capture.CaptureKeyDown(Key.K);
            capture.CaptureKeyUp(Key.K);
            capture.CaptureKeyUp(Key.LeftCtrl);
            Assert.Equal("CTRL K", capture.Chord);
            Assert.True(capture.IsFocused);

            window.MouseDown(new Point(20, 100), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(new Point(20, 100), MouseButton.Left, RawInputModifiers.None);

            Assert.Equal("CTRL K", capture.Chord);
            Assert.False(capture.IsFocused);
            Assert.False(capture.IsCapturing);
        }
        finally
        {
            window.Close();
        }
    }
}
