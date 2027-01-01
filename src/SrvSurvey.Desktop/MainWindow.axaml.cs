using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SrvSurvey.Core.Network;
using SrvSurvey.Desktop.Configuration;
using SrvSurvey.Desktop.Input;
using SrvSurvey.Desktop.Localization;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.Runtime;
using SrvSurvey.Desktop.ViewModels;
using SrvSurvey.Desktop.Views;

namespace SrvSurvey.Desktop;

public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> WorkspaceViewTypes = new(StringComparer.Ordinal)
    {
        ["profile"] = typeof(CommanderProfileView),
        ["overview"] = typeof(OverviewView),
        ["exploration"] = typeof(ExplorationView),
        ["fleet-carrier"] = typeof(FleetCarrierWorkspaceView),
        ["firegroups"] = typeof(FiregroupsView),
        ["mining"] = typeof(MiningView),
        ["mine-map"] = typeof(MineMapView),
        ["exobiology"] = typeof(ExobiologyView),
        ["travel"] = typeof(TravelView),
        ["journeys"] = typeof(JourneysView),
        ["boxel"] = typeof(BoxelView),
        ["search"] = typeof(SearchView),
        ["bookmarks"] = typeof(BookmarksView),
        ["guardian"] = typeof(GuardianView),
        ["quests"] = typeof(QuestView),
        ["colonisation"] = typeof(ColonizationView),
        ["diagnostics"] = typeof(DiagnosticsView),
        ["settings"] = typeof(SettingsView),
        ["theme"] = typeof(ThemeView),
        ["guides"] = typeof(GuidesView),
    };

    private static readonly Dictionary<string, Func<MainWindowViewModel, object>> WorkspaceSubViewModels = new(
        StringComparer.Ordinal
    )
    {
        ["profile"] = static model => model.FrontierProfile,
        ["journeys"] = static model => model.Journey,
        ["bookmarks"] = static model => model.Bookmarks,
    };

    private readonly MainWindowViewModel viewModel;
    private readonly bool ownsApplicationLifetime;
    private readonly Dictionary<OverlaySettingsCategory, OverlayCategorySettingsWindow> overlaySettingsWindows = [];
    private readonly Dictionary<string, Control> realizedWorkspaceViews = new(StringComparer.Ordinal);
    private readonly JournalMonitorSession? monitorSession;
    private MainWindowViewModel? activeWorkspaceViewModel;
    private MiningView? miningWorkspacePage;
    private MineMapView? surfaceMiningWorkspacePage;
    private IReadOnlyList<MainWindowMonitor> applicationMonitors = [];
    private PixelPoint? lastNormalPosition;
    private Size lastNormalSize;
    private WindowState lastNonMinimizedState = WindowState.Normal;
    private bool applyingWindowPreferences;
    private int appliedApplicationScalePercent;
    private Task? closePreparationTask;
    private bool closeReady;
    private bool applicationWindowPositionSaved;
    private double defaultWindowWidth;
    private double expandedMiningWidth;
    private bool miningWidthExpanded;
    private bool pendingMiningWidthExpand;
    private TrayIcon? trayIcon;
    private Control? drawnTitleBar;

    public MainWindow()
        : this(new MainWindowViewModel(configuredJournalDirectory: null), ownsApplicationLifetime: true) { }

    internal MainWindow(MainWindowViewModel viewModel)
        : this(viewModel, ownsApplicationLifetime: false) { }

    internal MainWindow(MainWindowViewModel viewModel, bool ownsApplicationLifetime)
    {
        this.viewModel = viewModel;
        this.ownsApplicationLifetime = ownsApplicationLifetime;
        monitorSession = ownsApplicationLifetime ? new JournalMonitorSession() : null;
        InputContext = new ApplicationInputContext();
        InitializeComponent();
        DataContextChanged += OnWindowDataContextChanged;
        DataContext = viewModel;
        viewModel.DesktopBehavior.ApplicationWindowPreferencesChanged += OnApplicationWindowPreferencesChanged;
        Screens.Changed += OnScreensChanged;
        PositionChanged += OnPositionChanged;
        RefreshApplicationMonitors();
        ApplyApplicationWindowPreferences(
            viewModel.DesktopBehavior.LastApplicationWindowPosition,
            viewModel.DesktopBehavior.LastApplicationWindowGeometry
        );
        SizeChanged += OnMiningResultsSizeChanged;
        SizeChanged += OnWindowSizeChanged;
        viewModel.ReleaseUpdates.SetDiagnosticsNavigator(NavigateToReleaseUpdates);
        Opened += OnOpened;
        if (ownsApplicationLifetime)
        {
            viewModel.ProfileImportPreparing += StopMonitorForProfileImportAsync;
        }
        Activated += (_, _) =>
        {
            InputContext.SetActive(true);
            if (viewModel.Colonization.CarrierLinkWarning.Length > 0)
            {
                viewModel.Colonization.UpdateCarrierLinkWarning();
            }
        };
        Deactivated += (_, _) => InputContext.SetActive(false);
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, OnElementGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        trayIcon = CreateTrayIcon();
    }

    public ApplicationInputContext InputContext { get; }

    internal bool HasTrayIcon => trayIcon is not null;

    /// <summary>Activates the window when its content receives pointer input.</summary>
    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs eventArgs)
    {
        if (!IsActive)
        {
            Activate();
        }
    }

    /// <summary>Handles menu gestures on Avalonia's separate title-bar visual.</summary>
    private void OnDrawnTitleBarPointerPressed(object? sender, PointerPressedEventArgs eventArgs)
    {
        if (LinuxWindowOperationsMenu.TryShow(this, eventArgs))
        {
            eventArgs.Handled = true;
        }
    }

    private void ToggleSidebar_Click(object? sender, RoutedEventArgs eventArgs)
    {
        viewModel.IsSidebarCollapsed = !viewModel.IsSidebarCollapsed;
    }

    private void ToggleMiningWidth_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (GetMiningResultsWidthTarget() is not { } target)
        {
            return;
        }

        if (MiningWidthRestoreButton.IsVisible)
        {
            WindowState = WindowState.Normal;
            miningWidthExpanded = false;
            pendingMiningWidthExpand = false;
            Width = defaultWindowWidth;
            UpdateMiningWidthButton();
        }
        else
        {
            (double targetWidth, double frameWidth, Avalonia.Platform.Screen? screen) = ComputeExpandedMiningTarget(
                target
            );
            if (targetWidth <= Bounds.Width + 2)
            {
                UpdateMiningWidthButton();
                return;
            }

            if (screen is not null && screen.Scaling > 0)
            {
                int outerPixelWidth = (int)Math.Ceiling((targetWidth + frameWidth) * screen.Scaling);
                if (Position.X + outerPixelWidth > screen.WorkingArea.Right)
                {
                    int nextX = Math.Max(screen.WorkingArea.X, screen.WorkingArea.Right - outerPixelWidth);
                    Position = new PixelPoint(nextX, Position.Y);
                }
            }

            WindowState = WindowState.Normal;
            expandedMiningWidth = targetWidth;
            miningWidthExpanded = true;
            pendingMiningWidthExpand = true;
            Width = targetWidth;
            MiningWidthExpandButton.IsVisible = false;
            MiningWidthRestoreButton.IsVisible = true;
            Dispatcher.UIThread.Post(
                () =>
                {
                    pendingMiningWidthExpand = false;
                    UpdateMiningWidthButton();
                },
                DispatcherPriority.Loaded
            );
        }
    }

    private void OnWindowDataContextChanged(object? sender, EventArgs eventArgs) =>
        AttachWorkspaceViewModel(DataContext as MainWindowViewModel);

    private void AttachWorkspaceViewModel(MainWindowViewModel? next)
    {
        if (ReferenceEquals(activeWorkspaceViewModel, next))
        {
            return;
        }

        if (activeWorkspaceViewModel is not null)
        {
            activeWorkspaceViewModel.PropertyChanged -= OnWorkspaceViewModelPropertyChanged;
            activeWorkspaceViewModel.MineMap.PropertyChanged -= OnMiningWidthContextChanged;
            activeWorkspaceViewModel.MiningWorkspace.PropertyChanged -= OnMiningWidthContextChanged;
        }

        activeWorkspaceViewModel = next;
        foreach ((string key, Control view) in realizedWorkspaceViews)
        {
            ApplyWorkspaceViewDataContext(key, view, next);
        }

        if (next is not null)
        {
            next.PropertyChanged += OnWorkspaceViewModelPropertyChanged;
            next.MineMap.PropertyChanged += OnMiningWidthContextChanged;
            next.MiningWorkspace.PropertyChanged += OnMiningWidthContextChanged;
        }

        UpdateActiveWorkspaceView();
    }

    private void OnWorkspaceViewModelPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName is nameof(MainWindowViewModel.IsProfileSelected) or null or "")
        {
            UpdateActiveWorkspaceView();
        }
    }

    private static string? GetActiveWorkspaceKey(MainWindowViewModel? model)
    {
        if (model is null)
        {
            return null;
        }

        return model.IsProfileSelected ? "profile" : model.SelectedNavigation?.Key;
    }

    private void UpdateActiveWorkspaceView()
    {
        MainWindowViewModel? active = activeWorkspaceViewModel;
        string? activeKey = GetActiveWorkspaceKey(active);
        if (active is not null && activeKey is not null)
        {
            if (activeKey == "settings")
            {
                active.InputSettings.EnsureControllerDevicesDiscovered();
            }

            if (!realizedWorkspaceViews.ContainsKey(activeKey) && CreateWorkspaceView(activeKey, active) is { } created)
            {
                realizedWorkspaceViews[activeKey] = created;
                int insertIndex = MainWorkspace.Children.IndexOf(MiningWidthExpandButton);
                MainWorkspace.Children.Insert(insertIndex >= 0 ? insertIndex : MainWorkspace.Children.Count, created);
            }
        }

        foreach ((string key, Control view) in realizedWorkspaceViews)
        {
            view.IsVisible = string.Equals(key, activeKey, StringComparison.Ordinal);
        }

        UpdateMiningWidthButton();
    }

    private Control? CreateWorkspaceView(string key, MainWindowViewModel model)
    {
        if (!WorkspaceViewTypes.TryGetValue(key, out Type? viewType))
        {
            return null;
        }

        var control = (Control)Activator.CreateInstance(viewType)!;
        ApplyWorkspaceViewDataContext(key, control, model);
        if (control is MiningView miningView)
        {
            miningWorkspacePage = miningView;
            miningView.PowerplayResultsWidthTarget.Scroller.SizeChanged += OnMiningResultsSizeChanged;
        }
        else if (control is MineMapView mineMapView)
        {
            surfaceMiningWorkspacePage = mineMapView;
            mineMapView.SurfaceResultsWidthTarget.Scroller.SizeChanged += OnMiningResultsSizeChanged;
        }

        return control;
    }

    private static void ApplyWorkspaceViewDataContext(string key, Control control, MainWindowViewModel? model)
    {
        if (WorkspaceSubViewModels.TryGetValue(key, out Func<MainWindowViewModel, object>? selectDataContext))
        {
            control.DataContext = model is null ? null : selectDataContext(model);
        }
    }

    private (ScrollViewer Scroller, Control Table)? GetMiningResultsWidthTarget()
    {
        if (activeWorkspaceViewModel is not { } active)
        {
            return null;
        }

        if (active.IsMineMapSelected && active.MineMap.SelectedTab == 4)
        {
            return surfaceMiningWorkspacePage?.SurfaceResultsWidthTarget;
        }

        if (active.IsMiningSelected && active.MiningWorkspace.SelectedTab == 3)
        {
            return miningWorkspacePage?.PowerplayResultsWidthTarget;
        }

        return null;
    }

    private void OnMiningWidthContextChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (
            eventArgs.PropertyName
            is nameof(MineMapViewModel.SelectedTab)
                or nameof(MiningWorkspaceViewModel.SelectedTab)
        )
        {
            UpdateMiningWidthButton();
        }
    }

    private void OnMiningResultsSizeChanged(object? sender, SizeChangedEventArgs eventArgs) =>
        Dispatcher.UIThread.Post(UpdateMiningWidthButton, DispatcherPriority.Loaded);

    private static double GetMiningResultsOverflow((ScrollViewer Scroller, Control Table) target)
    {
        double contentWidth = Math.Max(
            target.Scroller.Extent.Width,
            Math.Max(target.Table.Bounds.Width, target.Table.MinWidth)
        );
        return Math.Max(0, contentWidth - target.Scroller.Viewport.Width);
    }

    private (double TargetWidth, double FrameWidth, Avalonia.Platform.Screen? Screen) ComputeExpandedMiningTarget(
        (ScrollViewer Scroller, Control Table) target
    )
    {
        double overflow = GetMiningResultsOverflow(target);
        double scale = (ApplicationScaleContainer.LayoutTransform as ScaleTransform)?.ScaleX ?? 1;
        double targetWidth = Bounds.Width + (overflow + 2) * scale;
        double frameWidth =
            FrameSize is { } frame && ClientSize.Width > 0 ? Math.Max(0, frame.Width - ClientSize.Width) : 0;
        Avalonia.Platform.Screen? screen = Screens.ScreenFromWindow(this);
        if (screen is not null && screen.Scaling > 0)
        {
            double maxClientWidth = Math.Max(MinWidth, screen.WorkingArea.Width / screen.Scaling - frameWidth);
            targetWidth = Math.Min(targetWidth, maxClientWidth);
        }

        return (targetWidth, frameWidth, screen);
    }

    private void UpdateMiningWidthButton()
    {
        if (GetMiningResultsWidthTarget() is not { } target)
        {
            MiningWidthExpandButton.IsVisible = false;
            MiningWidthRestoreButton.IsVisible = false;
            return;
        }

        if (miningWidthExpanded && !pendingMiningWidthExpand && Bounds.Width < expandedMiningWidth - 2)
        {
            miningWidthExpanded = false;
        }

        double overflow = GetMiningResultsOverflow(target);
        (double targetWidth, _, _) = ComputeExpandedMiningTarget(target);
        bool canGrow = overflow > 0 && targetWidth > Bounds.Width + 2;
        bool widerThanDefault = Bounds.Width > defaultWindowWidth + 2;
        bool restore = widerThanDefault && (miningWidthExpanded || overflow <= 2 || !canGrow);
        MiningWidthExpandButton.IsVisible = !restore && canGrow;
        MiningWidthRestoreButton.IsVisible = restore;
    }

    private void SelectNavigationItem_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (sender is Button { CommandParameter: NavigationItemViewModel navigationItem })
        {
            viewModel.SelectedNavigation = navigationItem;
        }
    }

    private void ToggleNavigationGroup_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (sender is Button { CommandParameter: string groupKey })
        {
            viewModel.ToggleNavigationGroup(groupKey);
        }
    }

    private async void OpenDiscord_Click(object? sender, RoutedEventArgs eventArgs)
    {
        if (!DesktopExternalEffectPolicy.IsAllowed)
        {
            Program.ApplicationLog?.Append(DesktopExternalEffectPolicy.DisabledMessage);
            return;
        }

        try
        {
            await Launcher.LaunchUriAsync(WellKnownUris.GuardianScienceCorpsDiscord);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            Program.ApplicationLog?.Append(
                "Could not open the Guardian Science Corps Discord link: " + exception.Message
            );
        }
    }

    private void OpenCategoryOverlaySettings_Click(object? sender, RoutedEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        if (
            sender is not Button { CommandParameter: string navigationKey }
            || !OverlaySettingsCategoryCatalog.TryGet(navigationKey, out OverlaySettingsCategoryDefinition? definition)
        )
        {
            return;
        }

        OpenWorkspaceOverlaySettings(definition.Category);
    }

    public void OpenWorkspaceOverlaySettings(OverlaySettingsCategory category)
    {
        OverlaySettingsCategoryDefinition definition = OverlaySettingsCategoryCatalog.All.Single(item =>
            item.Category == category
        );
        if (overlaySettingsWindows.TryGetValue(definition.Category, out OverlayCategorySettingsWindow? existing))
        {
            existing.Activate();
            return;
        }

        var window = new OverlayCategorySettingsWindow(definition, viewModel);
        overlaySettingsWindows.Add(definition.Category, window);
        window.Closed += (_, _) => overlaySettingsWindows.Remove(definition.Category);
        window.Show(this);
    }

    /// <summary>Completes window startup and attaches Linux decoration input.</summary>
    private void OnOpened(object? sender, EventArgs eventArgs)
    {
        Opened -= OnOpened;
        viewModel.Colonization.CanShowCarrierReview = () => IsVisible && WindowState != WindowState.Minimized;
        viewModel.Colonization.ShowCarrierReview = ShowCarrierReviewAsync;
        viewModel.Colonization.UpdateCarrierLinkWarning();
        if (OperatingSystem.IsLinux())
        {
            Dispatcher.UIThread.Post(AttachDrawnTitleBarMenu, DispatcherPriority.Loaded);
        }
        UpdateMiningWidthButton();
        MigrateLegacyOverlayScales();
        if (WindowState == WindowState.Normal)
        {
            lastNormalPosition = Position;
        }

        if (!ownsApplicationLifetime)
        {
            return;
        }

        _ = monitorSession!.Start(
            RunMonitorAsync,
            exception => Program.ApplicationLog?.Append("Journal monitor stopped unexpectedly: " + exception)
        );
    }

    private async Task ShowCarrierReviewAsync(
        string warning,
        IReadOnlyList<ColonizationCarrierChoice> choices,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        var dialog = new RavenCarrierLinkDialog(warning, choices);
        using CancellationTokenRegistration registration = token.Register(() => dialog.Close());
        if (await dialog.ShowDialog<ColonizationCarrierChoice?>(this) is { } choice && !token.IsCancellationRequested)
        {
            viewModel.Colonization.ShowCarrierProjects(choice.MarketId);
            viewModel.SelectedNavigation = viewModel.NavigationItems.First(item => item.Key == "colonisation");
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (realizedWorkspaceViews.GetValueOrDefault("colonisation") is ColonizationView page)
                    {
                        page.ShowProjectLinks();
                    }
                },
                DispatcherPriority.Loaded
            );
        }
    }

    /// <summary>Finds the title bar in the top-level host and subscribes to its pointer presses.</summary>
    private void AttachDrawnTitleBarMenu()
    {
        drawnTitleBar = this.GetVisualParent()
            ?.GetVisualDescendants()
            .OfType<Control>()
            .FirstOrDefault(control => control.Name == "PART_TitleBar");
        drawnTitleBar?.AddHandler(
            PointerPressedEvent,
            OnDrawnTitleBarPointerPressed,
            RoutingStrategies.Bubble,
            handledEventsToo: true
        );
    }

    private void MigrateLegacyOverlayScales()
    {
        double renderScaling = Screens.ScreenFromWindow(this)?.Scaling ?? RenderScaling;
        try
        {
            string status = viewModel.MigrateLegacyOverlayScales(renderScaling);
            if (!string.IsNullOrWhiteSpace(status))
            {
                Program.ApplicationLog?.Append(status);
            }
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Program.ApplicationLog?.Append("Legacy overlay scales were not migrated: " + exception.Message);
        }
    }

    internal void NavigateToReleaseUpdates()
    {
        viewModel.ShowDiagnostics(DiagnosticsWorkspaceTab.Updates);
    }

    private void OnScreensChanged(object? sender, EventArgs eventArgs)
    {
        if (applicationMonitors.SequenceEqual(MainWindowPlacement.DescribeScreens(Screens.All)))
        {
            return;
        }

        ApplicationWindowPosition? currentPosition = GetCurrentApplicationWindowPosition();
        ApplicationWindowGeometry? currentGeometry = GetCurrentApplicationWindowGeometry(currentPosition);
        RefreshApplicationMonitors();
        ApplyApplicationWindowPreferences(currentPosition, currentGeometry);
    }

    private void OnApplicationWindowPreferencesChanged(object? sender, EventArgs eventArgs)
    {
        ApplyApplicationWindowPreferences(
            lastPosition: null,
            GetCurrentApplicationWindowGeometry(GetCurrentApplicationWindowPosition())
        );
    }

    private void OnPositionChanged(object? sender, PixelPointEventArgs eventArgs)
    {
        if (WindowState == WindowState.Normal)
        {
            lastNormalPosition = eventArgs.Point;
            if (GetMiningResultsWidthTarget() is not null)
            {
                UpdateMiningWidthButton();
            }
        }
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs eventArgs)
    {
        if (!applyingWindowPreferences && WindowState == WindowState.Normal)
        {
            lastNormalSize = eventArgs.NewSize;
        }
    }

    private void RefreshApplicationMonitors()
    {
        applicationMonitors = MainWindowPlacement.DescribeScreens(Screens.All);
        viewModel.DesktopBehavior.SetAvailableMonitors(
            applicationMonitors.Select(monitor => new ApplicationMonitorOption(monitor.Id, monitor.DisplayName))
        );
        viewModel.OverlayBehavior.SetAvailableMonitors(
            applicationMonitors.Select(monitor => new ApplicationMonitorOption(monitor.Id, monitor.DisplayName))
        );
    }

    /// <summary>Provides the overlay monitor's cached desktop bounds to input discovery without reading UI screens off-thread.</summary>
    internal PixelRect? GetOverlayMonitorBounds() =>
        SrvSurvey
            .Desktop.Platform.Overlay.AvaloniaOverlayPositionEditorHost.ResolveFallbackMonitor(
                Volatile.Read(ref applicationMonitors),
                viewModel.OverlayBehavior.PreferredMonitorId
            )
            ?.Bounds;

    private void ApplyApplicationWindowPreferences(
        ApplicationWindowPosition? lastPosition,
        ApplicationWindowGeometry? lastGeometry = null
    )
    {
        string? automaticMonitorId = IsVisible ? Screens.ScreenFromWindow(this)?.DisplayName : null;
        MainWindowPlacementResult placement = MainWindowPlacement.Resolve(
            applicationMonitors,
            viewModel.DesktopBehavior.PreferredMonitorId,
            viewModel.DesktopBehavior.ApplicationWindowScalePercent,
            automaticMonitorId,
            lastPosition,
            lastGeometry
        );
        bool keepMinimized = WindowState == WindowState.Minimized;
        applyingWindowPreferences = true;
        try
        {
            if (!keepMinimized)
            {
                WindowState = WindowState.Normal;
            }
            lastNormalSize = new Size(placement.Width, placement.Height);
            appliedApplicationScalePercent = viewModel.DesktopBehavior.ApplicationWindowScalePercent;
            MinWidth = placement.MinimumWidth;
            MinHeight = placement.MinimumHeight;
            Width = placement.Width;
            defaultWindowWidth = placement.Width;
            miningWidthExpanded = false;
            Height = placement.Height;
            ApplicationScaleContainer.LayoutTransform = new ScaleTransform(
                placement.ApplicationScale,
                placement.ApplicationScale
            );
            if (placement.Position is { } position)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = position;
                lastNormalPosition = position;
            }
            WindowState restoredState = placement.Maximized ? WindowState.Maximized : WindowState.Normal;
            if (keepMinimized)
            {
                lastNonMinimizedState = restoredState;
            }
            else
            {
                WindowState = restoredState;
            }
        }
        finally
        {
            applyingWindowPreferences = false;
        }
    }

    private ApplicationWindowPosition? GetCurrentApplicationWindowPosition()
    {
        PixelPoint? position = WindowState == WindowState.Normal ? Position : lastNormalPosition;
        if (position is not { } point)
        {
            return null;
        }

        MainWindowMonitor? monitor = applicationMonitors.FirstOrDefault(candidate =>
            point.X >= candidate.Bounds.X
            && point.X < candidate.Bounds.X + candidate.Bounds.Width
            && point.Y >= candidate.Bounds.Y
            && point.Y < candidate.Bounds.Y + candidate.Bounds.Height
        );
        if (monitor is null && Screens.ScreenFromWindow(this) is { } screen)
        {
            string screenId = MainWindowPlacement.DescribeScreens([screen])[0].Id;
            monitor = applicationMonitors.FirstOrDefault(candidate => candidate.Id == screenId);
        }
        return monitor is null ? null : new ApplicationWindowPosition(point.X, point.Y, monitor.Id);
    }

    private ApplicationWindowGeometry? GetCurrentApplicationWindowGeometry(ApplicationWindowPosition? position)
    {
        MainWindowMonitor? monitor = applicationMonitors.FirstOrDefault(candidate =>
            candidate.Id == position?.MonitorId
        );
        if (monitor is null || lastNormalSize.Width <= 0 || lastNormalSize.Height <= 0)
        {
            return null;
        }

        return new ApplicationWindowGeometry(
            lastNormalSize.Width,
            lastNormalSize.Height,
            lastNonMinimizedState == WindowState.Maximized,
            appliedApplicationScalePercent,
            monitor.Scaling,
            monitor.Bounds.Width,
            monitor.Bounds.Height
        );
    }

    private async Task RunMonitorAsync(CancellationToken cancellationToken)
    {
        _ = viewModel.ReleaseUpdates.CheckAsync();
        _ = viewModel.ReferenceDataUpdates.RefreshAsync();
        await viewModel.RefreshAsync();
        if (!cancellationToken.IsCancellationRequested)
        {
            _ = viewModel.DesktopBehavior.RequestStartupFocus();
            await viewModel.MonitorAsync(cancellationToken: cancellationToken);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && WindowState is WindowState.Normal or WindowState.Maximized)
        {
            lastNonMinimizedState = WindowState;
        }

        if (change.Property == WindowStateProperty && WindowState == WindowState.Minimized)
        {
            _ = viewModel.DesktopBehavior.RequestMinimizeFocus();
            if (viewModel.DesktopBehavior.MinimizeToTray && trayIcon is not null)
            {
                ShowInTaskbar = false;
                Hide();
            }
        }
    }

    private async Task StopMonitorForProfileImportAsync()
    {
        JournalMonitorSession session =
            monitorSession
            ?? throw new InvalidOperationException("An application-owned window requires a monitor session.");
        await session.StopAsync();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        RememberCurrentPositionForShutdown();

        if (!ownsApplicationLifetime)
        {
            base.OnClosing(e);
            return;
        }

        if (!closeReady)
        {
            e.Cancel = true;
            base.OnClosing(e);
            closePreparationTask ??= PrepareToCloseAsync();
            return;
        }

        base.OnClosing(e);
    }

    internal void RememberCurrentPositionForShutdown()
    {
        if (!applicationWindowPositionSaved && GetCurrentApplicationWindowPosition() is { } position)
        {
            applicationWindowPositionSaved = true;
            ApplicationWindowGeometry? geometry = GetCurrentApplicationWindowGeometry(position);
            if (geometry is not null)
            {
                viewModel.DesktopBehavior.RememberApplicationWindowGeometry(position, geometry);
            }
            else
            {
                viewModel.DesktopBehavior.RememberApplicationWindowPosition(position);
            }
        }
    }

    private async Task PrepareToCloseAsync()
    {
        try
        {
            JournalMonitorSession session =
                monitorSession
                ?? throw new InvalidOperationException("An application-owned window requires a monitor session.");
            await session.StopAsync();
        }
        catch (Exception exception)
        {
            Program.ApplicationLog?.Append("Journal monitor shutdown failed: " + exception);
        }

        try
        {
            await viewModel.DisposeAsync();
        }
        catch (Exception exception)
        {
            Program.ApplicationLog?.Append("Application service shutdown failed: " + exception);
        }
        finally
        {
            closeReady = true;
            Dispatcher.UIThread.Post(Close);
        }
    }

    /// <summary>Detaches the title-bar handler and releases window dependents.</summary>
    protected override void OnClosed(EventArgs e)
    {
        viewModel.Colonization.ShowCarrierReview = null;
        viewModel.Colonization.CanShowCarrierReview = null;
        drawnTitleBar?.RemoveHandler(PointerPressedEvent, OnDrawnTitleBarPointerPressed);
        drawnTitleBar = null;
        DataContextChanged -= OnWindowDataContextChanged;
        AttachWorkspaceViewModel(null);
        surfaceMiningWorkspacePage?.SurfaceResultsWidthTarget.Scroller.SizeChanged -= OnMiningResultsSizeChanged;
        miningWorkspacePage?.PowerplayResultsWidthTarget.Scroller.SizeChanged -= OnMiningResultsSizeChanged;
        SizeChanged -= OnMiningResultsSizeChanged;
        SizeChanged -= OnWindowSizeChanged;
        ReleaseRuntimeDependents();
        base.OnClosed(e);
    }

    internal void ReleaseRuntimeDependents()
    {
        foreach (OverlayCategorySettingsWindow? window in overlaySettingsWindows.Values.ToArray())
        {
            window.Close();
        }

        overlaySettingsWindows.Clear();
        InputContext.SetActive(false);
        InputContext.SetTextInputActive(false);
        if (ownsApplicationLifetime)
        {
            viewModel.ProfileImportPreparing -= StopMonitorForProfileImportAsync;
        }
        viewModel.DesktopBehavior.ApplicationWindowPreferencesChanged -= OnApplicationWindowPreferencesChanged;
        Screens.Changed -= OnScreensChanged;
        PositionChanged -= OnPositionChanged;
        viewModel.ReleaseUpdates.SetDiagnosticsNavigator(null);
        if (trayIcon is not null)
        {
            if (Application.Current is { } application)
            {
                TrayIcon.SetIcons(application, null);
            }

            trayIcon.Dispose();
            trayIcon = null;
        }
    }

    private TrayIcon? CreateTrayIcon()
    {
        if (Application.Current is not { } application)
        {
            return null;
        }

        try
        {
            var menu = new NativeMenu();
            var showItem = new NativeMenuItem(LocalizationCatalog.Translate("Show SrvSurvey"));
            showItem.Click += (_, _) => RestoreFromTray();
            menu.Items.Add(showItem);

            var settingsItem = new NativeMenuItem(LocalizationCatalog.Translate("Settings"));
            settingsItem.Click += (_, _) =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    viewModel.ShowSettings();
                    RestoreFromTrayCore();
                });
            };
            menu.Items.Add(settingsItem);
            menu.Items.Add(new NativeMenuItemSeparator());

            var closeItem = new NativeMenuItem(LocalizationCatalog.Translate("Close"));
            closeItem.Click += (_, _) => Dispatcher.UIThread.Post(Close);
            menu.Items.Add(closeItem);

            var icon = new TrayIcon
            {
                Icon = new WindowIcon(AssetLoader.Open(WellKnownUris.DesktopLogoAsset)),
                ToolTipText = LocalizationCatalog.Translate("SrvSurvey - click to show"),
                Menu = menu,
                IsVisible = true,
            };
            icon.Clicked += (_, _) => RestoreFromTray();
            TrayIcon.SetIcons(application, [icon]);
            return icon;
        }
        catch (Exception exception)
            when (exception is IOException or InvalidOperationException or NotSupportedException)
        {
            viewModel.DesktopBehavior.ReportTrayUnavailable(exception.Message);
            return null;
        }
    }

    private void RestoreFromTray()
    {
        Dispatcher.UIThread.Post(RestoreFromTrayCore);
    }

    private void RestoreFromTrayCore()
    {
        ShowInTaskbar = true;
        if (!IsVisible)
        {
            Show();
        }

        WindowState = lastNonMinimizedState;
        Activate();
    }

    public void RestoreAndActivate()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            RestoreFromTrayCore();
            return;
        }

        Dispatcher.UIThread.Post(RestoreFromTrayCore);
    }

    private void OnElementGotFocus(object? sender, RoutedEventArgs eventArgs)
    {
        InputContext.SetTextInputActive(eventArgs.Source is TextBox);
    }
}
