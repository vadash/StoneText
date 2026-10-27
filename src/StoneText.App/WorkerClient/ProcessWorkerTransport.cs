using Microsoft.Win32.SafeHandles;
using StoneText.App.ProcessControl;

namespace StoneText.App.WorkerClient;

/// <summary>
/// The production transport: one real suspended worker process with redirected pipes, assigned
/// to the caller's kill-on-close job before it resumes. The launch's environment overrides merge
/// over the parent's environment, so pinned tool state reaches the worker without inheriting
/// ambient machine noise. The scheduling class is the caller's: the analysis worker keeps the
/// normal class, a TTS worker starts low.
/// </summary>
internal sealed class ProcessWorkerTransport(JobObject job, ChildLaunchAttributes attributes) : IWorkerTransport
{
    public IWorkerChild StartSuspended(WorkerLaunch launch)
    {
        // -I style isolation lives in the launch arguments; here the child only starts suspended
        // with exactly one end of each pipe, resumable only through the returned suspension.
        WinProcess.StartedChild child = WinProcess.StartSuspended(
            launch.Executable,
            launch.Arguments,
            launch.WorkingDirectory,
            WinProcess.MergedEnvironment(launch.EnvironmentOverrides),
            attributes,
            out WinProcess.ISuspendedChildResumer resume);
        return new ProcessWorkerChild(child, resume);
    }

    public void AssignToJob(IntPtr processHandle) => job.Assign(processHandle);

    public void TerminateJob() => job.Terminate();

    private sealed class ProcessWorkerChild(WinProcess.StartedChild child, WinProcess.ISuspendedChildResumer resume) :
        IWorkerChild
    {
        public int ProcessId => child.ProcessId;

        public IntPtr ProcessHandle => child.ProcessHandle;

        public IWorkerSuspension Suspension { get; } = new ProcessSuspension(resume);

        public Stream Stdout { get; } = new FileStream(
            new SafeFileHandle(child.StdoutReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false);

        public Stream Stderr { get; } = new FileStream(
            new SafeFileHandle(child.StderrReadHandle, ownsHandle: false), FileAccess.Read, 4096, isAsync: false);

        public void WriteStdinLine(string line) => child.WriteStdinLine(line);

        public bool WaitForExit(int milliseconds) => child.WaitForExit(milliseconds);

        public int ExitCode => child.ExitCode;

        public void Kill() => child.Kill();

        public void Dispose() => child.Dispose();
    }

    private sealed class ProcessSuspension(WinProcess.ISuspendedChildResumer resume) : IWorkerSuspension
    {
        public void Resume() => resume.Resume();

        public void Dispose() => resume.Dispose();
    }
}
