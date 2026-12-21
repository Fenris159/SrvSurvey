using System.Runtime.InteropServices;

namespace SrvSurvey.Core.Search;

internal sealed class NativePegeRuntime : IPegeRuntime
{
    private delegate nint OpenEngine();
    private delegate nint PredictBoxel(nint engine, long address, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    private delegate void CloseEngine(nint engine);

    private nint library;
    private nint engine;
    private PredictBoxel? predict;
    private CloseEngine? close;
    private bool initialized;

    public string? Predict(long systemAddress, string generatedName)
    {
        if (!initialized)
        {
            initialized = true;
            Load();
        }

        return engine == 0 ? null : Marshal.PtrToStringUTF8(predict!(engine, systemAddress, generatedName));
    }

    private void Load()
    {
        string file = OperatingSystem.IsWindows() ? "pege.dll" : "libpege.so";
        string path = Path.Combine(AppContext.BaseDirectory, "pege", file);
        if (!File.Exists(path))
        {
            path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SrvSurvey-Pege",
                file
            );
        }

        if (
            !NativeLibrary.TryLoad(path, out library)
            || !NativeLibrary.TryGetExport(library, "pege_open_v1", out nint open)
            || !NativeLibrary.TryGetExport(library, "pege_predict_v1", out nint query)
            || !NativeLibrary.TryGetExport(library, "pege_close_v1", out nint release)
        )
        {
            return;
        }

        predict = Marshal.GetDelegateForFunctionPointer<PredictBoxel>(query);
        close = Marshal.GetDelegateForFunctionPointer<CloseEngine>(release);
        engine = Marshal.GetDelegateForFunctionPointer<OpenEngine>(open)();
    }

    public void Dispose()
    {
        if (engine != 0)
        {
            close!(engine);
            engine = 0;
        }
        if (library != 0)
        {
            NativeLibrary.Free(library);
            library = 0;
        }
    }
}
