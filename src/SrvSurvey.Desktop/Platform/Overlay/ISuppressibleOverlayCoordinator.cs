namespace SrvSurvey.Desktop.Platform.Overlay;

internal interface ISuppressibleOverlayCoordinator : IDisposable
{
    void SetSuppressed(bool suppressed);
}
