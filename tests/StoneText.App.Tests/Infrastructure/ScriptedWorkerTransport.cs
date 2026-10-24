using System.Collections.Concurrent;
using System.Text;
using StoneText.App.WorkerClient;

namespace StoneText.App.Tests.Infrastructure;

/// <summary>
/// An in-process worker transport: no process is ever spawned. The test scripts stdout and
/// stderr lines, exit behavior, and spawn or assignment failures up front, then inspects every
/// line the client wrote to stdin. Timing comes from small scripted delays only, never from
/// sleeps in the test body.
/// </summary>
internal sealed class ScriptedWorkerTransport : IWorkerTransport
{
    /// <summary>When set, StartSuspended fails as a refused spawn carrying this message.</summary>
    public string? SpawnError { get; set; }

    /// <summary>When set, the job assignment fails with this message after the child exists.</summary>
    public string? AssignmentError { get; set; }

    public int ProcessId { get; set; } = 4242;

    /// <summary>Runs inside StartSuspended before the client sees the child: the place to enqueue
    /// stdout lines, script stdin reactions, and schedule exits.</summary>
    public Action<ScriptedWorkerChild>? OnStart;

    public ScriptedWorkerChild? Child { get; private set; }

    /// <summary>Set when the client terminated the job (deadline, mismatch, cancel fallback).</summary>
    public bool JobTerminated { get; private set; }

    /// <summary>Every stdin line the client wrote across the run, in write order.</summary>
    public List<string> WrittenLines => Child?.WrittenLines ?? [];

    public IWorkerChild StartSuspended(WorkerLaunch launch)
    {
        if (SpawnError is not null)
            throw new InvalidOperationException(SpawnError);
        Child = new ScriptedWorkerChild(ProcessId);
        OnStart?.Invoke(Child);
        return Child;
    }

    public void AssignToJob(IntPtr processHandle)
    {
        if (AssignmentError is not null)
            throw new InvalidOperationException(AssignmentError);
    }

    public void TerminateJob()
    {
        JobTerminated = true;
        Child?.Kill();
    }
}

/// <summary>The scripted stand-in for one started worker process.</summary>
internal sealed class ScriptedWorkerChild(int processId) : IWorkerChild
{
    private readonly ManualResetEventSlim _exited = new();
    private int _exitCode;

    public int ProcessId { get; } = processId;

    public IntPtr ProcessHandle => IntPtr.Zero;

    /// <summary>Runs for every stdin line the client writes; script stdin-reactive behavior here
    /// (answer the cancel line, echo a protocol mismatch, exit on request).</summary>
    public Action<string>? OnStdinLine;

    public ScriptedPipe Stdout { get; } = new();

    public ScriptedPipe Stderr { get; } = new();

    Stream IWorkerChild.Stdout => Stdout;

    Stream IWorkerChild.Stderr => Stderr;

    public ScriptedSuspension Suspension { get; } = new();

    public List<string> WrittenLines { get; } = [];

    public bool HasExited => _exited.IsSet;

    IWorkerSuspension IWorkerChild.Suspension => Suspension;

    public void WriteStdinLine(string line)
    {
        WrittenLines.Add(line);
        OnStdinLine?.Invoke(line);
    }

    /// <summary>Exits now with the given code; both pipes close, so the client sees EOF.</summary>
    public void Exit(int code)
    {
        _exitCode = code;
        _exited.Set();
        Stdout.CloseSource();
        Stderr.CloseSource();
    }

    /// <summary>Exits with the given code after the delay, on its own thread.</summary>
    public void ExitAfter(int milliseconds, int code) =>
        new Thread(() =>
        {
            Thread.Sleep(milliseconds);
            Exit(code);
        })
        { IsBackground = true }.Start();

    public bool WaitForExit(int milliseconds) =>
        milliseconds == 0 ? _exited.IsSet : _exited.Wait(milliseconds);

    public int ExitCode => _exitCode;

    public void Kill()
    {
        // A killed process cannot have exited cleanly; close the pipes so pending reads see EOF.
        _exitCode = -1;
        _exited.Set();
        Stdout.CloseSource();
        Stderr.CloseSource();
    }

    public void Dispose()
    {
        Stdout.CloseSource();
        Stderr.CloseSource();
    }
}

internal sealed class ScriptedSuspension : IWorkerSuspension
{
    public bool Resumed { get; private set; }

    public bool Released { get; private set; }

    public void Resume() => Resumed = true;

    public void Dispose() => Released = true;
}

/// <summary>
/// A stdout or stderr source: scripted lines become stream bytes in enqueue order, and closing
/// the source ends the stream as EOF, the way a dead worker's pipe would.
/// </summary>
internal sealed class ScriptedPipe : Stream
{
    private readonly BlockingCollection<string> _lines = new();
    private byte[] _pending = [];
    private int _pendingOffset;

    /// <summary>Set once a scripted line has been consumed off the pipe; scripts use it to hand
    /// work to the client's drain thread deterministically.</summary>
    public bool Drained { get; private set; }

    public void Enqueue(string line) => _lines.Add(line);

    /// <summary>Enqueues the line after the delay, on its own thread (late cancel answers).</summary>
    public void EnqueueAfter(string line, int milliseconds) =>
        new Thread(() =>
        {
            Thread.Sleep(milliseconds);
            Enqueue(line);
        })
        { IsBackground = true }.Start();

    public void CloseSource()
    {
        if (!_lines.IsAddingCompleted)
            _lines.CompleteAdding();
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_pendingOffset >= _pending.Length)
        {
            if (!_lines.TryTake(out string? line, Timeout.Infinite))
                return 0;
            Drained = true;
            _pending = Encoding.UTF8.GetBytes(line + "\n");
            _pendingOffset = 0;
        }
        int taken = Math.Min(count, _pending.Length - _pendingOffset);
        Buffer.BlockCopy(_pending, _pendingOffset, buffer, offset, taken);
        _pendingOffset += taken;
        return taken;
    }

    public override void Flush() { }

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}
