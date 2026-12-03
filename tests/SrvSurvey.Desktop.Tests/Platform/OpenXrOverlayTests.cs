using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using SrvSurvey.Desktop.Input;
using SrvSurvey.Desktop.Platform.Overlay;

namespace SrvSurvey.Desktop.Tests.Platform;

public sealed class OpenXrOverlayTests : IDisposable
{
    private readonly string directory = Path.Combine(
        Path.GetTempPath(),
        "srvsurvey-openxr-" + Guid.NewGuid().ToString("N")
    );
    private string MailboxPath => Path.Combine(directory, "frames.bin");
    private const long Now = 100_000;

    [Fact]
    public void EffectivePanelBudgetReflectsNativeLayerLimitAndInteractionCursorSlot()
    {
        using OpenXrOverlayRuntime runtime = Runtime();
        Assert.Equal(OpenXrFramePacket.MaximumOverlays, runtime.MaximumOverlays);

        runtime.Probe();
        WriteState(OpenXrLayerState.Ready, Now);
        runtime.Initialize();
        using var nativeInput = new OpenXrInputWriter(MailboxPath + ".input");
        nativeInput.Ready(Now);

        // Older native layers leave offset 44 zeroed -> fall back to packet capacity.
        Assert.Equal(OpenXrFramePacket.MaximumOverlays, runtime.MaximumOverlays);

        // A 3-layer runtime with 1 game layer reports 2 available overlay layers (encoded as 3).
        WriteAvailableOverlayLayers(2);
        Assert.Equal(2, runtime.MaximumOverlays);
        Assert.True(runtime.SetInteractionEnabled(true).Succeeded);
        Assert.Equal(1, runtime.MaximumOverlays);
        Assert.True(runtime.SetInteractionEnabled(false).Succeeded);
        Assert.Equal(2, runtime.MaximumOverlays);

        // 17+ available layers keep full 16-panel capacity even while the cursor occupies one layer.
        WriteAvailableOverlayLayers(17);
        Assert.Equal(OpenXrFramePacket.MaximumOverlays, runtime.MaximumOverlays);
        Assert.True(runtime.SetInteractionEnabled(true).Succeeded);
        Assert.Equal(OpenXrFramePacket.MaximumOverlays, runtime.MaximumOverlays);

        // Zero or one available overlay layers must reject controller interaction so calibration controls never vanish.
        Assert.True(runtime.SetInteractionEnabled(false).Succeeded);
        WriteAvailableOverlayLayers(1);
        Assert.Equal(1, runtime.MaximumOverlays);
        VrRuntimeResult oneLayerToggle = runtime.SetInteractionEnabled(true);
        Assert.False(oneLayerToggle.Succeeded);
        Assert.Contains("two free composition layers", oneLayerToggle.Message, StringComparison.Ordinal);
        Assert.Equal(1, runtime.MaximumOverlays);

        WriteAvailableOverlayLayers(0);
        Assert.Equal(0, runtime.MaximumOverlays);
        Assert.False(runtime.SetInteractionEnabled(true).Succeeded);

        runtime.Shutdown();
        Assert.Equal(OpenXrFramePacket.MaximumOverlays, runtime.MaximumOverlays);
    }

    [Fact]
    public void ConflictingEdvrAttachmentReportsRecoveryAndKeepsTheFramePublisherAvailable()
    {
        using var runtime = new OpenXrOverlayRuntime(
            () => new OpenXrFrameBridge(MailboxPath, () => Now),
            () => true,
            () => true
        );
        runtime.Probe();
        WriteState(OpenXrLayerState.Ready, Now);
        runtime.Initialize();
        using var native = new OpenXrInputWriter(MailboxPath + ".input");
        native.Ready(Now);
        native.View.Write(40, 2u);
        native.View.Write(44, -47);
        VrRuntimeResult result = runtime.SetInteractionEnabled(true);
        Assert.False(result.Succeeded);
        Assert.Contains("conflicting OpenXR action attachment (error -47)", result.Message);
        Assert.Contains("restart Elite", result.Message);
        OpenXrOverlayFrame frame = Overlay();
        Assert.True(runtime.PublishOverlay("A", frame.Frame, frame.Calibration, frame.Alpha).Succeeded);
        Assert.True(runtime.CompleteFrame().Succeeded);
        Assert.Equal(1u, UInt(ReadPacket(), 24));
        Assert.Equal(0u, native.View.ReadUInt32(12));
    }

    [Fact]
    public void ExperimentalEdvrRuntimePublishesTheOptInAndIdentifiesTheNativeInputPath()
    {
        bool enabled = true;
        using var runtime = new OpenXrOverlayRuntime(
            () => new OpenXrFrameBridge(MailboxPath, () => Now),
            () => true,
            () => enabled
        );
        runtime.Probe();
        using var native = new OpenXrInputWriter(MailboxPath + ".input");
        Assert.Equal(1u, native.View.ReadUInt32(64));
        WriteState(OpenXrLayerState.Ready, Now);
        runtime.Initialize();
        native.Ready(Now);
        native.View.Write(68, 2u);
        VrRuntimeResult activation = runtime.SetInteractionEnabled(true);
        Assert.True(activation.Succeeded);
        Assert.StartsWith("Experimental EDVR controller interaction is enabled.", activation.Message);
        runtime.SetInteractionEnabled(false);
        enabled = false;
        runtime.CompleteFrame();
        Assert.Equal(0u, native.View.ReadUInt32(64));
        Assert.False(runtime.SetInteractionEnabled(true).Succeeded);
    }

    [Fact]
    public void CurrentHeadPlacementUsesFreshNativePoseAndRejectsItAfterOriginReset()
    {
        using OpenXrOverlayRuntime runtime = Runtime();
        Assert.False(runtime.TryGetHeadPose(out _));
        runtime.Probe();
        WriteState(OpenXrLayerState.Ready, Now);
        runtime.Initialize();
        Assert.False(runtime.TryGetHeadPose(out _));
        WriteHeadPose(2, Now, 0, new Vector3(2, 1, 3), MathF.PI / 2);
        Assert.True(runtime.TryGetHeadPose(out VrOverlayHeadPose? pose));
        Assert.Equal(new Vector3(2, 1, 3), pose!.Position);
        Assert.Equal(MathF.PI / 2, pose.Yaw);
        Assert.True(runtime.ResetOrientation().Succeeded);
        Assert.False(runtime.TryGetHeadPose(out _));
        WriteHeadPose(4, Now, 1, Vector3.Zero, 0);
        Assert.True(runtime.TryGetHeadPose(out pose));
        Assert.Equal(Vector3.Zero, pose!.Position);
        runtime.Shutdown();
        Assert.False(runtime.TryGetHeadPose(out _));
    }

    [Theory]
    [InlineData(3, Now, 0, 0)] // Partial native write.
    [InlineData(2, Now - 1001, 0, 0)] // Stale tracking.
    [InlineData(2, Now + 1, 0, 0)] // Clock mismatch.
    [InlineData(2, Now, 1, 0)] // Wrong origin.
    [InlineData(2, Now, 0, float.NaN)]
    public void HeadPlacementRejectsUncertainNativePose(uint sequence, long timestamp, uint revision, float yaw)
    {
        using var bridge = new OpenXrFrameBridge(MailboxPath, () => Now);
        WriteState(OpenXrLayerState.Ready, Now);
        WriteHeadPose(sequence, timestamp, revision, Vector3.Zero, yaw);
        Assert.False(bridge.TryReadHeadPose(0, out VrOverlayHeadPose? pose));
        Assert.Null(pose);
    }

    [Fact]
    public void PacketPreservesPixelsAndConvertsCalibrationToMetersAndQuaternion()
    {
        byte[] pixels = [255, 128, 64, 32, 1, 2, 3, 4];
        var calibration = new VrOverlayCalibration(20, new Vector3(10, 20, 30), new Vector3(0, 90, 0));
        byte[] packet = OpenXrFramePacket.Encode(
            new Dictionary<string, OpenXrOverlayFrame>
            {
                ["PlotJumpInfo"] = new(new VrOverlayFrame(2, 1, pixels), calibration, 0.5f),
            },
            9
        );

        Assert.Equal(OpenXrFramePacket.Magic, UInt(packet, 0));
        Assert.Equal(1u, UInt(packet, 4));
        Assert.Equal((uint)packet.Length, UInt(packet, 12));
        Assert.Equal(1u, UInt(packet, 24));
        Assert.Equal(9u, UInt(packet, 28));
        const int descriptor = OpenXrFramePacket.HeaderBytes;
        Assert.Equal(2u, UInt(packet, descriptor + 8));
        Assert.Equal(1u, UInt(packet, descriptor + 12));
        Assert.Equal(2f, Single(packet, descriptor + 24));
        Assert.Equal(1f, Single(packet, descriptor + 28));
        Assert.Equal(1f, Single(packet, descriptor + 32));
        Assert.Equal(2f, Single(packet, descriptor + 36));
        Assert.Equal(-3f, Single(packet, descriptor + 40));
        Assert.Equal(MathF.Sqrt(0.5f), Single(packet, descriptor + 48), 5);
        Assert.Equal(MathF.Sqrt(0.5f), Single(packet, descriptor + 56), 5);
        Assert.Equal(0.5f, Single(packet, descriptor + 60));
        Assert.Equal(pixels, packet[(int)UInt(packet, descriptor + 16)..]);
        Assert.Equal(
            packet,
            OpenXrFramePacket.Encode(
                new Dictionary<string, OpenXrOverlayFrame>
                {
                    ["PlotJumpInfo"] = new(new VrOverlayFrame(2, 1, pixels), calibration, 0.5f),
                },
                9
            )
        );
    }

    [Fact]
    public void PacketOrderIsStableAndEachPanelHasIndependentPixelsAndIdentity()
    {
        OpenXrOverlayFrame overlay = Overlay();
        byte[] packet = OpenXrFramePacket.Encode(
            new Dictionary<string, OpenXrOverlayFrame> { ["B"] = overlay, ["A"] = overlay },
            0
        );
        byte[] reordered = OpenXrFramePacket.Encode(
            new Dictionary<string, OpenXrOverlayFrame> { ["A"] = overlay, ["B"] = overlay },
            0
        );
        Assert.Equal(packet, reordered);
        Assert.NotEqual(UInt(packet, 128), UInt(packet, 192));
        Assert.Equal(256u, UInt(packet, 128 + 16));
        Assert.Equal(260u, UInt(packet, 192 + 16));
        Assert.Equal(128, OpenXrFramePacket.Encode(new Dictionary<string, OpenXrOverlayFrame>(), 0).Length);

        // Calibration controls (PlotAdjustVR) must be encoded last so they always render and hit-test on top.
        byte[] withControls = OpenXrFramePacket.Encode(
            new Dictionary<string, OpenXrOverlayFrame>
            {
                [VrOverlayCalibrationSession.ControlsPlotterName] = overlay,
                ["PlotBioStatus"] = overlay,
                ["PlotSysStatus"] = overlay,
            },
            0
        );
        ulong firstId = BinaryPrimitives.ReadUInt64LittleEndian(withControls.AsSpan(128));
        ulong secondId = BinaryPrimitives.ReadUInt64LittleEndian(withControls.AsSpan(192));
        ulong lastId = BinaryPrimitives.ReadUInt64LittleEndian(withControls.AsSpan(256));
        Assert.Equal(OpenXrFramePacket.GetOverlayId("PlotBioStatus"), firstId);
        Assert.Equal(OpenXrFramePacket.GetOverlayId("PlotSysStatus"), secondId);
        Assert.Equal(OpenXrFramePacket.GetOverlayId(VrOverlayCalibrationSession.ControlsPlotterName), lastId);

        // Explicit SortOrder preserves publish order (e.g. selected preview above siblings) while PlotAdjustVR stays topmost.
        byte[] withSortOrder = OpenXrFramePacket.Encode(
            new Dictionary<string, OpenXrOverlayFrame>
            {
                [VrOverlayCalibrationSession.ControlsPlotterName] = overlay with { SortOrder = 0 },
                ["PlotSysStatus"] = overlay with { SortOrder = 1 },
                ["PlotBioStatus"] = overlay with { SortOrder = 2 },
            },
            0
        );
        Assert.Equal(
            OpenXrFramePacket.GetOverlayId("PlotSysStatus"),
            BinaryPrimitives.ReadUInt64LittleEndian(withSortOrder.AsSpan(128))
        );
        Assert.Equal(
            OpenXrFramePacket.GetOverlayId("PlotBioStatus"),
            BinaryPrimitives.ReadUInt64LittleEndian(withSortOrder.AsSpan(192))
        );
        Assert.Equal(
            OpenXrFramePacket.GetOverlayId(VrOverlayCalibrationSession.ControlsPlotterName),
            BinaryPrimitives.ReadUInt64LittleEndian(withSortOrder.AsSpan(256))
        );
    }

    [Theory]
    [InlineData(0, 1, 4, 1)]
    [InlineData(1, 0, 4, 1)]
    [InlineData(4097, 1, 4, 1)]
    [InlineData(1, 4097, 4, 1)]
    [InlineData(1, 1, 3, 1)]
    [InlineData(1, 1, 4, float.NaN)]
    public void PacketRejectsInvalidFrames(int width, int height, int bytes, float alpha)
    {
        OpenXrOverlayFrame overlay = Overlay() with
        {
            Frame = new VrOverlayFrame(width, height, new byte[bytes]),
            Alpha = alpha,
        };
        Assert.Throws<InvalidDataException>(() =>
            OpenXrFramePacket.Encode(new Dictionary<string, OpenXrOverlayFrame> { ["A"] = overlay }, 0)
        );
    }

    [Fact]
    public void PacketBoundsCountAndTotalMemoryAndClampsOpacity()
    {
        var frames = Enumerable
            .Range(0, 17)
            .ToDictionary(index => index.ToString(System.Globalization.CultureInfo.InvariantCulture), _ => Overlay());
        Assert.Throws<InvalidDataException>(() => OpenXrFramePacket.Encode(frames, 0));
        frames.Clear();
        frames["A"] = Overlay() with { Frame = new VrOverlayFrame(4096, 4096, new byte[64 * 1024 * 1024]) };
        Assert.Throws<InvalidDataException>(() => OpenXrFramePacket.Encode(frames, 0));
        frames["A"] = Overlay() with { Alpha = -1 };
        Assert.Equal(0f, Single(OpenXrFramePacket.Encode(frames, 0), 188));
        frames["A"] = Overlay() with { Alpha = 2 };
        Assert.Equal(1f, Single(OpenXrFramePacket.Encode(frames, 0), 188));
    }

    [Fact]
    public void BridgePublishesConsistentFramesWithoutOverwritingLayerHealthAndStopsOnDispose()
    {
        using (var bridge = new OpenXrFrameBridge(MailboxPath, () => Now))
        {
            WriteState(OpenXrLayerState.Ready, Now);
            bridge.Publish(
                OpenXrFramePacket.Encode(new Dictionary<string, OpenXrOverlayFrame> { ["A"] = Overlay() }, 3)
            );
            byte[] bytes = ReadPacket();
            Assert.Equal(0u, UInt(bytes, 8) & 1);
            Assert.Equal(Now, BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(16)));
            Assert.Equal(OpenXrLayerState.Ready, bridge.ReadState());
            Assert.Equal(1u, UInt(bytes, 24));
            Assert.Throws<InvalidDataException>(() => bridge.Publish([]));
        }
        byte[] stopped = ReadPacket();
        Assert.Equal(0u, UInt(stopped, 0));
        Assert.Equal(0L, BinaryPrimitives.ReadInt64LittleEndian(stopped.AsSpan(16)));
        uint sequence = UInt(stopped, 8);
        using var restarted = new OpenXrFrameBridge(MailboxPath, () => Now);
        restarted.Publish(OpenXrFramePacket.Encode(new Dictionary<string, OpenXrOverlayFrame>(), 0));
        Assert.True(UInt(ReadPacket(), 8) > sequence);
    }

    [Theory]
    [InlineData(0, OpenXrLayerState.Waiting)]
    [InlineData(Now - 3001, OpenXrLayerState.Waiting)]
    [InlineData(Now + 1, OpenXrLayerState.Waiting)]
    [InlineData(Now - 3000, OpenXrLayerState.Ready)]
    public void BridgeRejectsMissingStaleOrFutureLayerHeartbeats(long heartbeat, OpenXrLayerState expected)
    {
        using var bridge = new OpenXrFrameBridge(MailboxPath, () => Now);
        WriteState(OpenXrLayerState.Ready, heartbeat);
        Assert.Equal(expected, bridge.ReadState());
    }

    [Fact]
    public void BridgeRejectsConcurrentPublishersAndReleasesOwnershipOnShutdown()
    {
        using (var first = new OpenXrFrameBridge(MailboxPath, () => Now))
        {
            Assert.Throws<IOException>(() => new OpenXrFrameBridge(MailboxPath, () => Now));
        }
        using var replacement = new OpenXrFrameBridge(MailboxPath, () => Now);
        Assert.Equal(OpenXrLayerState.Waiting, replacement.ReadState());
    }

    [Theory]
    [InlineData(OpenXrLayerState.Waiting, "Install")]
    [InlineData(OpenXrLayerState.UnsupportedGraphics, "Direct3D 11")]
    [InlineData(OpenXrLayerState.WrongRuntime, "not VDXR")]
    [InlineData(OpenXrLayerState.Error, "could not submit")]
    public void RuntimeWaitsForActualLayerSessionAndExplainsIncompatibleRoutes(OpenXrLayerState state, string message)
    {
        using OpenXrOverlayRuntime runtime = Runtime();
        Assert.False(runtime.Probe().HeadsetPresent);
        WriteState(state, Now);
        Assert.Contains(message, runtime.Probe().Message);
        Assert.False(runtime.Initialize().Succeeded);
        Assert.False(runtime.PublishOverlay("A", Overlay().Frame, Overlay().Calibration, 1).Succeeded);
        Assert.False(runtime.ResetOrientation().Succeeded);
        Assert.False(runtime.SetInteractionEnabled(true).Succeeded);
        Assert.Empty(runtime.PollPointerEvents());
        Assert.Equal("VDXR / OpenXR", runtime.DisplayName);
    }

    [Fact]
    public void RuntimePublishesRemovesRecentersAndClearsPanelsOnShutdown()
    {
        using OpenXrOverlayRuntime runtime = Runtime();
        runtime.Probe();
        WriteState(OpenXrLayerState.Ready, Now);
        Assert.True(runtime.Probe().HeadsetPresent);
        Assert.True(runtime.Initialize().Succeeded);
        Assert.True(runtime.IsInitialized);
        VrRuntimeResult interaction = runtime.SetInteractionEnabled(true);
        Assert.False(interaction.Succeeded);
        Assert.Contains("Update the OpenXR layer and restart Elite", interaction.Message);
        Assert.Empty(runtime.PollPointerEvents());
        OpenXrOverlayFrame frame = Overlay();
        Assert.True(runtime.PublishOverlay("A", frame.Frame, frame.Calibration, frame.Alpha).Succeeded);
        Assert.True(runtime.CompleteFrame().Succeeded);
        Assert.Equal(1u, UInt(ReadPacket(), 24));
        Assert.True(runtime.ResetOrientation().Succeeded);
        Assert.Equal(1u, UInt(ReadPacket(), 28));
        runtime.RemoveOverlay("A");
        runtime.CompleteFrame();
        Assert.Equal(0u, UInt(ReadPacket(), 24));
        runtime.Shutdown();
        Assert.False(runtime.IsInitialized);
        Assert.Equal(0u, UInt(ReadPacket(), 0));
    }

    [Fact]
    public void RuntimeClearsTransportOnMalformedFramesAndExplainsUnsupportedPlatformsOrIoFailures()
    {
        using var unsupported = new OpenXrOverlayRuntime(platformSupported: () => false);
        Assert.False(unsupported.Probe().RuntimeAvailable);
        using var unavailable = new OpenXrOverlayRuntime(() => throw new IOException("locked"), () => true);
        Assert.Contains("locked", unavailable.Probe().Message);
        using OpenXrOverlayRuntime runtime = Runtime();
        runtime.Probe();
        WriteState(OpenXrLayerState.Ready, Now);
        runtime.Initialize();
        runtime.PublishOverlay("A", new VrOverlayFrame(0, 0, []), Overlay().Calibration, 1);
        Assert.False(runtime.CompleteFrame().Succeeded);
        Assert.Equal(0u, UInt(ReadPacket(), 0));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RuntimeMapsNativePointerToLogicalPanelAndDropsRemovedTargets(bool logicalSize)
    {
        using OpenXrOverlayRuntime runtime = Runtime();
        runtime.Probe();
        WriteState(OpenXrLayerState.Ready, Now);
        runtime.Initialize();
        using var native = new OpenXrInputWriter(MailboxPath + ".input");
        native.Ready(Now);
        Assert.True(runtime.SetInteractionEnabled(true).Succeeded);
        var frame = new VrOverlayFrame(4, 2, new byte[32], logicalSize ? 2 : 0, logicalSize ? 1 : 0);
        runtime.PublishOverlay("A", frame, Overlay().Calibration, 1);
        byte[] packet = OpenXrFramePacket.Encode(
            new Dictionary<string, OpenXrOverlayFrame> { ["A"] = new(frame, Overlay().Calibration, 1) },
            0
        );
        ulong id = BinaryPrimitives.ReadUInt64LittleEndian(packet.AsSpan(128));
        native.Add(new OpenXrPointerEvent(id, VrOverlayPointerEventKind.Move, 0.25f, 0.75f, 0, 0));
        native.Add(new OpenXrPointerEvent(id, VrOverlayPointerEventKind.Wheel, 0.25f, 0.75f, -1, 2));
        IReadOnlyList<VrOverlayPointerEvent> events = runtime.PollPointerEvents();
        Assert.Equal(2, events.Count);
        Assert.Equal(
            new VrOverlayPointerEvent(
                "A",
                VrOverlayPointerEventKind.Move,
                logicalSize ? 0.5 : 1,
                logicalSize ? 0.75 : 1.5
            ),
            events[0]
        );
        Assert.Equal(-1, events[1].WheelX);
        Assert.Equal(2, events[1].WheelY);
        native.Add(new OpenXrPointerEvent(0, VrOverlayPointerEventKind.Reset, 0, 0, 0, 0));
        Assert.Equal(VrOverlayPointerEventKind.Reset, Assert.Single(runtime.PollPointerEvents()).Kind);
        runtime.RemoveOverlay("A");
        native.Add(new OpenXrPointerEvent(id, VrOverlayPointerEventKind.LeftButtonDown, 0, 0, 0, 0));
        Assert.Equal(VrOverlayPointerEventKind.Reset, Assert.Single(runtime.PollPointerEvents()).Kind);

        // Republishing after RemoveOverlay or changing pointer dimensions rotates the overlay ID
        // so stale events from the prior surface revision cannot target the replacement or resized surface.
        runtime.PublishOverlay("A", frame, Overlay().Calibration, 1);
        ulong rev1Id = OpenXrFramePacket.GetOverlayId("A", 1);
        Assert.NotEqual(id, rev1Id);
        native.Add(new OpenXrPointerEvent(id, VrOverlayPointerEventKind.LeftButtonDown, 0.5f, 0.5f, 0, 0));
        Assert.Equal(VrOverlayPointerEventKind.Reset, Assert.Single(runtime.PollPointerEvents()).Kind);
        native.Add(new OpenXrPointerEvent(rev1Id, VrOverlayPointerEventKind.Move, 0.5f, 0.5f, 0, 0));
        VrOverlayPointerEvent rev1Move = Assert.Single(runtime.PollPointerEvents());
        Assert.Equal("A", rev1Move.PlotterName);
        Assert.Equal(VrOverlayPointerEventKind.Move, rev1Move.Kind);

        var resizedFrame = new VrOverlayFrame(4, 2, new byte[32], logicalSize ? 4 : 8, logicalSize ? 2 : 4);
        runtime.PublishOverlay("A", resizedFrame, Overlay().Calibration, 1);
        ulong rev2Id = OpenXrFramePacket.GetOverlayId("A", 2);
        native.Add(new OpenXrPointerEvent(rev1Id, VrOverlayPointerEventKind.LeftButtonDown, 0.5f, 0.5f, 0, 0));
        Assert.Equal(VrOverlayPointerEventKind.Reset, Assert.Single(runtime.PollPointerEvents()).Kind);
        native.Add(new OpenXrPointerEvent(rev2Id, VrOverlayPointerEventKind.Move, 0.5f, 0.5f, 0, 0));
        VrOverlayPointerEvent rev2Move = Assert.Single(runtime.PollPointerEvents());
        Assert.Equal("A", rev2Move.PlotterName);
        Assert.Equal(logicalSize ? 2 : 4, rev2Move.X, 3);

        Assert.True(runtime.SetInteractionEnabled(false).Succeeded);
        Assert.Equal(0u, native.View.ReadUInt32(12));
        Assert.Empty(runtime.PollPointerEvents());
    }

    [Fact]
    public void RouterKeepsSteamVrForExistingProfilesAndDisposesTheOldTransportOnSwitch()
    {
        string profile = VrPlatformProfileCatalog.SteamVrProfileId;
        var created = new List<bool>();
        using var router = new VrOverlayRuntimeRouter(
            () => profile,
            direct =>
            {
                created.Add(direct);
                return new OpenXrOverlayRuntime(platformSupported: () => false);
            }
        );
        Assert.False(router.Probe().RuntimeAvailable);
        Assert.False(router.IsInitialized);
        Assert.False(router.Initialize().Succeeded);
        Assert.Equal("VDXR / OpenXR", router.DisplayName);
        Assert.Equal(16, router.MaximumOverlays);
        Assert.False(router.TryGetHeadPose(out _));
        Assert.False(router.PublishOverlay("A", Overlay().Frame, Overlay().Calibration, 1).Succeeded);
        router.CompleteFrame();
        router.RemoveOverlay("A");
        Assert.False(router.ResetOrientation().Succeeded);
        Assert.False(router.SetInteractionEnabled(true).Succeeded);
        Assert.Empty(router.PollPointerEvents());
        profile = VrPlatformProfileCatalog.MetaVdxrProfileId;
        router.Probe();
        profile = VrPlatformProfileCatalog.MetaVirtualDesktopProfileId;
        router.Probe();
        router.Shutdown();
        Assert.Collection(
            created,
            value => Assert.False(value),
            value => Assert.True(value),
            value => Assert.False(value)
        );
    }

    [Fact]
    public void DefaultTransportFactorySelectsTheRequestedBackendWithoutStartingSteamVr()
    {
        string profile = VrPlatformProfileCatalog.SteamVrProfileId;
        using var router = new VrOverlayRuntimeRouter(() => profile);
        Assert.False(router.IsInitialized);
        Assert.Equal("SteamVR/OpenVR", router.DisplayName);
        Assert.Equal(int.MaxValue, router.MaximumOverlays);
        Assert.False(router.TryGetHeadPose(out _));
        profile = VrPlatformProfileCatalog.MetaVdxrProfileId;
        Assert.False(router.IsInitialized);
        Assert.Equal("VDXR / OpenXR", router.DisplayName);
        Assert.Equal(16, router.MaximumOverlays);
        Assert.False(router.TryGetHeadPose(out _));
        profile = VrPlatformProfileCatalog.WivrnOpenXrProfileId;
        Assert.False(router.IsInitialized);
        Assert.Equal("WiVRn / OpenXR", router.DisplayName);
        Assert.Equal(16, router.MaximumOverlays);
        Assert.False(router.TryGetHeadPose(out _));
        profile = VrPlatformProfileCatalog.MonadoOpenXrProfileId;
        Assert.False(router.IsInitialized);
        Assert.Equal("Monado / OpenXR", router.DisplayName);
        Assert.Equal(16, router.MaximumOverlays);
        Assert.False(router.TryGetHeadPose(out _));
    }

    [Fact]
    public void BridgeDefaultClockUsesUtcAndReportsNativeErrors()
    {
        Assert.EndsWith(Path.Combine("SrvSurvey", "OpenXR", "frames.bin"), OpenXrFrameBridge.DefaultPath);
        using var bridge = new OpenXrFrameBridge(MailboxPath);
        long before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bridge.Publish(OpenXrFramePacket.Encode(new Dictionary<string, OpenXrOverlayFrame>(), 0));
        long timestamp = BinaryPrimitives.ReadInt64LittleEndian(ReadPacket().AsSpan(16));
        Assert.InRange(timestamp, before, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Assert.Equal(0, bridge.LastError);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void OpenXrRuntimeAndRouterForwardVrShortcutsWhilePointerInteractionIsOff()
    {
        using var runtime = new OpenXrOverlayRuntime(
            () => new OpenXrFrameBridge(MailboxPath, () => Now),
            platformSupported: () => true
        );
        using var router = new VrOverlayRuntimeRouter(() => VrPlatformProfileCatalog.MetaVdxrProfileId, _ => runtime);
        router.SetVrShortcutsEnabled(true);
        Assert.Empty(router.PollControllerButtons());

        Assert.False(router.Probe().HeadsetPresent);
        WriteState(OpenXrLayerState.Ready, Now);
        Assert.True(router.Probe().HeadsetPresent);
        Assert.True(router.Initialize().Succeeded);

        using var nativeInput = new OpenXrInputWriter(MailboxPath + OpenXrInputBridge.FileSuffix);
        Assert.Equal(1u, nativeInput.View.ReadUInt32(OpenXrInputBridge.VrShortcutsEnabledOffset));
        nativeInput.Ready(Now);
        nativeInput.AddVrButton(VrControllerButton.VrLX, pressed: true);
        nativeInput.AddVrButton(VrControllerButton.VrLX, pressed: false);

        IReadOnlyList<VrControllerButtonEvent> events = router.PollControllerButtons();
        Assert.Equal(
            [
                new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: true),
                new VrControllerButtonEvent(VrControllerButton.VrLX, IsPressed: false),
            ],
            events
        );
    }

    private OpenXrOverlayRuntime Runtime() => new(() => new OpenXrFrameBridge(MailboxPath, () => Now), () => true);

    private static OpenXrOverlayFrame Overlay() =>
        new(
            new VrOverlayFrame(1, 1, [255, 128, 0, 255]),
            new VrOverlayCalibration(10, new Vector3(0, 0, 15), Vector3.Zero),
            1
        );

    private static uint UInt(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));

    private static float Single(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset));

    private byte[] ReadPacket()
    {
        using var file = new FileStream(
            MailboxPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete
        );
        byte[] bytes = new byte[1024];
        file.ReadExactly(bytes);
        return bytes;
    }

    private void WriteState(OpenXrLayerState state, long heartbeat)
    {
        // Match the native reader's shared file access, including on Windows.
        using var file = new FileStream(
            MailboxPath,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete
        );
        using var mapping = MemoryMappedFile.CreateFromFile(
            file,
            null,
            OpenXrFramePacket.Capacity,
            MemoryMappedFileAccess.ReadWrite,
            HandleInheritability.None,
            leaveOpen: true
        );
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor();
        view.Write(40, (uint)state);
        view.Write(32, heartbeat);
    }

    private void WriteAvailableOverlayLayers(uint availableLayers)
    {
        using var file = new FileStream(
            MailboxPath,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete
        );
        using var mapping = MemoryMappedFile.CreateFromFile(
            file,
            null,
            OpenXrFramePacket.Capacity,
            MemoryMappedFileAccess.ReadWrite,
            HandleInheritability.None,
            leaveOpen: true
        );
        using MemoryMappedViewAccessor view = mapping.CreateViewAccessor();
        view.Write(44, availableLayers + 1u);
    }

    private void WriteHeadPose(uint sequence, long timestamp, uint revision, Vector3 position, float yaw)
    {
        using var file = new FileStream(
            MailboxPath,
            FileMode.Open,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete
        );
        using var writer = new BinaryWriter(file);
        file.Position = 60;
        writer.Write(sequence);
        writer.Write(timestamp);
        writer.Write(revision);
        writer.Write(position.X);
        writer.Write(position.Y);
        writer.Write(position.Z);
        writer.Write(yaw);
    }
}
