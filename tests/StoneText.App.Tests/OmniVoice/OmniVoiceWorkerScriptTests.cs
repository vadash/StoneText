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
[Trait("Tier", "Integration")]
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

    [Fact]
    public void Custom_voice_prompts_are_cached_normalized_and_invalidated_by_mtime_and_ref_text()
    {
        RunDriver("omnivoice-custom-prompts", CustomPromptCacheDriver);
    }

    [Fact]
    public void Designed_voice_anchors_are_created_saved_reused_and_loaded_across_restarts()
    {
        RunDriver("omnivoice-design-anchors", DesignAnchorDriver);
    }

    [Fact]
    public void Render_scales_peaks_without_clipping_and_handles_empty_audio()
    {
        RunDriver("omnivoice-peak-scaling", PeakScalingDriver);
    }

    [Fact]
    public void Invalid_request_fields_reject_bad_anchor_seed_and_language()
    {
        RunDriver("omnivoice-field-validation", FieldValidationDriver);
    }

    [Fact]
    public void Synthesize_threads_anchor_seed_and_language_into_generation()
    {
        RunDriver("omnivoice-synth-threading", SynthThreadingDriver);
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
            size = 0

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

            def abs(self, samples):
                return samples

            def max(self, samples):
                return 0.0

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
        omnivoice.VoiceClonePrompt = object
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

        ref_path = os.path.join(root, "ref.wav")
        with open(ref_path, "wb") as handle:
            handle.write(b"RIFFfake")

        class FakeTensor:
            size = 0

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

            def abs(self, samples):
                return samples

            def max(self, samples):
                return 0.0

        class FakePrompt:
            def __init__(self, ref_text):
                self.ref_text = ref_text
                self.ref_rms = 0.03

        class FakeModel:
            def __init__(self):
                self.texts = []
                self.ref_texts = []

            def create_voice_clone_prompt(self, ref_audio, ref_text, preprocess_prompt):
                assert "\n" not in ref_text and "\r" not in ref_text, repr(ref_text)
                self.ref_texts.append(ref_text)
                return FakePrompt(ref_text)

            def generate(self, **kwargs):
                text = kwargs["text"]
                assert "\n" not in text and "\r" not in text, repr(text)
                self.texts.append(text)
                return object()

        state = worker.Runtime(None, FakeNumpy(), FakeModel())
        worker.render(state, "Strength: 14\nAgility: 12", instruct="calm narration")
        assert state.model.texts[-1] == "Strength: 14. Agility: 12", state.model.texts
        worker.render(state, "Hello.\nWorld", instruct="calm narration")
        assert state.model.texts[-1] == "Hello. World", state.model.texts
        worker.render(state, "Strength: 14 \r\n  Agility: 12", instruct="calm narration")
        assert state.model.texts[-1] == "Strength: 14. Agility: 12", state.model.texts
        worker.render(state, "He said \"Stop!\"\nNext", instruct="calm narration")
        assert state.model.texts[-1] == "He said \"Stop!\" Next", state.model.texts
        worker.render(state, "One\n\nTwo", ref_audio=ref_path, ref_text="Ref line\nRef next")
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
        omnivoice.VoiceClonePrompt = object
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

    private const string CustomPromptCacheDriver = """
        import importlib.util
        import os

        root = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("omnivoice_worker", os.path.join(root, "worker.py"))
        worker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(worker)

        wav_path = os.path.join(root, "ref.wav")
        with open(wav_path, "wb") as handle:
            handle.write(b"RIFFfake")

        class FakeArray:
            def __init__(self, values):
                self.values = list(values)

            @property
            def size(self):
                return len(self.values)

            def reshape(self, *args):
                return self

            def __mul__(self, factor):
                return FakeArray([value * factor for value in self.values])

            def astype(self, dtype):
                return self

            def tobytes(self):
                return bytes(2 * self.size)

        class FakeNumpy:
            float32 = "float32"
            int16 = "int16"

            def asarray(self, audio, dtype=None):
                return FakeArray(audio)

            def abs(self, samples):
                return FakeArray([abs(value) for value in samples.values])

            def max(self, samples):
                return max(samples.values)

        class FakePrompt:
            def __init__(self, ref_text):
                self.ref_text = ref_text
                self.ref_rms = 0.03

        class FakeModel:
            def __init__(self):
                self.creates = []
                self.generates = []
                self.prompt = FakePrompt("")

            def create_voice_clone_prompt(self, **kwargs):
                self.creates.append(kwargs)
                self.prompt = FakePrompt(kwargs["ref_text"])
                return self.prompt

            def generate(self, **kwargs):
                self.generates.append(kwargs)
                return [0.1]

        class FakeCuda:
            def __init__(self):
                self.available = False
                self.seeds = []

            def is_available(self):
                return self.available

            def manual_seed_all(self, seed):
                self.seeds.append(seed)

        class FakeTorch:
            def __init__(self):
                self.seeds = []
                self.cuda = FakeCuda()

            def manual_seed(self, seed):
                self.seeds.append(seed)

        torch = FakeTorch()
        model = FakeModel()
        state = worker.Runtime(torch, FakeNumpy(), model)

        worker.render(state, "Hello", ref_audio=wav_path, ref_text="Ref line\nNext")
        assert len(model.creates) == 1, model.creates
        assert model.creates[0] == {
            "ref_audio": wav_path,
            "ref_text": "Ref line. Next",
            "preprocess_prompt": True,
        }, model.creates[0]
        prompt = model.prompt
        assert prompt.ref_rms == 0.1, prompt.ref_rms
        assert len(model.generates) == 1
        generate = model.generates[0]
        assert generate["text"] == "Hello", generate
        assert generate["voice_clone_prompt"] is prompt, generate
        assert generate["language"] == "en", generate
        assert generate["pad_duration"] == 0.02, generate
        assert generate["fade_duration"] == 0.015, generate
        assert "ref_audio" not in generate and "ref_text" not in generate, generate

        worker.render(state, "Hello again", ref_audio=wav_path, ref_text="Ref line\nNext")
        assert len(model.creates) == 1, "a repeated reference must hit the cache"
        assert len(model.generates) == 2
        assert model.generates[1]["voice_clone_prompt"] is prompt, "the cache must reuse the prompt object"

        worker.render(state, "Normalized", ref_audio=wav_path, ref_text="Ref line. Next")
        assert len(model.creates) == 1, "normalized ref_text must share the key"

        stat = os.stat(wav_path)
        os.utime(wav_path, ns=(stat.st_atime_ns, stat.st_mtime_ns + 1_000_000_000))
        worker.render(state, "Hello", ref_audio=wav_path, ref_text="Ref line. Next")
        assert len(model.creates) == 2, "an mtime change must rebuild the prompt"
        assert model.prompt is not prompt

        worker.render(state, "Hello", ref_audio=wav_path, ref_text="Different ref")
        assert len(model.creates) == 3, "a ref_text change must rebuild the prompt"

        lru_state = worker.Runtime(torch, FakeNumpy(), FakeModel())
        for index in range(65):
            worker.render(lru_state, "Line", ref_audio=wav_path, ref_text="Ref %d" % index)
        assert len(lru_state.prompt_cache) == 64, len(lru_state.prompt_cache)
        creates_before = len(lru_state.model.creates)
        worker.render(lru_state, "Line", ref_audio=wav_path, ref_text="Ref 64")
        assert len(lru_state.model.creates) == creates_before, "the newest entry must stay cached"
        worker.render(lru_state, "Line", ref_audio=wav_path, ref_text="Ref 0")
        assert len(lru_state.model.creates) == creates_before + 1, "the oldest entry must be evicted"

        torch.cuda.available = True
        worker.render(state, "Seeded", ref_audio=wav_path, ref_text="Ref line. Next", seed=5)
        assert torch.seeds[-1] == 5, torch.seeds
        assert torch.cuda.seeds[-1] == 5, torch.cuda.seeds
        print("ok")
        """;

    private const string DesignAnchorDriver = """
        import importlib.util
        import json
        import os

        root = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("omnivoice_worker", os.path.join(root, "worker.py"))
        worker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(worker)

        anchor_path = os.path.join(root, "work", "anchors", "stone-elowen.pt")
        anchors_dir = os.path.dirname(anchor_path)

        class FakeArray:
            def __init__(self, values):
                self.values = list(values)

            @property
            def size(self):
                return len(self.values)

            def reshape(self, *args):
                return self

            def __mul__(self, factor):
                return FakeArray([value * factor for value in self.values])

            def astype(self, dtype):
                return self

            def tobytes(self):
                return bytes(2 * self.size)

        class FakeNumpy:
            float32 = "float32"
            int16 = "int16"

            def asarray(self, audio, dtype=None):
                return FakeArray(audio)

            def abs(self, samples):
                return FakeArray([abs(value) for value in samples.values])

            def max(self, samples):
                return max(samples.values)

        class FakePrompt:
            load_calls = []

            def __init__(self, ref_text, ref_rms):
                self.ref_text = ref_text
                self.ref_rms = ref_rms

            def save(self, path):
                with open(path, "w", encoding="utf-8") as handle:
                    json.dump({"ref_text": self.ref_text, "ref_rms": self.ref_rms}, handle)

            @classmethod
            def load(cls, path, map_location="cpu"):
                cls.load_calls.append((path, map_location))
                with open(path, "r", encoding="utf-8") as handle:
                    data = json.load(handle)
                return cls(data["ref_text"], ref_rms=0.02)

        events = []

        class FakeCuda:
            def is_available(self):
                return True

            def manual_seed_all(self, seed):
                events.append(("cuda_seed_all", seed))

        class FakeTorch:
            cuda = FakeCuda()

            def manual_seed(self, seed):
                events.append(("manual_seed", seed))

        class FakeModel:
            def __init__(self, record_events):
                self.creates = []
                self.generates = []
                self.anchor_input = None
                self.created_prompt = None
                self.record_events = record_events

            def create_voice_clone_prompt(self, **kwargs):
                self.creates.append(kwargs)
                samples, rate = kwargs["ref_audio"]
                self.anchor_input = (list(samples.values), rate)
                self.created_prompt = FakePrompt(kwargs["ref_text"], ref_rms=0.03)
                return self.created_prompt

            def generate(self, **kwargs):
                self.generates.append(kwargs)
                if self.record_events:
                    events.append(("generate", kwargs["text"]))
                if kwargs["text"] == worker.ANCHOR_TEXT:
                    return [0.2, -0.2]
                return [0.1]

        torch = FakeTorch()
        model = FakeModel(True)
        state = worker.Runtime(torch, FakeNumpy(), model, prompt_class=FakePrompt)

        worker.render(
            state,
            "Target line",
            instruct="calm narration\nsoftly",
            anchor_path=anchor_path,
            seed=7,
            language="de",
        )
        assert os.path.exists(anchor_path), "the anchor prompt must persist to disk"
        assert not [name for name in os.listdir(anchors_dir) if ".part" in name], os.listdir(anchors_dir)
        assert len(model.generates) == 2, model.generates
        anchor_call, target_call = model.generates
        assert anchor_call["text"] == worker.ANCHOR_TEXT, anchor_call
        assert anchor_call["instruct"] == "calm narration. softly", anchor_call
        assert anchor_call["language"] == "de", anchor_call
        assert anchor_call["pad_duration"] == 0.02 and anchor_call["fade_duration"] == 0.015, anchor_call
        assert "voice_clone_prompt" not in anchor_call, anchor_call
        assert target_call["text"] == "Target line", target_call
        assert target_call["voice_clone_prompt"] is model.created_prompt, target_call
        assert target_call["language"] == "de", target_call
        assert target_call["pad_duration"] == 0.02 and target_call["fade_duration"] == 0.015, target_call
        assert "instruct" not in target_call, target_call
        assert len(model.creates) == 1, model.creates
        create = model.creates[0]
        assert create["ref_text"] == worker.ANCHOR_TEXT and create["preprocess_prompt"] is True, create
        assert model.anchor_input == ([0.2, -0.2], 24000), model.anchor_input
        assert model.created_prompt.ref_rms == 0.1, model.created_prompt.ref_rms
        with open(anchor_path, "r", encoding="utf-8") as handle:
            saved = json.load(handle)
        assert saved["ref_rms"] == 0.1, saved
        expected_events = [
            ("manual_seed", 7),
            ("cuda_seed_all", 7),
            ("generate", worker.ANCHOR_TEXT),
            ("manual_seed", 7),
            ("cuda_seed_all", 7),
            ("generate", "Target line"),
        ]
        assert events == expected_events, events

        events_before = len(events)
        working_prompt = model.created_prompt
        worker.render(
            state,
            "Second line",
            instruct="calm narration\nsoftly",
            anchor_path=anchor_path,
            seed=7,
            language="de",
        )
        assert len(model.generates) == 3, model.generates
        assert model.generates[2]["text"] == "Second line", model.generates[2]
        assert model.generates[2]["voice_clone_prompt"] is working_prompt, model.generates[2]
        assert len(model.creates) == 1, "the memory cache must skip the anchor text"
        assert len(FakePrompt.load_calls) == 0, FakePrompt.load_calls
        assert events[events_before:] == [
            ("manual_seed", 7),
            ("cuda_seed_all", 7),
            ("generate", "Second line"),
        ], events[events_before:]

        fresh_model = FakeModel(False)
        fresh_state = worker.Runtime(torch, FakeNumpy(), fresh_model, prompt_class=FakePrompt)
        worker.render(fresh_state, "Resumed line", instruct="calm narration", anchor_path=anchor_path)
        assert FakePrompt.load_calls == [(anchor_path, "cpu")], FakePrompt.load_calls
        assert len(fresh_model.creates) == 0, fresh_model.creates
        assert len(fresh_model.generates) == 1, fresh_model.generates
        resumed = fresh_model.generates[0]
        assert resumed["text"] == "Resumed line", resumed
        assert resumed["language"] == "en", resumed
        assert resumed["voice_clone_prompt"].ref_rms == 0.1, resumed["voice_clone_prompt"].ref_rms
        assert resumed["voice_clone_prompt"].ref_text == worker.ANCHOR_TEXT, resumed
        assert "instruct" not in resumed, resumed
        worker.render(fresh_state, "Resumed again", instruct="calm narration", anchor_path=anchor_path)
        assert len(FakePrompt.load_calls) == 1, "the second call must hit the memory cache"
        print("ok")
        """;

    private const string PeakScalingDriver = """
        import importlib.util
        import os
        import struct
        import sys

        root = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("omnivoice_worker", os.path.join(root, "worker.py"))
        worker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(worker)

        class FakeArray:
            def __init__(self, values):
                self.values = list(values)

            @property
            def size(self):
                return len(self.values)

            def reshape(self, *args):
                return self

            def __mul__(self, factor):
                return FakeArray([value * factor for value in self.values])

            def astype(self, dtype):
                return FakeArray([int(value) for value in self.values])

            def tobytes(self):
                return struct.pack("<%dh" % len(self.values), *[int(value) for value in self.values])

        class FakeNumpy:
            float32 = "float32"
            int16 = "int16"

            def asarray(self, audio, dtype=None):
                return FakeArray(audio)

            def abs(self, samples):
                return FakeArray([abs(value) for value in samples.values])

            def max(self, samples):
                return max(samples.values)

        class FakeModel:
            def __init__(self, audio):
                self.audio = audio
                self.generates = []

            def generate(self, **kwargs):
                self.generates.append(kwargs)
                return self.audio

        def render(audio):
            model = FakeModel(audio)
            state = worker.Runtime(None, FakeNumpy(), model)
            pcm = worker.render(state, "Hi", instruct="calm")
            return pcm, model

        def decode(pcm):
            return list(struct.unpack("<%dh" % (len(pcm) // 2), pcm))

        pcm, model = render([0.5, 2.0, -1.0])
        values = decode(pcm)
        assert len(values) == 3, values
        assert abs(values[0] - 8027) <= 1, values
        assert abs(values[1] - 32111) <= 1, values
        assert abs(values[2] + 16055) <= 1, values
        assert values[1] < 32767, "the peak must scale below full scale, not clip"
        assert abs(values[0] / values[1] - 0.25) < 0.001, values
        assert abs(values[2] / values[1] + 0.5) < 0.001, values

        pcm, _ = render([0.2, -0.4])
        values = decode(pcm)
        assert abs(values[0] - 6553) <= 1, values
        assert abs(values[1] + 13106) <= 1, values

        pcm, _ = render([])
        assert pcm == b"", pcm
        print("ok")
        """;

    private const string FieldValidationDriver = """
        import importlib.util
        import os

        root = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("omnivoice_worker", os.path.join(root, "worker.py"))
        worker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(worker)

        dest = os.path.abspath(os.path.join(root, "out.wav"))
        anchor = os.path.abspath(os.path.join(root, "anchor.pt"))
        ref = os.path.abspath(os.path.join(root, "ref.wav"))
        designed = {"id": "1", "text": "Hi", "dest": dest, "instruct": "calm"}

        assert worker.invalid_request_field(designed) is None
        assert worker.invalid_request_field({**designed, "seed": 0}) is None
        assert worker.invalid_request_field({**designed, "language": "en"}) is None
        assert worker.invalid_request_field({**designed, "language": None}) is None
        assert worker.invalid_request_field({**designed, "anchor_path": anchor}) is None

        for field, value in (
            ("seed", True),
            ("seed", -1),
            ("seed", "12"),
            ("seed", 1.5),
            ("language", ""),
            ("language", "   "),
            ("language", 123),
            ("anchor_path", "relative.pt"),
            ("anchor_path", ""),
        ):
            invalid = worker.invalid_request_field({**designed, field: value})
            assert invalid is not None, (field, value)

        custom = {"id": "2", "text": "Hi", "dest": dest, "ref_audio": ref, "ref_text": "Ref"}
        assert worker.invalid_request_field(custom) is None
        paired = worker.invalid_request_field({**custom, "anchor_path": anchor})
        assert paired is not None, "anchor_path paired with ref_audio must fail validation"
        print("ok")
        """;

    private const string SynthThreadingDriver = """
        import importlib.util
        import json
        import os

        root = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("omnivoice_worker", os.path.join(root, "worker.py"))
        worker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(worker)

        ref_path = os.path.join(root, "ref.wav")
        with open(ref_path, "wb") as handle:
            handle.write(b"RIFFfake")
        anchor_path = os.path.join(root, "anchors", "stone-elowen.pt")

        class FakeArray:
            def __init__(self, values):
                self.values = list(values)

            @property
            def size(self):
                return len(self.values)

            def reshape(self, *args):
                return self

            def __mul__(self, factor):
                return FakeArray([value * factor for value in self.values])

            def astype(self, dtype):
                return self

            def tobytes(self):
                return bytes(2 * self.size)

        class FakeNumpy:
            float32 = "float32"
            int16 = "int16"

            def asarray(self, audio, dtype=None):
                return FakeArray(audio)

            def abs(self, samples):
                return FakeArray([abs(value) for value in samples.values])

            def max(self, samples):
                return max(samples.values)

        class FakePrompt:
            def __init__(self, ref_text):
                self.ref_text = ref_text
                self.ref_rms = 0.03

            def save(self, path):
                with open(path, "w", encoding="utf-8") as handle:
                    json.dump({"ref_text": self.ref_text}, handle)

            @classmethod
            def load(cls, path, map_location="cpu"):
                with open(path, "r", encoding="utf-8") as handle:
                    return cls(json.load(handle)["ref_text"])

        class FakeModel:
            def __init__(self):
                self.generates = []
                self.prompt = None

            def create_voice_clone_prompt(self, **kwargs):
                self.prompt = FakePrompt(kwargs["ref_text"])
                return self.prompt

            def generate(self, **kwargs):
                self.generates.append(kwargs)
                return [0.1]

        class FakeCuda:
            def is_available(self):
                return True

            def manual_seed_all(self, seed):
                pass

        class FakeTorch:
            cuda = FakeCuda()

            def manual_seed(self, seed):
                pass

        class FakeStream:
            def __init__(self):
                self.events = []

            def send(self, event, correlation_id, **fields):
                self.events.append((event, correlation_id, fields))

        model = FakeModel()
        state = worker.Runtime(FakeTorch(), FakeNumpy(), model, prompt_class=FakePrompt)
        worker.runtime = lambda: state
        stream = FakeStream()
        dest = os.path.join(root, "out", "chunk.wav")
        os.makedirs(os.path.dirname(dest), exist_ok=True)

        designed = {
            "protocol": 1,
            "id": "chunk-1",
            "op": "synthesize",
            "voice": "stone-elowen",
            "text": "Designed line",
            "instruct": "calm narration",
            "anchor_path": anchor_path,
            "seed": 9,
            "language": "fr",
            "dest": dest,
        }
        worker.synthesize(stream, designed)
        assert stream.events[-1][0] == "done", stream.events
        assert model.generates[-1]["text"] == "Designed line", model.generates[-1]
        assert model.generates[-1]["language"] == "fr", model.generates[-1]
        assert model.generates[-1]["voice_clone_prompt"] is model.prompt, model.generates[-1]

        custom = {
            "protocol": 1,
            "id": "chunk-2",
            "op": "synthesize",
            "voice": "custom-voice",
            "text": "Custom line",
            "ref_audio": ref_path,
            "ref_text": "Ref line",
            "seed": 4,
            "language": "de",
            "dest": dest,
        }
        worker.synthesize(stream, custom)
        assert stream.events[-1][0] == "done", stream.events
        assert model.generates[-1]["text"] == "Custom line", model.generates[-1]
        assert model.generates[-1]["language"] == "de", model.generates[-1]
        assert model.generates[-1]["voice_clone_prompt"].ref_text == "Ref line", model.generates[-1]
        print("ok")
        """;
}
