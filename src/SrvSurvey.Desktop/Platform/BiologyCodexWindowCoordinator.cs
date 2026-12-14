using System.ComponentModel;
using Avalonia.Controls;
using SrvSurvey.Desktop.ViewModels;

namespace SrvSurvey.Desktop.Platform;

public sealed class BiologyCodexWindowCoordinator : IDisposable
{
    private readonly BiologyCodexViewModel viewModel;
    private readonly CodexImageSettingsViewModel imageSettings;
    private readonly CodexImageCache imageCache;
    private readonly SingleInstanceWindowCoordinator<BiologyCodexWindow> windowHost;

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Usage",
        "CA2213:Disposable fields should be disposed",
        Justification = "The pre-download worker disposes the captured source in its finally block."
    )]
    private CancellationTokenSource? preDownloadCancellation;
    private bool disposed;

    public BiologyCodexWindowCoordinator(
        BiologyCodexViewModel viewModel,
        Window owner,
        CodexImageSettingsViewModel imageSettings,
        CodexImageCache? imageCache = null
    )
    {
        this.viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        windowHost = new SingleInstanceWindowCoordinator<BiologyCodexWindow>(owner);
        this.imageSettings = imageSettings ?? throw new ArgumentNullException(nameof(imageSettings));
        this.imageCache =
            imageCache
            ?? new CodexImageCache(() =>
                new CodexImageLocations(
                    imageSettings.EffectiveCacheDirectory,
                    imageSettings.EffectiveLocalFloraDirectory
                )
            );
        imageSettings.PropertyChanged += OnImageSettingsPropertyChanged;
        viewModel.SetWindowOpener(ShowOrActivateAsync);
        RestartPreDownload();
    }

    public bool IsVisible => windowHost.IsVisible;

    public Task<bool> ShowOrActivateAsync() =>
        Task.FromResult(
            windowHost.ShowOrActivate(() => new BiologyCodexWindow(viewModel, imageCache), () => viewModel.HasSystem)
        );

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        viewModel.SetWindowOpener(null);
        imageSettings.PropertyChanged -= OnImageSettingsPropertyChanged;
        preDownloadCancellation?.Cancel();
        windowHost.Dispose();
        imageCache.Dispose();
    }

    private void OnImageSettingsPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (
            string.IsNullOrEmpty(eventArgs.PropertyName)
            || eventArgs.PropertyName
                is nameof(CodexImageSettingsViewModel.PreDownload)
                    or nameof(CodexImageSettingsViewModel.CacheDirectory)
                    or nameof(CodexImageSettingsViewModel.LocalFloraDirectory)
        )
        {
            RestartPreDownload();
        }
    }

    private void RestartPreDownload()
    {
        preDownloadCancellation?.Cancel();
        if (disposed || !imageSettings.PreDownload)
        {
            imageSettings.SetReadyStatus();
            return;
        }

        var cancellation = new CancellationTokenSource();
        preDownloadCancellation = cancellation;
        _ = RunPreDownloadAsync(cancellation);
    }

    private async Task RunPreDownloadAsync(CancellationTokenSource cancellation)
    {
        try
        {
            imageSettings.SetPreDownloadStatus(true, "Preparing the Codex biology image cache...");
            var progress = new Progress<CodexImagePreDownloadProgress>(value =>
            {
                if (!cancellation.IsCancellationRequested)
                {
                    imageSettings.SetPreDownloadStatus(
                        true,
                        $"Preparing Codex images: {value.Completed:N0} of {value.Total:N0} checked, "
                            + $"{value.Downloaded:N0} downloaded, {value.Failed:N0} unavailable."
                    );
                }
            });
            IEnumerable<CodexImageRequest> requests = imageSettings
                .BiologyEntries.Where(entry => !string.IsNullOrWhiteSpace(entry.ImageUrl))
                .Select(entry => new CodexImageRequest(
                    entry.EntryId,
                    entry.ImageUrl!,
                    entry.GetLegacyLocalImageName()
                ));
            CodexImagePreDownloadResult result = await imageCache.PreDownloadAsync(
                requests,
                progress,
                cancellation.Token
            );
            imageSettings.SetPreDownloadStatus(
                false,
                $"Codex image cache ready: {result.Downloaded:N0} downloaded, "
                    + $"{result.Cached:N0} already cached, {result.Local:N0} local, "
                    + $"and {result.Failed:N0} unavailable."
            );
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!imageSettings.PreDownload)
            {
                imageSettings.SetReadyStatus();
            }
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or InvalidDataException
                        or InvalidOperationException
                        or ObjectDisposedException
            )
        {
            imageSettings.SetPreDownloadStatus(false, "Codex background downloading stopped: " + exception.Message);
        }
        finally
        {
            if (ReferenceEquals(preDownloadCancellation, cancellation))
            {
                preDownloadCancellation = null;
            }

            cancellation.Dispose();
        }
    }
}
