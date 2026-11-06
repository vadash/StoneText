namespace StoneText.App.ViewModels;

/// <summary>
/// The STT worker launch facts the Voice transcription runs under: the bundled interpreter,
/// the worker script, and its working directory. Computed once at the composition root from
/// the application folder and passed explicitly through constructors.
/// </summary>
internal sealed record VoiceSttLaunch(string AppRoot)
{
    public string PythonExecutable => Path.Combine(AppRoot, "runtime", "stt", "python.exe");

    public string WorkerScript => Path.Combine(AppRoot, "workers", "stt", "worker.py");

    public string WorkingDirectory => AppRoot;
}
