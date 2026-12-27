using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SrvSurvey.Core.Mining;
using SrvSurvey.Core.Navigation;
using SrvSurvey.Desktop.Localization;

namespace SrvSurvey.Desktop.Controls;

public sealed class MineMapControl : Control
{
    internal const double PlanningCircleRadiusMeters = 4_500;

    public static readonly StyledProperty<MineMapSurvey?> SurveyProperty = AvaloniaProperty.Register<
        MineMapControl,
        MineMapSurvey?
    >(nameof(Survey));
    public static readonly StyledProperty<SurfaceCoordinate?> PlayerLocationProperty = AvaloniaProperty.Register<
        MineMapControl,
        SurfaceCoordinate?
    >(nameof(PlayerLocation));
    public static readonly StyledProperty<double> PlayerHeadingProperty = AvaloniaProperty.Register<
        MineMapControl,
        double
    >(nameof(PlayerHeading));
    public static readonly StyledProperty<double> ViewportZoomProperty = AvaloniaProperty.Register<
        MineMapControl,
        double
    >(nameof(ViewportZoom), 1);
    public static readonly StyledProperty<bool> AllowViewportInteractionProperty = AvaloniaProperty.Register<
        MineMapControl,
        bool
    >(nameof(AllowViewportInteraction));
    public static readonly StyledProperty<bool> ShowMarkerLabelsProperty = AvaloniaProperty.Register<
        MineMapControl,
        bool
    >(nameof(ShowMarkerLabels), true);
    public static readonly StyledProperty<IReadOnlySet<string>?> VisibleMaterialsProperty = AvaloniaProperty.Register<
        MineMapControl,
        IReadOnlySet<string>?
    >(nameof(VisibleMaterials));
    public static readonly StyledProperty<IReadOnlySet<Guid>?> VisibleMarkerIdsProperty = AvaloniaProperty.Register<
        MineMapControl,
        IReadOnlySet<Guid>?
    >(nameof(VisibleMarkerIds));
    public static readonly StyledProperty<Guid?> SelectedMarkerIdProperty = AvaloniaProperty.Register<
        MineMapControl,
        Guid?
    >(nameof(SelectedMarkerId));
    public static readonly StyledProperty<SurfaceCoordinate?> PlanningCircleCenterProperty = AvaloniaProperty.Register<
        MineMapControl,
        SurfaceCoordinate?
    >(nameof(PlanningCircleCenter));
    public static readonly StyledProperty<SurfaceCoordinate?> SurveyGuideTargetProperty = AvaloniaProperty.Register<
        MineMapControl,
        SurfaceCoordinate?
    >(nameof(SurveyGuideTarget));
    public static readonly StyledProperty<IBrush?> MapBackgroundProperty = AvaloniaProperty.Register<
        MineMapControl,
        IBrush?
    >(nameof(MapBackground));
    public static readonly StyledProperty<IBrush?> GridBrushProperty = AvaloniaProperty.Register<
        MineMapControl,
        IBrush?
    >(nameof(GridBrush));
    public static readonly StyledProperty<IBrush?> AccentBrushProperty = AvaloniaProperty.Register<
        MineMapControl,
        IBrush?
    >(nameof(AccentBrush));
    public static readonly StyledProperty<IBrush?> PlayerBrushProperty = AvaloniaProperty.Register<
        MineMapControl,
        IBrush?
    >(nameof(PlayerBrush));
    public static readonly StyledProperty<IBrush?> TextBrushProperty = AvaloniaProperty.Register<
        MineMapControl,
        IBrush?
    >(nameof(TextBrush));
    public static readonly StyledProperty<IBrush?> ZoneBrushProperty = AvaloniaProperty.Register<
        MineMapControl,
        IBrush?
    >(nameof(ZoneBrush));

    private static readonly Color[] FallbackMarkerColors =
    [
        Color.Parse("#2E9CCA"),
        Color.Parse("#E67E22"),
        Color.Parse("#C84C4C"),
        Color.Parse("#7CB342"),
        Color.Parse("#9575CD"),
        Color.Parse("#26A69A"),
        Color.Parse("#EC407A"),
        Color.Parse("#FFCA28"),
    ];

    /// <summary>Invalidates the map when its survey, selection, or presentation changes.</summary>
    static MineMapControl()
    {
        AffectsRender<MineMapControl>(
            SurveyProperty,
            PlayerLocationProperty,
            PlayerHeadingProperty,
            ViewportZoomProperty,
            AllowViewportInteractionProperty,
            ShowMarkerLabelsProperty,
            VisibleMaterialsProperty,
            VisibleMarkerIdsProperty,
            SelectedMarkerIdProperty,
            PlanningCircleCenterProperty,
            SurveyGuideTargetProperty,
            MapBackgroundProperty,
            GridBrushProperty,
            AccentBrushProperty,
            PlayerBrushProperty,
            TextBrushProperty,
            ZoneBrushProperty
        );
        ViewportZoomProperty.Changed.AddClassHandler<MineMapControl>((control, _) => control.OnViewportZoomChanged());
    }

    private Point? dragOrigin;
    private Vector dragStartOffset;
    private Vector viewportOffset;
    private IPointer? capturedPointer;
    private Point? planningDragOrigin;
    private Vector planningDragCenterOffset;
    private bool planningCircleExistedAtPress;
    private bool planningCircleMoved;
    private IPointer? capturedPlanningPointer;

    public MineMapSurvey? Survey
    {
        get => GetValue(SurveyProperty);
        set => SetValue(SurveyProperty, value);
    }
    public SurfaceCoordinate? PlayerLocation
    {
        get => GetValue(PlayerLocationProperty);
        set => SetValue(PlayerLocationProperty, value);
    }
    public double PlayerHeading
    {
        get => GetValue(PlayerHeadingProperty);
        set => SetValue(PlayerHeadingProperty, value);
    }
    public double ViewportZoom
    {
        get => GetValue(ViewportZoomProperty);
        set => SetValue(ViewportZoomProperty, value);
    }
    public bool AllowViewportInteraction
    {
        get => GetValue(AllowViewportInteractionProperty);
        set => SetValue(AllowViewportInteractionProperty, value);
    }
    public bool ShowMarkerLabels
    {
        get => GetValue(ShowMarkerLabelsProperty);
        set => SetValue(ShowMarkerLabelsProperty, value);
    }
    public IReadOnlySet<string>? VisibleMaterials
    {
        get => GetValue(VisibleMaterialsProperty);
        set => SetValue(VisibleMaterialsProperty, value);
    }
    public IReadOnlySet<Guid>? VisibleMarkerIds
    {
        get => GetValue(VisibleMarkerIdsProperty);
        set => SetValue(VisibleMarkerIdsProperty, value);
    }

    /// <summary>The deposit highlighted by the selection reticle; null hides the reticle.</summary>
    public Guid? SelectedMarkerId
    {
        get => GetValue(SelectedMarkerIdProperty);
        set => SetValue(SelectedMarkerIdProperty, value);
    }
    public SurfaceCoordinate? PlanningCircleCenter
    {
        get => GetValue(PlanningCircleCenterProperty);
        set => SetValue(PlanningCircleCenterProperty, value);
    }
    public SurfaceCoordinate? SurveyGuideTarget
    {
        get => GetValue(SurveyGuideTargetProperty);
        set => SetValue(SurveyGuideTargetProperty, value);
    }
    public IBrush? MapBackground
    {
        get => GetValue(MapBackgroundProperty);
        set => SetValue(MapBackgroundProperty, value);
    }
    public IBrush? GridBrush
    {
        get => GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }
    public IBrush? AccentBrush
    {
        get => GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }
    public IBrush? PlayerBrush
    {
        get => GetValue(PlayerBrushProperty);
        set => SetValue(PlayerBrushProperty, value);
    }
    public IBrush? TextBrush
    {
        get => GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }
    public IBrush? ZoneBrush
    {
        get => GetValue(ZoneBrushProperty);
        set => SetValue(ZoneBrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.DrawRectangle(MapBackground ?? Brushes.Transparent, null, new Rect(Bounds.Size));
        MineMapSurvey? survey = Survey;
        IBrush text = TextBrush ?? Brushes.White;
        if (survey is null)
        {
            DrawText(
                context,
                LocalizationCatalog.Translate("No live mining map"),
                new Point(8, Bounds.Height / 2),
                text,
                14
            );
            return;
        }

        double radiusPixels = Math.Max(1, Math.Min(Bounds.Width, Bounds.Height) / 2 - 28);
        var viewportCenter = new Point(Bounds.Width / 2, Bounds.Height / 2);
        Point center = viewportCenter + viewportOffset;
        double zoom = NormalizeViewportZoom(ViewportZoom);
        int mapRadiusKilometers = GetMapRadiusKilometers(survey.LocationRadiusMeters);
        double scale = radiusPixels / (mapRadiusKilometers * 1000) * zoom;
        IBrush grid = GridBrush ?? Brushes.Gray;
        IBrush accent = AccentBrush ?? Brushes.Cyan;
        IBrush zone = ZoneBrush ?? Brushes.Gold;
        var gridPen = new Pen(grid, 1.15);

        var localBounds = new Rect(Bounds.Size);
        using (context.PushClip(localBounds))
        {
            DrawDistanceGrid(context, center, radiusPixels, zoom, mapRadiusKilometers, gridPen, text);

            double locationRadius = survey.LocationRadiusMeters * scale;
            context.DrawEllipse(null, new Pen(zone, 2), center, locationRadius, locationRadius);
            context.DrawEllipse(null, new Pen(accent, 2), center, 7, 7);
            context.DrawEllipse(accent, null, center, 2.5, 2.5);

            DrawPlanningCircle(context, survey, center, scale, accent);
            DrawSurveyGuideTarget(context, survey, center, scale, zone, text);

            double markerScale = GetMarkerScale(zoom);
            DrawPlayerSightLine(context, survey, center, scale, markerScale, radiusPixels * zoom, localBounds);
            DrawMarkers(context, survey, center, scale, markerScale, localBounds, text);
            DrawPlayer(context, survey, center, scale, markerScale, localBounds);
        }
    }

    private void DrawSurveyGuideTarget(
        DrawingContext context,
        MineMapSurvey survey,
        Point mapCenter,
        double scale,
        IBrush brush,
        IBrush outline
    )
    {
        if (SurveyGuideTarget is not { } target)
        {
            return;
        }

        Point point = ToPoint(survey, target, mapCenter, scale);
        var pen = new Pen(brush, 2);
        context.DrawEllipse(null, new Pen(outline, 4), point, 10, 10);
        context.DrawEllipse(null, pen, point, 10, 10);
        context.DrawLine(pen, new Point(point.X - 14, point.Y), new Point(point.X + 14, point.Y));
        context.DrawLine(pen, new Point(point.X, point.Y - 14), new Point(point.X, point.Y + 14));
    }

    private static void DrawDistanceGrid(
        DrawingContext context,
        Point center,
        double radiusPixels,
        double zoom,
        int mapRadiusKilometers,
        Pen gridPen,
        IBrush text
    )
    {
        double bearingSpokeRadius = GetBearingSpokeRadius(radiusPixels, zoom);
        foreach (DistanceRing ring in CreateDistanceRings(radiusPixels, zoom, mapRadiusKilometers))
        {
            context.DrawEllipse(null, gridPen, center, ring.RadiusPixels, ring.RadiusPixels);
            DrawText(
                context,
                ring.Kilometers.ToString("0.##", CultureInfo.InvariantCulture),
                new Point(center.X + 5, center.Y - ring.RadiusPixels + 3),
                text,
                10
            );
        }

        foreach (int heading in Enumerable.Range(0, 8).Select(index => index * 45))
        {
            double radians = heading * Math.PI / 180d;
            var edge = new Point(
                center.X + Math.Sin(radians) * bearingSpokeRadius,
                center.Y - Math.Cos(radians) * bearingSpokeRadius
            );
            context.DrawLine(gridPen, center, edge);
            string label = heading.ToString(CultureInfo.InvariantCulture) + "°";
            int horizontalOffset = heading switch
            {
                0 or 180 => 8,
                > 180 => 22,
                _ => 0,
            };
            var labelPoint = new Point(
                center.X + Math.Sin(radians) * (radiusPixels + 14) - horizontalOffset,
                center.Y - Math.Cos(radians) * (radiusPixels + 14) - 6
            );
            DrawText(context, label, labelPoint, text, 10);
        }
    }

    /// <summary>Draws visible deposits and the Guardian-style reticle around the selected marker.</summary>
    private void DrawMarkers(
        DrawingContext context,
        MineMapSurvey survey,
        Point center,
        double scale,
        double markerScale,
        Rect localBounds,
        IBrush text
    )
    {
        double markerLabelScale = GetMarkerLabelScale(ViewportZoom);
        foreach (MineMapMarker marker in survey.Markers)
        {
            if (VisibleMaterials is { } visible && !visible.Contains(marker.Material))
            {
                continue;
            }

            if (VisibleMarkerIds is { } visibleMarkerIds && !visibleMarkerIds.Contains(marker.Id))
            {
                continue;
            }

            Point point = ToPoint(survey, marker.Location, center, scale);
            if (!localBounds.Inflate(12 * markerScale).Contains(point))
            {
                continue;
            }

            var brush = new SolidColorBrush(ColorFor(marker.Material));
            context.DrawEllipse(brush, new Pen(text, 0.75 * markerScale), point, 5 * markerScale, 5 * markerScale);
            if (marker.Id == SelectedMarkerId)
            {
                context.DrawEllipse(
                    null,
                    new Pen(text, 4 * markerScale, dashStyle: new DashStyle([3.5, 2], 0.5)),
                    point,
                    14 * markerScale,
                    14 * markerScale
                );
            }
            string markerLabel = BuildMarkerLabel(marker, ShowMarkerLabels);
            if (markerLabel.Length > 0)
            {
                DrawText(
                    context,
                    markerLabel,
                    new Point(point.X + 8 * markerScale, point.Y - 8 * markerScale),
                    text,
                    10 * markerLabelScale
                );
            }
        }
    }

    internal static string BuildMarkerLabel(MineMapMarker marker, bool showMaterial)
    {
        string rigs = marker.RigCount is { } rigCount
            ? $"[{rigCount.ToString(CultureInfo.InvariantCulture)}]"
            : string.Empty;
        return (showMaterial, rigs.Length > 0) switch
        {
            (true, true) => $"{LocalizationCatalog.TranslateLabel(marker.Material)} {rigs}",
            (true, false) => LocalizationCatalog.TranslateLabel(marker.Material),
            (false, true) => rigs,
            _ => string.Empty,
        };
    }

    private void DrawPlanningCircle(
        DrawingContext context,
        MineMapSurvey survey,
        Point mapCenter,
        double scale,
        IBrush brush
    )
    {
        if (PlanningCircleCenter is not { } planningCenter)
        {
            return;
        }

        Point center = ToPoint(survey, planningCenter, mapCenter, scale);
        double radius = PlanningCircleRadiusMeters * scale;
        context.DrawEllipse(null, new Pen(brush, 2, DashStyle.Dash), center, radius, radius);
    }

    private void DrawPlayer(
        DrawingContext context,
        MineMapSurvey survey,
        Point center,
        double scale,
        double markerScale,
        Rect localBounds
    )
    {
        if (PlayerLocation is not { } player)
        {
            return;
        }

        Point point = ToPoint(survey, player, center, scale);
        if (!localBounds.Inflate(12).Contains(point))
        {
            return;
        }

        DrawCommander(context, point, PlayerHeading, PlayerBrush ?? Brushes.LimeGreen, markerScale);
    }

    private void DrawPlayerSightLine(
        DrawingContext context,
        MineMapSurvey survey,
        Point mapCenter,
        double scale,
        double markerScale,
        double outerRingRadius,
        Rect localBounds
    )
    {
        if (PlayerLocation is not { } player)
        {
            return;
        }

        Point position = ToPoint(survey, player, mapCenter, scale);
        if (!localBounds.Inflate(12).Contains(position))
        {
            return;
        }

        double commanderRadius = 6 * markerScale;
        Point start = GetCommanderHeadingEnd(position, commanderRadius, PlayerHeading);
        Point? end = GetSightLineEnd(start, mapCenter, outerRingRadius, PlayerHeading);
        if (end is null)
        {
            return;
        }

        Pen pen = CreateSightLinePen(PlayerBrush ?? Brushes.LimeGreen, markerScale);
        context.DrawLine(pen, start, end.Value);
    }

    public static Color ColorFor(string material)
    {
        if (SurfaceMiningCommodityCatalog.TryResolve(material, out SurfaceMiningCommodity? commodity))
        {
            return Color.Parse(commodity.ColorHex);
        }

        int hash = 17;
        foreach (char character in material.ToUpperInvariant())
        {
            hash = unchecked(hash * 31 + character);
        }

        return FallbackMarkerColors[(hash & int.MaxValue) % FallbackMarkerColors.Length];
    }

    public void ResetViewport()
    {
        viewportOffset = default;
        SetCurrentValue(ViewportZoomProperty, 1);
        StopDragging(null);
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!CanInteractWithViewport || e.Delta.Y == 0)
        {
            return;
        }

        double currentZoom = NormalizeViewportZoom(ViewportZoom);
        double nextZoom = NormalizeViewportZoom(currentZoom * (e.Delta.Y > 0 ? 1.1 : 0.9));
        Point pointer = e.GetPosition(this);
        Point center = new Rect(Bounds.Size).Center;
        double ratio = nextZoom / currentZoom;
        Point relative = pointer - center - viewportOffset;
        viewportOffset = new Vector(
            pointer.X - center.X - relative.X * ratio,
            pointer.Y - center.Y - relative.Y * ratio
        );
        viewportOffset = ClampViewportOffset(viewportOffset, Bounds.Size, nextZoom);
        SetCurrentValue(ViewportZoomProperty, nextZoom);
        e.Handled = true;
    }

    /// <summary>Selects deposits on left-click, clears selection on empty space, and preserves pan/planning gestures.</summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPoint point = e.GetCurrentPoint(this);
        if (CanInteractWithViewport && point.Properties.IsRightButtonPressed)
        {
            BeginPlanningCircleInteraction(e);
            return;
        }

        if (!CanInteractWithViewport || !point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        Point pointerPosition = e.GetPosition(this);
        Guid? markerId = HitTestMarker(pointerPosition);
        SetCurrentValue(SelectedMarkerIdProperty, markerId);
        if (markerId is not null || NormalizeViewportZoom(ViewportZoom) <= 1)
        {
            e.Handled = true;
            return;
        }

        dragOrigin = pointerPosition;
        dragStartOffset = viewportOffset;
        capturedPointer = e.Pointer;
        e.Pointer.Capture(this);
        Cursor = new Cursor(StandardCursorType.SizeAll);
        e.Handled = true;
    }

    /// <summary>Finds the nearest visible deposit within a zoom-scaled pointer hit area.</summary>
    private Guid? HitTestMarker(Point pointerPosition)
    {
        if (Survey is not { } survey || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return null;
        }

        Point center = GetViewportCenter();
        double scale = GetMapScale(survey);
        double radius = 10 * GetMarkerScale(ViewportZoom);
        return survey
            .Markers.Where(marker =>
                (VisibleMaterials is null || VisibleMaterials.Contains(marker.Material))
                && (VisibleMarkerIds is null || VisibleMarkerIds.Contains(marker.Id))
            )
            .Select(marker => new
            {
                marker.Id,
                Offset = ToPoint(survey, marker.Location, center, scale) - pointerPosition,
            })
            .Select(candidate => new
            {
                candidate.Id,
                Distance = Math.Sqrt(candidate.Offset.X * candidate.Offset.X + candidate.Offset.Y * candidate.Offset.Y),
            })
            .Where(candidate => candidate.Distance <= radius)
            .OrderBy(candidate => candidate.Distance)
            .Select(candidate => (Guid?)candidate.Id)
            .FirstOrDefault();
    }

    /// <summary>Moves the planning circle or pans the map while its corresponding drag gesture is active.</summary>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (planningDragOrigin is { } planningOrigin)
        {
            Point point = e.GetPosition(this);
            Point delta = point - planningOrigin;
            if (!planningCircleMoved && delta.X * delta.X + delta.Y * delta.Y < 9)
            {
                return;
            }

            planningCircleMoved = true;
            SetPlanningCircleFromPoint(point + planningDragCenterOffset);
            e.Handled = true;
            return;
        }

        if (dragOrigin is not { } origin)
        {
            return;
        }

        viewportOffset = ClampViewportOffset(
            dragStartOffset + (e.GetPosition(this) - origin),
            Bounds.Size,
            ViewportZoom
        );
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (capturedPlanningPointer is { } planningPointer && ReferenceEquals(e.Pointer, planningPointer))
        {
            if (planningCircleExistedAtPress && !planningCircleMoved)
            {
                SetCurrentValue(PlanningCircleCenterProperty, null);
            }

            StopPlanningCircleInteraction(e.Pointer);
            e.Handled = true;
            return;
        }

        StopDragging(e.Pointer);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        StopPlanningCircleInteraction(null);
        StopDragging(null);
    }

    internal static double NormalizeViewportZoom(double zoom) => double.IsFinite(zoom) ? Math.Clamp(zoom, 1, 15) : 1;

    internal static int GetMapRadiusKilometers(double locationRadiusMeters) =>
        Math.Max(4, (int)Math.Ceiling(locationRadiusMeters / 1000));

    internal static IReadOnlyList<DistanceRing> CreateDistanceRings(
        double radiusPixels,
        double zoom,
        int mapRadiusKilometers
    ) =>
        Enumerable
            .Range(1, Math.Max(1, mapRadiusKilometers))
            .Select(kilometers => new DistanceRing(
                kilometers,
                kilometers * radiusPixels / Math.Max(1, mapRadiusKilometers) * NormalizeViewportZoom(zoom)
            ))
            .ToArray();

    internal static double GetMarkerScale(double zoom) => Math.Clamp(Math.Sqrt(NormalizeViewportZoom(zoom)), 1, 3);

    internal static double GetBearingSpokeRadius(double radiusPixels, double zoom) =>
        Math.Max(0, radiusPixels) * NormalizeViewportZoom(zoom);

    internal static Pen CreateSightLinePen(IBrush brush, double markerScale) =>
        new(brush, 1.25 * markerScale, DashStyle.Dot, PenLineCap.Round);

    internal static double GetMarkerLabelScale(double zoom) =>
        Math.Clamp(Math.Pow(NormalizeViewportZoom(zoom), 0.25), 1, 1.8);

    internal static Vector ClampViewportOffset(Vector requested, Size viewportSize, double zoom)
    {
        double normalizedZoom = NormalizeViewportZoom(zoom);
        if (normalizedZoom <= 1 || viewportSize.Width <= 0 || viewportSize.Height <= 0)
        {
            return default;
        }

        return new Vector(
            Math.Clamp(
                requested.X,
                -viewportSize.Width * (normalizedZoom - 1) / 2,
                viewportSize.Width * (normalizedZoom - 1) / 2
            ),
            Math.Clamp(
                requested.Y,
                -viewportSize.Height * (normalizedZoom - 1) / 2,
                viewportSize.Height * (normalizedZoom - 1) / 2
            )
        );
    }

    private bool CanInteractWithViewport => AllowViewportInteraction && Survey is not null;

    private void OnViewportZoomChanged()
    {
        viewportOffset = ClampViewportOffset(viewportOffset, Bounds.Size, ViewportZoom);
        if (NormalizeViewportZoom(ViewportZoom) <= 1)
        {
            StopDragging(null);
        }

        InvalidateVisual();
    }

    private void StopDragging(IPointer? pointer)
    {
        if (dragOrigin is null)
        {
            return;
        }

        dragOrigin = null;
        if (capturedPointer is { } captured && (pointer is null || ReferenceEquals(pointer, captured)))
        {
            captured.Capture(null);
        }

        capturedPointer = null;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    private void BeginPlanningCircleInteraction(PointerPressedEventArgs e)
    {
        if (Survey is not { } survey)
        {
            return;
        }

        StopDragging(null);
        Point pointerPosition = e.GetPosition(this);
        planningDragOrigin = pointerPosition;
        planningCircleExistedAtPress = PlanningCircleCenter is not null;
        planningCircleMoved = false;
        planningDragCenterOffset = PlanningCircleCenter is { } planningCenter
            ? ToPoint(survey, planningCenter, GetViewportCenter(), GetMapScale(survey)) - pointerPosition
            : default;
        if (!planningCircleExistedAtPress)
        {
            SetPlanningCircleFromPoint(pointerPosition);
        }

        capturedPlanningPointer = e.Pointer;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void SetPlanningCircleFromPoint(Point point)
    {
        if (Survey is not { } survey)
        {
            return;
        }

        SetCurrentValue(
            PlanningCircleCenterProperty,
            ToSurfaceCoordinate(survey, point, GetViewportCenter(), GetMapScale(survey))
        );
        InvalidateVisual();
    }

    private void StopPlanningCircleInteraction(IPointer? pointer)
    {
        planningDragOrigin = null;
        planningDragCenterOffset = default;
        planningCircleExistedAtPress = false;
        planningCircleMoved = false;
        if (capturedPlanningPointer is { } captured && (pointer is null || ReferenceEquals(pointer, captured)))
        {
            captured.Capture(null);
        }

        capturedPlanningPointer = null;
    }

    private Point GetViewportCenter() => new Rect(Bounds.Size).Center + viewportOffset;

    private double GetMapScale(MineMapSurvey survey)
    {
        double radiusPixels = Math.Max(1, Math.Min(Bounds.Width, Bounds.Height) / 2 - 28);
        return radiusPixels
            / (GetMapRadiusKilometers(survey.LocationRadiusMeters) * 1000)
            * NormalizeViewportZoom(ViewportZoom);
    }

    private static Point ToPoint(MineMapSurvey survey, SurfaceCoordinate location, Point center, double scale)
    {
        double distance = SurfaceNavigation.GetDistance(survey.Center, location, survey.PlanetRadiusMeters);
        double bearing = SurfaceNavigation.GetBearing(survey.Center, location) * Math.PI / 180d;
        return new Point(
            center.X + Math.Sin(bearing) * distance * scale,
            center.Y - Math.Cos(bearing) * distance * scale
        );
    }

    internal static SurfaceCoordinate ToSurfaceCoordinate(MineMapSurvey survey, Point point, Point center, double scale)
    {
        Point offset = point - center;
        double distance = Math.Sqrt(offset.X * offset.X + offset.Y * offset.Y) / scale;
        double bearing = SurfaceNavigation.NormalizeDegrees(Math.Atan2(offset.X, -offset.Y) * 180 / Math.PI);
        return MineMapService.GetDestination(survey.Center, bearing, distance, survey.PlanetRadiusMeters);
    }

    private void DrawCommander(DrawingContext context, Point position, double heading, IBrush brush, double markerScale)
    {
        double radius = 6 * markerScale;
        var pen = new Pen(brush, 2 * markerScale);
        context.DrawEllipse(MapBackground ?? Brushes.Transparent, pen, position, radius, radius);
        context.DrawLine(pen, position, GetCommanderHeadingEnd(position, radius, heading));
    }

    internal static Point GetCommanderHeadingEnd(Point location, double radius, double heading = 0) =>
        GuardianSiteMapControl.GetCommanderHeadingEnd(location, radius, heading);

    internal static Point? GetSightLineEnd(Point start, Point mapCenter, double outerRingRadius, double heading)
    {
        if (!double.IsFinite(outerRingRadius) || outerRingRadius <= 0)
        {
            return null;
        }

        double normalizedHeading = double.IsFinite(heading) ? heading : 0;
        double radians = normalizedHeading * Math.PI / 180d;
        var direction = new Vector(Math.Sin(radians), -Math.Cos(radians));
        Vector offset = start - mapCenter;
        double projection = (offset.X * direction.X) + (offset.Y * direction.Y);
        double discriminant =
            (projection * projection)
            + (outerRingRadius * outerRingRadius)
            - (offset.X * offset.X)
            - (offset.Y * offset.Y);
        if (discriminant < 0)
        {
            return null;
        }

        double distance = -projection + Math.Sqrt(discriminant);
        return distance > 0 ? start + (direction * distance) : null;
    }

    internal readonly record struct DistanceRing(double Kilometers, double RadiusPixels);

    private static void DrawText(DrawingContext context, string value, Point origin, IBrush brush, double size)
    {
        var formatted = new FormattedText(
            value,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface("Century Gothic, Segoe UI, sans-serif"),
            size,
            brush
        );
        context.DrawText(formatted, origin);
    }
}
