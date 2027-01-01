using System.Runtime.InteropServices;

namespace SrvSurvey.Core.Search;

internal sealed class NativePegeRuntime : IPegeRuntime, IGalaxySearchRuntime
{
    private delegate nint OpenEngine();
    private delegate nint PredictBoxel(nint engine, long address, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    private delegate void CloseEngine(nint engine);

    private nint library;
    private nint engine;
    private OpenEngine? openEngine;
    private PredictBoxel? predict;
    private PredictBoxel? search;
    private CloseEngine? close;
    private bool initialized;

    public string? Predict(long systemAddress, string generatedName)
    {
        Load();
        return engine == 0 ? null : Marshal.PtrToStringUTF8(predict!(engine, systemAddress, generatedName));
    }

    public string? Search(long boxelAddress, string originName)
    {
        Load(requireSearch: true);
        if (engine == 0 || search is null)
        {
            throw new NotSupportedException();
        }
        return Marshal.PtrToStringUTF8(search(engine, boxelAddress, originName));
    }

    private void Load(bool requireSearch = false)
    {
        if (!initialized)
        {
            initialized = true;
            LoadExports();
        }
        if (openEngine is not null && (!requireSearch || search is not null))
        {
            engine = openEngine();
            openEngine = null;
        }
    }

    private void LoadExports()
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
        if (NativeLibrary.TryGetExport(library, "pege_search_v1", out nint find))
        {
            search = Marshal.GetDelegateForFunctionPointer<PredictBoxel>(find);
        }
        close = Marshal.GetDelegateForFunctionPointer<CloseEngine>(release);
        openEngine = Marshal.GetDelegateForFunctionPointer<OpenEngine>(open);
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
            openEngine = null;
            NativeLibrary.Free(library);
            library = 0;
        }
    }
}
