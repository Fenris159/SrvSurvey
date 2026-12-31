using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop.Platform.Overlay;

/// <summary>Owns VR-only sample and control surfaces independently of live panel visibility.</summary>
internal sealed class VrOverlayCalibrationSession : IDisposable
{
    public const string ControlsPlotterName = "PlotAdjustVR";
    private const float PositionRecenterThresholdMetersSquared = 0.04f; // 20 cm
    private static readonly VrOverlayCalibration DefaultControlsCalibration = new(
        8,
        new Vector3(0, -5, 10),
        Vector3.Zero
    );
    private VrOverlaySurface? controls;
    private readonly Dictionary<string, VrOverlaySurface> previews = new(StringComparer.Ordinal);
    private readonly Stack<OffscreenVrOverlayRoot> inactiveRoots = new();
    private float? snappedYaw;
    private Vector3? anchoredHeadPosition;

    public VrOverlayCalibration ControlsCalibration { get; private set; } = DefaultControlsCalibration;

    public IReadOnlyList<VrOverlaySurface> Refresh(
        VrOverlayViewModel viewModel,
        VrOverlayHeadPose? pose,
        int maxRegistrations = int.MaxValue
    )
    {
        if (!viewModel.IsAdjusting)
        {
            Deactivate();
            return [];
        }

        EnsureControlsSurface(viewModel);
        UpdateControlsPlacement(pose);
        IReadOnlyList<string> desiredNames = viewModel.VisibleAdjustmentOverlays;
        SyncPreviewSurfaces(desiredNames);
        List<VrOverlaySurface> registrations = BuildOrderedRegistrations(
            desiredNames,
            viewModel.SelectedOverlayName,
            maxRegistrations
        );
        foreach (VrOverlaySurface registration in registrations)
        {
            ((OffscreenVrOverlayRoot)registration.Root).SynchronizeLayout();
        }
        return registrations;
    }

    private void EnsureControlsSurface(VrOverlayViewModel viewModel)
    {
        if (controls is not null)
        {
            return;
        }

        var content = new Border
        {
            Width = 712,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(16),
            Child = new VrCalibrationView { DataContext = viewModel, IsInHeadset = true },
        };
        content[!Border.BackgroundProperty] = new DynamicResourceExtension("RavenWindowBrush");
        controls = CreateSurface(ControlsPlotterName, content, 712);
        ControlsCalibration = DefaultControlsCalibration;
        snappedYaw = null;
        anchoredHeadPosition = null;
    }

    private void UpdateControlsPlacement(VrOverlayHeadPose? pose)
    {
        if (pose is null)
        {
            return;
        }

        float nextYaw = VrOverlayTransform.SnapCalibrationYaw(pose.Yaw, snappedYaw);
        bool shifted =
            anchoredHeadPosition is null
            || Vector3.DistanceSquared(pose.Position, anchoredHeadPosition.Value)
                > PositionRecenterThresholdMetersSquared;
        bool yawChanged = snappedYaw is null || MathF.Abs(snappedYaw.Value - nextYaw) > 0.001f;
        if (yawChanged || shifted)
        {
            snappedYaw = nextYaw;
            anchoredHeadPosition = pose.Position;
            ControlsCalibration = VrOverlayTransform.PlaceCalibrationControls(pose, nextYaw);
        }
    }

    private void SyncPreviewSurfaces(IReadOnlyList<string> desiredNames)
    {
        var desiredSet = new HashSet<string>(desiredNames, StringComparer.Ordinal);
        foreach (string stale in previews.Keys.Where(name => !desiredSet.Contains(name)).ToArray())
        {
            ParkSurface(previews[stale]);
            previews.Remove(stale);
        }

        foreach (string name in desiredNames)
        {
            if (
                !previews.ContainsKey(name)
                && OverlayRuntimePresentationFactory.TryCreate(name, out Control? presentation, out _)
            )
            {
                double width = OverlayLayoutCatalog.GetRequired(name).PreviewSize.Width;
                VrOverlaySurface surface = CreateSurface(name, presentation!, width);
                // Live panels grow to fit their content, so the samples have to as well.
                OverlayThemeResources.ApplyThemeBrushes(presentation!.Resources);
                presentation.Measure(new Size(4096, 4096));
                ((OffscreenVrOverlayRoot)surface.Root).Attach(
                    presentation,
                    Math.Max(width, presentation.DesiredSize.Width)
                );
                previews[name] = surface;
            }
        }

        // Samples have no overlay window that would refresh their colors when the theme changes.
        foreach (VrOverlaySurface preview in previews.Values)
        {
            OverlayThemeResources.ApplyThemeBrushes(((Control)preview.RenderSource).Resources);
        }
    }

    private List<VrOverlaySurface> BuildOrderedRegistrations(
        IReadOnlyList<string> desiredNames,
        string? selectedOverlayName,
        int maxRegistrations
    )
    {
        if (controls is null || maxRegistrations <= 0)
        {
            return [];
        }

        var result = new List<VrOverlaySurface>(Math.Min(maxRegistrations, 1 + previews.Count)) { controls };
        if (maxRegistrations == 1)
        {
            return result;
        }

        VrOverlaySurface? selectedWindow =
            selectedOverlayName is not null && previews.TryGetValue(selectedOverlayName, out VrOverlaySurface? w)
                ? w
                : null;
        int siblingLimit = maxRegistrations - 1 - (selectedWindow is null ? 0 : 1);
        int addedSiblings = 0;
        foreach (string name in desiredNames)
        {
            if (addedSiblings >= siblingLimit)
            {
                break;
            }

            if (
                !string.Equals(name, selectedOverlayName, StringComparison.Ordinal)
                && previews.TryGetValue(name, out VrOverlaySurface? sibling)
            )
            {
                result.Add(sibling);
                addedSiblings++;
            }
        }

        if (selectedWindow is not null)
        {
            result.Add(selectedWindow);
        }

        return result;
    }

    public bool Owns(VrOverlaySurface registration) => registration == controls || previews.ContainsValue(registration);

    private VrOverlaySurface CreateSurface(string name, Control content, double width)
    {
        if (inactiveRoots.TryPop(out OffscreenVrOverlayRoot? root))
        {
            root.Attach(content, width);
        }
        else
        {
            root = new OffscreenVrOverlayRoot(content, width);
        }
        // Samples use the overlay fonts of live panels, the controls those of the app.
        root.Classes.Set(OverlayThemeResources.OverlayTypographyClass, name != ControlsPlotterName);
        return new VrOverlaySurface(root, name, content, IsVisible: true, Alpha: 1f);
    }

    private void ParkSurface(VrOverlaySurface surface)
    {
        var root = (OffscreenVrOverlayRoot)surface.Root;
        root.Deactivate();
        inactiveRoots.Push(root);
    }

    public void Deactivate()
    {
        foreach (VrOverlaySurface preview in previews.Values)
        {
            ParkSurface(preview);
        }
        previews.Clear();
        if (controls is not null)
        {
            ParkSurface(controls);
        }
        controls = null;
        snappedYaw = null;
        anchoredHeadPosition = null;
    }

    public void Dispose()
    {
        Deactivate();
        foreach (OffscreenVrOverlayRoot root in inactiveRoots)
        {
            root.Dispose();
        }
        inactiveRoots.Clear();
    }
}
