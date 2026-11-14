using System.Diagnostics;

namespace StoneText.App.Analysis;

/// <summary>
/// One worker-load readout: the private memory bytes and the CPU percent of one core measured
/// since the previous sample for the same process. A percent above 100 is valid because a
/// multi-threaded worker can use more than one core.
/// </summary>
internal readonly record struct WorkerLoadSample(long PrivateBytes, double CpuPercent);

/// <summary>
/// Reads a worker's private memory and CPU use on demand for the analysis header. CPU is the
/// processor-time delta over the wall-clock delta since the previous sample of the same process,
/// as a percent of one core, so a busy multi-core worker can exceed 100. The first sample for a
/// process reports 0 percent because it has no previous reading to subtract, and the cached
/// reading resets when the process id changes. The probe never throws: an exited, missing, or
/// access-denied process returns null, so the caller clears the readout without a failure path.
/// </summary>
internal sealed class WorkerLoadProbe
{
    private int _processId;
    private TimeSpan _lastCpu;
    private long _lastTimestamp;

    /// <summary>
    /// Samples one process, or returns null when it has exited or cannot be read. The caller
    /// passes a process id it already knows, so there is no process discovery or name search.
    /// </summary>
    public WorkerLoadSample? Sample(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            if (process.HasExited)
                return null;
            long privateBytes = process.PrivateMemorySize64;
            TimeSpan cpu = process.TotalProcessorTime;
            long timestamp = Stopwatch.GetTimestamp();
            double cpuPercent = 0;
            if (processId == _processId && _lastTimestamp != 0)
            {
                double wallSeconds = (timestamp - _lastTimestamp) / (double)Stopwatch.Frequency;
                if (wallSeconds > 0)
                    cpuPercent = (cpu.TotalSeconds - _lastCpu.TotalSeconds) / wallSeconds * 100;
            }
            _processId = processId;
            _lastCpu = cpu;
            _lastTimestamp = timestamp;
            return new WorkerLoadSample(privateBytes, cpuPercent);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}
