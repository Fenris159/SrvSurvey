using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SrvSurvey.Desktop;

[assembly: AvaloniaTestApplication(typeof(SrvSurvey.Desktop.Tests.Infrastructure.AvaloniaHeadlessTestApplication))]

namespace SrvSurvey.Desktop.Tests.Infrastructure;

public static class AvaloniaHeadlessTestApplication
{
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder
            .Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}

/// <summary>Flushes Avalonia layout and UI dispatcher queues without rasterizing Skia pixels.</summary>
internal static class HeadlessLayout
{
    public static void Flush(TopLevel window)
    {
        ArgumentNullException.ThrowIfNull(window);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    public static void FlushWithInput(TopLevel window)
    {
        Flush(window);
        if (window is Window host)
        {
            using WriteableBitmap? frame = host.CaptureRenderedFrame();
            if (frame is null)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            }
        }
        else
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
