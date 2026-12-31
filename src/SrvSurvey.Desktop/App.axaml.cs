using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Templates;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using SrvSurvey.Core.Storage;
using SrvSurvey.Desktop.Behaviors;
using SrvSurvey.Desktop.Platform;
using SrvSurvey.Desktop.ProfileSync;
using SrvSurvey.Desktop.Runtime;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop;

public sealed partial class App : Application
{
#if DEBUG
    private static int developerToolsAttached;
#endif

    private DesktopRuntime? desktopRuntime;

    public override void Initialize()
    {
        OverlayPopupPlacementBehavior.Register();
        ToolTipContentBehavior.Register();
        AvaloniaXamlLoader.Load(this);
        DataTemplates.Add(
            new FuncDataTemplate(
                data => data is MiningPriceReport,
                (data, _) =>
                {
                    var report = (MiningPriceReport)data!;
                    var label = new TextBlock { Text = report.ToString() };
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
                    timer.Tick += (_, _) => label.Text = report.ToString();
                    label.AttachedToVisualTree += (_, _) =>
                    {
                        label.Text = report.ToString();
                        timer.Start();
                    };
                    label.DetachedFromVisualTree += (_, _) => timer.Stop();
                    return label;
                }
            )
        );
#if DEBUG
        if (Interlocked.Exchange(ref developerToolsAttached, 1) == 0)
        {
            this.AttachDeveloperTools();
        }
#endif
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (OperatingSystem.IsMacOS())
            {
                desktop.ShutdownRequested += (sender, eventArgs) =>
                {
                    if (
                        desktopRuntime is not null
                        && desktopRuntime.RequestApplicationShutdown(IsMacOsSessionEnding())
                    )
                    {
                        eventArgs.Cancel = true;
                    }
                };
            }
            _ = StartDesktopAsync(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Checks instance ownership, starts optional profile sync, and constructs the desktop on the UI thread.</summary>
    private async Task StartDesktopAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        SrvSurvey.Desktop.ProfileSync.ProfileSyncService? profileSync = null;
        ApplicationInstanceManager? instanceManager = null;
        try
        {
            (ApplicationStartupInstanceDecision startupDecision, instanceManager) = await EvaluateStartupAsync(desktop)
                .ConfigureAwait(false);
            if (startupDecision == ApplicationStartupInstanceDecision.Exit)
            {
                await ShutdownOnUiThreadAsync(desktop);
                return;
            }

            if (Program.StartupContext?.DiagnosticReplay is null)
            {
                profileSync = await StartProfileSyncAsync(
                        () =>
                            new ProfileSyncService(
                                new ProfileSyncStore(
                                    Program.StartupContext?.AppDataPaths ?? AppDataPaths.ResolveCurrent()
                                ),
                                log: message => Program.ApplicationLog?.Append(message)
                            ),
                        message => Program.ApplicationLog?.Append(message),
                        Program.UpdateStartupMode
                    )
                    .ConfigureAwait(false);
            }

            // Instance scanning resumes off the UI thread; Avalonia window construction must not.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                string language = SrvSurvey.Desktop.Localization.LocalizationCatalog.NormalizeLanguage(
                    SrvSurvey.Desktop.Configuration.LocalizationSettingsStore.ResolveCurrent(
                        Program.StartupContext?.AppDataPaths ?? AppDataPaths.ResolveCurrent()
                    )
                );
                if (
                    !string.Equals(
                        language,
                        SrvSurvey.Desktop.Localization.LocalizationCatalog.CurrentLanguage,
                        StringComparison.Ordinal
                    )
                )
                {
                    SrvSurvey.Desktop.Localization.LocalizationCatalog.Initialize(language);
                    SrvSurvey.Desktop.Localization.LocalizationCatalog.ApplyCulture(language);
                }
                desktopRuntime = DesktopRuntime.Start(
                    this,
                    desktop,
                    new DesktopStartup(Program.StartupArguments, Program.ApplicationLog)
                    {
                        AppDataPathsOverride = Program.StartupContext?.AppDataPaths,
                        ProfileSyncService = profileSync,
                        ApplicationInstanceManager = instanceManager,
                        DiagnosticReplay = Program.StartupContext?.DiagnosticReplay,
                        BringMainWindowToFront =
                            startupDecision == ApplicationStartupInstanceDecision.ReplacedExisting
                            || Program.UpdateStartupMode == ApplicationUpdateStartupMode.Confirm,
                        OnRuntimeReplaced = replacement => desktopRuntime = replacement,
                    }
                );
            });
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or InvalidOperationException
                        or NotSupportedException
            )
        {
            Program.ApplicationLog?.Append("Application startup failed: " + exception.Message);
            await Console.Error.WriteLineAsync("SrvSurvey could not start safely: " + exception.Message);
            await ShutdownOnUiThreadAsync(desktop, exitCode: 1);
        }
        finally
        {
            if (desktopRuntime is null)
            {
                profileSync?.Dispose();
                if (instanceManager is not null)
                {
                    await instanceManager.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>Starts optional sync, releasing failed services so the desktop can construct its fallback.</summary>
    internal static async Task<ProfileSyncService?> StartProfileSyncAsync(
        Func<ProfileSyncService> createService,
        Action<string> log,
        ApplicationUpdateStartupMode updateMode = ApplicationUpdateStartupMode.Normal
    )
    {
        ProfileSyncService? service = null;
        try
        {
            service = createService();
            bool deferCloudSync = updateMode == ApplicationUpdateStartupMode.Confirm;
            if (deferCloudSync)
            {
                log("Update startup: preparing local profile recovery without waiting for Google Drive.");
            }
            await service.StartupAsync(deferCloudSync: deferCloudSync).ConfigureAwait(false);
            if (deferCloudSync)
            {
                log("Update startup: local profile ready; constructing the desktop.");
            }
            return service;
        }
        catch (ProfileInitializationException exception)
        {
            service?.Dispose();
            log("Local profile initialization failed: " + exception);
            throw;
        }
        catch (Exception exception)
        {
            log("Startup profile sync skipped: " + exception);
            service?.Dispose();
            return null;
        }
    }

    private static async Task ShutdownOnUiThreadAsync(IClassicDesktopStyleApplicationLifetime desktop, int exitCode = 0)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            desktop.Shutdown(exitCode);
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(() => desktop.Shutdown(exitCode));
    }

    private async Task<(
        ApplicationStartupInstanceDecision Decision,
        ApplicationInstanceManager? InstanceManager
    )> EvaluateStartupAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (
            ApplicationUpdateBootstrap.ShouldBypassStartupInstanceGate(
                Program.UpdateStartupMode,
                Program.StartupArguments
            )
        )
        {
            return (ApplicationStartupInstanceDecision.Continue, null);
        }

        AppDataPaths appDataPaths = Program.StartupContext?.AppDataPaths ?? AppDataPaths.ResolveCurrent();
        var manager = new ApplicationInstanceManager(
            appDataPaths.DataDirectory,
            () => RequestInstanceShutdownAsync(desktop),
            message => Program.ApplicationLog?.Append(message)
        );
        try
        {
            var gate = new ApplicationStartupInstanceGate(manager);
            ApplicationStartupInstanceDecision decision = await gate.EvaluateAsync(
                concurrentInstanceAuthorized: false,
                (scan, closeOtherInstances, cancellationToken) =>
                    ShowExistingInstancePromptAsync(desktop, scan, closeOtherInstances, cancellationToken)
            );
            if (decision == ApplicationStartupInstanceDecision.Exit)
            {
                await manager.DisposeAsync().ConfigureAwait(false);
                return (decision, null);
            }

            return (decision, manager);
        }
        catch
        {
            await manager.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private Task RequestInstanceShutdownAsync(IClassicDesktopStyleApplicationLifetime desktop) =>
        desktopRuntime is { } runtime
            ? runtime.RequestRemoteInstanceShutdownAsync()
            : RequestStartupShutdownAsync(desktop);

    private static async Task<bool> ShowExistingInstancePromptAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        ApplicationInstanceScan scan,
        Func<Task> closeOtherInstances,
        CancellationToken cancellationToken
    )
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            return await await Dispatcher.UIThread.InvokeAsync(
                () => ShowExistingInstancePromptAsync(desktop, scan, closeOtherInstances, cancellationToken),
                DispatcherPriority.Normal,
                cancellationToken
            );
        }

        cancellationToken.ThrowIfCancellationRequested();
        var dialog = new MultipleApplicationInstancesDialog(scan, closeOtherInstances);
        desktop.MainWindow = dialog;
        return await dialog.ShowForStartupAsync();
    }

    private static Task RequestStartupShutdownAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        Dispatcher.UIThread.Post(() => desktop.Shutdown());
        return Task.CompletedTask;
    }

    internal static bool IsMacOsSessionEnding()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return false;
        }

        try
        {
            nint managerClass = objc_getClass("NSAppleEventManager");
            if (managerClass == 0)
            {
                return false;
            }

            nint manager = objc_msgSend_IntPtr(managerClass, sel_registerName("sharedAppleEventManager"));
            if (manager == 0)
            {
                return false;
            }

            nint currentEvent = objc_msgSend_IntPtr(manager, sel_registerName("currentAppleEvent"));
            if (currentEvent == 0)
            {
                return false;
            }

            const uint kAEQuitReason = 0x7768793Fu; // 'why?'
            nint reasonDescriptor = objc_msgSend_IntPtr_UInt32(
                currentEvent,
                sel_registerName("attributeDescriptorForKeyword:"),
                kAEQuitReason
            );
            if (reasonDescriptor == 0)
            {
                return false;
            }

            uint quitReason = objc_msgSend_UInt32(reasonDescriptor, sel_registerName("typeCodeValue"));
            return IsMacOsSessionEndingQuitReason(quitReason);
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsMacOsSessionEndingQuitReason(uint quitReason) =>
        quitReason
            is 0x6C6F676Fu // 'logo' (kAELogOut)
                or 0x726C676Fu // 'rlgo' (kAEReallyLogOut)
                or 0x72727374u // 'rrst' (kAEShowRestartDialog)
                or 0x7273646Eu // 'rsdn' (kAEShowShutdownDialog)
                or 0x72657374u // 'rest' (kAERestart)
                or 0x73687574u; // 'shut' (kAEShutDown)

    [LibraryImport("/usr/lib/libobjc.A.dylib", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport("/usr/lib/libobjc.A.dylib", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static partial nint objc_msgSend_IntPtr(nint receiver, nint selector);

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static partial nint objc_msgSend_IntPtr_UInt32(nint receiver, nint selector, uint arg1);

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static partial uint objc_msgSend_UInt32(nint receiver, nint selector);
}
