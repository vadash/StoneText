namespace StoneText.App.ViewModels;

/// <summary>
/// The STT worker launch facts the Voice transcription runs under: the bundled interpreter,
/// the worker script, and its working directory. Seeded once from the application folder at
/// startup; the default answers from the app base directory so detached compositions work.
/// </summary>
internal static class VoiceSttLaunch
{
    private static string _root = AppContext.BaseDirectory;

    internal static void Seed(string appRoot) => _root = appRoot;

    public static string PythonExecutable => Path.Combine(_root, "runtime", "stt", "python.exe");

    public static string WorkerScript => Path.Combine(_root, "workers", "stt", "worker.py");

    public static string WorkingDirectory => _root;
}
