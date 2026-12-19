using System.Diagnostics;
using System.Text;
using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.OmniVoice;

/// <summary>
/// The production OmniVoice worker script driven by the pinned embeddable interpreter: its WAV
/// writer stages beside the destination and replaces it atomically, and its runtime passes the
/// manifest-pinned revision from the child environment to the model loader.
/// </summary>
[Collection("WorkerProcesses")]
public sealed class OmniVoiceWorkerScriptTests
{
    [Fact]
    public void Write_wav_stages_beside_the_destination_and_replaces_it_atomically()
    {
        RunDriver("omnivoice-write-wav", WriteWavDriver);
    }

    [Fact]
    public void Runtime_passes_the_manifest_pinned_revision_to_the_model_loader()
    {
        RunDriver("omnivoice-revision", RevisionDriver);
    }

    [Fact]
    public void Cooperative_cancel_trips_the_registered_pre_hook_and_keeps_the_cached_runtime()
    {
        RunDriver("omnivoice-cooperative-cancel", CooperativeCancelDriver);
    }

    [Fact]
    public void The_worker_joins_line_breaks_before_model_generate()
    {
        RunDriver("omnivoice-newlines", NewlineDriver);
    }

    private static void RunDriver(string caseName, string driver)
    {
        (string python, _) = WorkerRuntimeFixture.EnsureStaged();
        string caseDirectory = WorkPaths.NewCaseDirectory(caseName);
        StagedCopy.CopyFile(
            Path.Combine(WorkPaths.RepoRoot, "workers", "omnivoice", "worker.py"),
            Path.Combine(caseDirectory, "worker.py"));
        StagedCopy.CopyFile(
            Path.Combine(WorkPaths.RepoRoot, "workers", "shared", "protocol.py"),
            Path.Combine(caseDirectory, "protocol.py"));
        string driverPath = Path.Combine(caseDirectory, "driver.py");
        File.WriteAllText(driverPath, driver, new UTF8Encoding(false));

        var start = new ProcessStartInfo
        {
            FileName = python,
            WorkingDirectory = caseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("-B");
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add("-X");
        start.ArgumentList.Add("utf8");
        start.ArgumentList.Add(driverPath);
        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(30_000), "the worker script probe timed out");
        string stdout = output.GetAwaiter().GetResult();
        string stderr = error.GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0, $"worker script probe failed: {stdout} {stderr}");
    }

    private const string WriteWavDriver = """
        import importlib.util
        import os
        import wave

        root = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("omnivoice_worker", os.path.join(root, "worker.py"))
        worker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(worker)

        out_dir = os.path.join(root, "out")
        os.makedirs(out_dir, exist_ok=True)
        dest = os.path.join(out_dir, "chunk.wav")
        sentinel = b"previous complete file"
        with open(dest, "wb") as handle:
            handle.write(sentinel)

        real_replace = os.replace

        def fail_replace(source, target):
            raise OSError("simulated replace failure")

        worker.os.replace = fail_replace
        try:
            worker.write_wav(dest, b"\x00\x00" * 240)
        except OSError:
            pass
        else:
            raise AssertionError("write_wav must propagate a failed replace")
        worker.os.replace = real_replace
        with open(dest, "rb") as handle:
            assert handle.read() == sentinel, "a failed write replaced the previous destination"
        assert not [name for name in os.listdir(out_dir) if ".part" in name], "a failed write left a partial file"

        pcm = b"\x01\x00" * 2400
        frames, framerate = worker.write_wav(dest, pcm)
        assert (frames, framerate) == (2400, 24000), (frames, framerate)
        with wave.open(dest, "rb") as source:
            assert source.getnchannels() == 1
            assert source.getsampwidth() == 2
            assert source.getframerate() == 24000
            assert source.getnframes() == 2400
        assert not [name for name in os.listdir(out_dir) if ".part" in name], "a successful write left a partial file"
        print("ok")
        """;

    private const string CooperativeCancelDriver = """
        import importlib.util
        import json
        import os
        import sys
        import threading
        import time
        import types

        root = os.path.dirname(os.path.abspath(__file__))
        os.makedirs(os.path.join(root, "out"), exist_ok=True)
        spec = importlib.util.spec_from_file_location("omnivoice_worker", os.path.join(root, "worker.py"))
        worker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(worker)

        class FakeArray:
            def reshape(self, *args):
                return self

            def __mul__(self, factor):
                return self

            def astype(self, dtype):
                return self

            def tobytes(self):
                return b"\\x00\\x00" * 2400

        class FakeNumpy:
            float32 = "float32"
            int16 = "int16"

            def asarray(self, audio, dtype=None):
                return FakeArray()

            def clip(self, samples, low, high):
                return samples

        class FakeModel:
            def __init__(self):
                self.hooks = []
                self.generations = 0
                self.block = True
                self.entered = threading.Event()
                self.release = threading.Event()

            def register_forward_pre_hook(self, hook):
                self.hooks.append(hook)

            def generate(self, **kwargs):
                self.generations += 1
                for hook in self.hooks:
                    hook(self, ())
                self.entered.set()
                while self.block and not self.release.wait(0.05):
                    for hook in self.hooks:
                        hook(self, ())
                return object()

        models = []

        class FakeOmniVoice:
            @staticmethod
            def from_pretrained(*args, **kwargs):
                model = FakeModel()
                models.append(model)
                return model

        torch = types.ModuleType("torch")
        torch.__version__ = "2.0.0+cu128"
        torch.float16 = "float16"
        torch.cuda = types.SimpleNamespace(
            is_available=lambda: True,
            get_device_properties=lambda index: types.SimpleNamespace(total_memory=1024 * 1024 * 1024),
            get_device_name=lambda index: "Fake GPU",
            get_device_capability=lambda index: (7, 5),
            reset_peak_memory_stats=lambda: None,
            max_memory_reserved=lambda: 0,
            empty_cache=lambda: None,
        )
        torchaudio = types.ModuleType("torchaudio")
        torchaudio.__version__ = "2.0.0"
        numpy = types.ModuleType("numpy")
        numpy.float32 = "float32"
        numpy.int16 = "int16"
        numpy.asarray = FakeNumpy().asarray
        numpy.clip = FakeNumpy().clip
        omnivoice = types.ModuleType("omnivoice")
        omnivoice.OmniVoice = FakeOmniVoice
        sys.modules["torch"] = torch
        sys.modules["torchaudio"] = torchaudio
        sys.modules["numpy"] = numpy
        sys.modules["omnivoice"] = omnivoice

        runtime = worker.runtime()
        model = models[0]
        assert len(models) == 1
        assert len(model.hooks) == 1, "the forward pre-hook must be registered once on load"
        assert worker._runtime is runtime
        assert runtime.model is model

        class ControlledStdin:
            def __init__(self):
                self.lines = []
                self.closed = False
                self.condition = threading.Condition()

            def feed(self, line):
                with self.condition:
                    self.lines.append(line + "\n")
                    self.condition.notify_all()

            def close(self):
                with self.condition:
                    self.closed = True
                    self.condition.notify_all()

            def __iter__(self):
                return self

            def __next__(self):
                with self.condition:
                    while not self.lines and not self.closed:
                        self.condition.wait()
                    if self.lines:
                        return self.lines.pop(0)
                    raise StopIteration

        class CaptureStream:
            def __init__(self):
                self.events = []
                self.condition = threading.Condition()

            def send(self, event, correlation_id, **fields):
                with self.condition:
                    self.events.append((event, correlation_id, fields))
                    self.condition.notify_all()

            def wait_for(self, predicate, timeout=10):
                with self.condition:
                    return self.condition.wait_for(
                        lambda: any(predicate(entry) for entry in self.events), timeout
                    )

        worker.sys.stdin = ControlledStdin()
        stream = CaptureStream()
        results = []

        def run_main():
            results.append(worker.main(stream))

        thread = threading.Thread(target=run_main, daemon=True)
        thread.start()

        def request(correlation_id, text):
            return json.dumps(
                {
                    "protocol": 1,
                    "id": correlation_id,
                    "op": "synthesize",
                    "voice": "en-female",
                    "text": text,
                    "instruct": "calm narration",
                    "dest": os.path.abspath(os.path.join(root, "out", correlation_id + ".wav")),
                }
            )

        def cancel(correlation_id):
            return json.dumps({"protocol": 1, "id": correlation_id, "op": "cancel"})

        worker.sys.stdin.feed(request("one", "First."))
        assert model.entered.wait(5), "the first request never reached generation"
        worker.sys.stdin.feed(cancel("unrelated"))
        time.sleep(0.2)
        assert not stream.events, "an unrelated cancel id produced an outcome"
        assert not model.release.is_set()

        worker.sys.stdin.feed(cancel("one"))
        assert stream.wait_for(lambda entry: entry[:2] == ("cancelled", "one")), stream.events
        assert worker._runtime is runtime, "cancellation dropped the loaded runtime"
        assert runtime.model is model, "cancellation replaced the model object"
        assert model.generations == 1

        model.entered.clear()
        worker.sys.stdin.feed(request("two", "Second."))
        assert model.entered.wait(5), "the second request never reached generation"
        worker.sys.stdin.feed(cancel("four"))
        worker.sys.stdin.feed(request("three", "Third."))
        worker.sys.stdin.feed(cancel("three"))
        model.release.set()
        assert stream.wait_for(lambda entry: entry[:2] == ("done", "two")), stream.events
        assert stream.wait_for(lambda entry: entry[:2] == ("cancelled", "three")), stream.events
        assert worker._runtime is runtime, "the next request reloaded the runtime"
        assert runtime.model is model
        assert len(model.hooks) == 1, "the pre-hook was registered again"
        assert model.generations == 2, "a pending cancel still generated audio"
        assert os.path.exists(os.path.join(root, "out", "two.wav"))

        worker.sys.stdin.feed(request("four", "Fourth."))
        assert stream.wait_for(lambda entry: entry[:2] == ("done", "four")), stream.events
        assert model.generations == 3, "an earlier wrong-id cancel tripped a later request"

        worker.sys.stdin.close()
        thread.join(10)
        assert not thread.is_alive(), "worker main did not exit at EOF"
        assert results == [0], results
        print("ok")
        """;

    private const string NewlineDriver = """
        import importlib.util
        import os

        root = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("omnivoice_worker", os.path.join(root, "worker.py"))
        worker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(worker)

        class FakeTensor:
            def reshape(self, *args):
                return self

            def __mul__(self, factor):
                return self

            def astype(self, dtype):
                return self

            def tobytes(self):
                return bytes(8)

        class FakeNumpy:
            float32 = "float32"
            int16 = "int16"

            def asarray(self, audio, dtype=None):
                return FakeTensor()

            def clip(self, samples, low, high):
                return samples

        class FakeModel:
            def __init__(self):
                self.texts = []
                self.ref_texts = []

            def generate(self, **kwargs):
                text = kwargs["text"]
                assert "\n" not in text and "\r" not in text, repr(text)
                self.texts.append(text)
                if kwargs.get("ref_text") is not None:
                    ref_text = kwargs["ref_text"]
                    assert "\n" not in ref_text and "\r" not in ref_text, repr(ref_text)
                    self.ref_texts.append(ref_text)
                return object()

        class State:
            def __init__(self):
                self.model = FakeModel()
                self.numpy = FakeNumpy()

        state = State()
        worker.render(state, "Strength: 14\nAgility: 12", instruct="calm narration")
        assert state.model.texts[-1] == "Strength: 14. Agility: 12", state.model.texts
        worker.render(state, "Hello.\nWorld", instruct="calm narration")
        assert state.model.texts[-1] == "Hello. World", state.model.texts
        worker.render(state, "Strength: 14 \r\n  Agility: 12", instruct="calm narration")
        assert state.model.texts[-1] == "Strength: 14. Agility: 12", state.model.texts
        worker.render(state, "He said \"Stop!\"\nNext", instruct="calm narration")
        assert state.model.texts[-1] == "He said \"Stop!\" Next", state.model.texts
        worker.render(state, "One\n\nTwo", ref_audio="ref.wav", ref_text="Ref line\nRef next")
        assert state.model.texts[-1] == "One. Two", state.model.texts
        assert state.model.ref_texts[-1] == "Ref line. Ref next", state.model.ref_texts
        print("ok")
        """;

    private const string RevisionDriver = """
        import importlib.util
        import os
        import sys
        import types

        root = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("omnivoice_worker", os.path.join(root, "worker.py"))
        worker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(worker)

        calls = []

        class FakeModel:
            @staticmethod
            def from_pretrained(*args, **kwargs):
                calls.append((args, kwargs))
                return object()

        torch = types.ModuleType("torch")
        torch.__version__ = "2.0.0+cu128"
        torch.float16 = "float16"
        torch.cuda = types.SimpleNamespace(
            is_available=lambda: True,
            get_device_properties=lambda index: types.SimpleNamespace(total_memory=1024 * 1024 * 1024),
            get_device_name=lambda index: "Fake GPU",
            get_device_capability=lambda index: (7, 5),
            reset_peak_memory_stats=lambda: None,
        )
        torchaudio = types.ModuleType("torchaudio")
        torchaudio.__version__ = "2.0.0"
        numpy = types.ModuleType("numpy")
        omnivoice = types.ModuleType("omnivoice")
        omnivoice.OmniVoice = FakeModel
        sys.modules["torch"] = torch
        sys.modules["torchaudio"] = torchaudio
        sys.modules["numpy"] = numpy
        sys.modules["omnivoice"] = omnivoice

        revision = "c5fdb5ccb189668d56333f77ba2629f4cd7535f4"
        os.environ["STONETEXT_OMNIVOICE_REVISION"] = revision
        worker.runtime()
        assert len(calls) == 1
        args, kwargs = calls[0]
        assert args[0] == worker.MODEL_ID, args
        assert kwargs.get("revision") == revision, kwargs

        worker._runtime = None
        os.environ.pop("STONETEXT_OMNIVOICE_REVISION")
        worker.runtime()
        args, kwargs = calls[1]
        assert "revision" not in kwargs, kwargs
        print("ok")
        """;
}
