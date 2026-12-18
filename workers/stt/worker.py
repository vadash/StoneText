"""StoneText isolated speech-to-text worker.

Serves one op, ``transcribe``, over the shared JSON-lines protocol: one request line names one
merged audio file and the batch size, and the worker answers one ``done`` event carrying ordered
words ``{text, start, end, speaker}``, or one ``error`` event with a named category.

The engine is staged so the two models never hold the device together: faster-whisper
large-v3-turbo transcribes the file with word timestamps and is unloaded, then pyannote
speaker-diarization-3.1 diarizes it, then the CPU merges every word onto the turn it overlaps
most. English is forced because the helper serves English audiobooks only. Speaker count is
auto-detected; no hint reaches the diarizer.

CUDA first: both stages run float16 on the visible CUDA device. A machine with no usable device,
or a CUDA build that cannot load, falls back to CPU int8, so the helper still works. The two
paths share the offline bundle snapshots. Heavy imports happen after the ``started`` handshake,
so the handshake stays timely. A machine without an engine or its weights answers a named error.
"""

import bisect
import contextlib
import gc
import importlib
import inspect
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from protocol import ProtocolError, ProtocolStream, parse_request, redirect_stdout_to_stderr

# The one op this worker serves.
OPS = ("transcribe",)

# The pinned transcription model: the CTranslate2 large-v3-turbo snapshot faster-whisper
# resolves from the bundle's offline cache. There is no smaller fallback; a missing snapshot is
# a named engine error.
DEFAULT_MODEL = "large-v3-turbo"

# The pinned diarization pipeline: pyannote speaker-diarization-3.1, loaded from the same offline
# cache. The speaker count is never passed, so it is auto-detected.
DIARIZATION_MODEL = "pyannote/speaker-diarization-3.1"

# English only: the helper serves English audiobooks, so language detection never runs.
LANGUAGE = "en"

DEFAULT_BATCH_SIZE = 4
MIN_BATCH_SIZE = 1
MAX_BATCH_SIZE = 8

# The device policy: CUDA float16 is the intended path, and CPU int8 is the fallback for a
# machine without a usable device or a CUDA runtime that cannot load.
CUDA_DEVICE = "cuda"
CUDA_COMPUTE_TYPE = "float16"
CPU_DEVICE = "cpu"
CPU_COMPUTE_TYPE = "int8"

FIXTURE_NAME = "fixture.wav"

# The same fixture as an AAC/MP4 container: the duration pre-check must accept every container
# PyAV decodes, not RIFF only.
CONTAINER_FIXTURE_NAME = "fixture.m4a"

# The offline model resolution must exist before faster_whisper is imported anywhere. HF_HOME
# is assigned, not defaulted: the build harness and any developer shell carry an HF_HOME of
# their own, and an inherited value would point the worker away from the bundle's pinned
# snapshots (BookNLP's analysis runtime assigns it the same way). HF_HUB_OFFLINE turns a
# missing snapshot into a named failure instead of a network fetch.
os.environ["HF_HOME"] = os.path.join(
    # workers/stt/worker.py: three dirnames up to the bundle root, then the pinned cache.
    os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))),
    "models", "huggingface",
)
# HF_HUB_CACHE outranks HF_HOME, and a parent shell (the build harness) may carry one; pin it
# to the same cache or an inherited value silently points the worker off the bundle.
os.environ["HF_HUB_CACHE"] = os.path.join(os.environ["HF_HOME"], "hub")
# PYANNOTE_CACHE is read once at pyannote import and passed as hf_hub_download's cache_dir,
# bypassing HF_HOME entirely: without this pin the diarizer resolves against the user's own
# cache (~/.cache/torch/pyannote) and the staged snapshot is never found, even offline.
os.environ["PYANNOTE_CACHE"] = os.environ["HF_HUB_CACHE"]
os.environ["HF_HUB_OFFLINE"] = "1"
os.environ["TRANSFORMERS_OFFLINE"] = "1"


class TranscriptionFailure(Exception):
    """A transcription-domain failure carried to the client as a categorized error event."""

    def __init__(self, category, reason):
        super().__init__(reason)
        self.category = category
        self.reason = reason


def read_audio_duration(path):
    """Returns the duration of a decodable audio file, or raises TranscriptionFailure."""
    if not isinstance(path, str) or not path:
        raise TranscriptionFailure("invalid_request", "transcribe needs an audio file path")
    if not os.path.exists(path):
        raise TranscriptionFailure("audio_unreadable", "audio file not found: %s" % path)
    try:
        import av
    except ImportError:
        raise TranscriptionFailure(
            "engine_unavailable", "the audio decoder 'av' is not installed"
        ) from None
    try:
        # PyAV is the same decoder faster-whisper uses, so every container it can decode
        # (WAV, MP3, M4A/AAC) passes this pre-check; the wave module accepted RIFF only.
        with av.open(path) as container:
            if not container.streams.audio:
                raise TranscriptionFailure(
                    "audio_unreadable", "audio file carries no audio stream: %s" % path
                )
            if container.duration is not None:
                duration = container.duration / av.time_base
            else:
                stream = container.streams.audio[0]
                duration = (
                    float(stream.duration * stream.time_base)
                    if stream.duration is not None and stream.time_base is not None
                    else 0.0
                )
                if duration <= 0:
                    for frame in container.decode(stream):
                        if frame.time is not None:
                            duration = max(duration, frame.time)
            if duration <= 0:
                raise TranscriptionFailure(
                    "audio_unreadable", "audio file carries no decodable frames: %s" % path
                )
            return duration
    except TranscriptionFailure:
        raise
    except Exception as error:
        raise TranscriptionFailure(
            "audio_unreadable", "audio file is not decodable: %s (%s)" % (path, error)
        ) from None


def read_batch_size(request):
    """Returns the request's batch size, or raises a named invalid-request failure."""
    value = request.get("batch_size", DEFAULT_BATCH_SIZE)
    # bool is an int subclass, so it must be excluded explicitly.
    if isinstance(value, bool) or not isinstance(value, int):
        raise TranscriptionFailure(
            "invalid_request",
            "batch_size must be an integer between %d and %d" % (MIN_BATCH_SIZE, MAX_BATCH_SIZE),
        )
    if value < MIN_BATCH_SIZE or value > MAX_BATCH_SIZE:
        raise TranscriptionFailure(
            "invalid_request",
            "batch_size must be an integer between %d and %d" % (MIN_BATCH_SIZE, MAX_BATCH_SIZE),
        )
    return value


def available_cuda_devices():
    """Returns the visible CUDA device count; an absent or broken runtime is zero."""
    try:
        import ctranslate2

        return int(ctranslate2.get_cuda_device_count())
    except Exception:
        return 0


def release_device_memory():
    """Collects waiters and asks torch to drop its CUDA cache; a missing torch is fine."""
    gc.collect()
    try:
        import torch

        if torch.cuda.is_available():
            torch.cuda.empty_cache()
    except Exception:
        pass


def faster_whisper_class():
    """Imports faster-whisper lazily, or raises the named engine failure."""
    try:
        from faster_whisper import WhisperModel
    except ImportError as error:
        raise TranscriptionFailure(
            "engine_unavailable", "faster-whisper is not installed: %s" % error
        ) from None
    return WhisperModel


def load_cpu_engine(model_name):
    """Builds the CPU int8 engine, or raises the named engine failure."""
    try:
        return faster_whisper_class()(model_name, device=CPU_DEVICE, compute_type=CPU_COMPUTE_TYPE)
    except TranscriptionFailure:
        raise
    except Exception as error:
        raise TranscriptionFailure("engine_unavailable", "cannot load model %s: %s" % (model_name, error)) from None


def load_engine(model_name):
    """Builds the engine this machine runs and returns (model, device).

    CUDA float16 is the intended path. A CUDA build that cannot load degrades to CPU int8 with
    one stderr line, so a missing runtime library leaves the helper working instead of failing.
    """
    if available_cuda_devices() > 0:
        try:
            model = faster_whisper_class()(model_name, device=CUDA_DEVICE, compute_type=CUDA_COMPUTE_TYPE)
            return model, CUDA_DEVICE
        except TranscriptionFailure:
            raise
        except Exception as error:
            print("stt: CUDA engine unavailable, falling back to CPU: %s" % error, file=sys.stderr)
    return load_cpu_engine(model_name), CPU_DEVICE


def resolve_lazy_shell_files():
    """Gives speechbrain's lazy redirect shells a file so stack walks terminate.

    speechbrain gates optional dependencies behind lazy shells without a __file__.
    pytorch_lightning's checkpoint wrapper walks the stack on every load, and the
    stack walk's module lookup re-enters the lazy importer forever. Pointing each
    shell at its target's file (or its target name when the optional dependency is
    absent) ends the lookup; nothing else reads these attributes.
    """
    try:
        from speechbrain.utils.importutils import LazyModule
    except ImportError:
        return
    for module in list(sys.modules.values()):
        if not isinstance(module, LazyModule) or "__file__" in module.__dict__:
            continue
        target = getattr(module, "target", None)
        resolved = target
        if target is not None:
            try:
                package = getattr(module, "package", None)
                name = target if package is None else package + "." + target
                resolved = getattr(importlib.import_module(name), "__file__", None) or target
            except Exception:
                pass
        try:
            module.__file__ = resolved
        except Exception:
            pass


@contextlib.contextmanager
def trusted_snapshot_load():
    """Yields with torch.load defaulting to full unpickling for the staged snapshots.

    torch>=2.6 defaults torch.load to weights_only=True, which rejects the pinned
    pyannote checkpoints' pickled metadata. The snapshots are the build's own staged
    bytes, so the diarization load runs with the historical default inside this block
    only; the default is restored on exit. weights_only is keyword-only on torch.load,
    so defaulting the missing-or-None keyword covers every caller.
    """
    import torch

    real_load = torch.load

    def trusted_load(*args, **kwargs):
        if kwargs.get("weights_only") is None:
            kwargs["weights_only"] = False
        return real_load(*args, **kwargs)

    torch.load = trusted_load
    try:
        yield
    finally:
        torch.load = real_load


def diarization_pipeline():
    """Builds the diarization pipeline from the offline cache, or raises the named engine failure."""
    try:
        from pyannote.audio import Pipeline
    except ImportError as error:
        raise TranscriptionFailure(
            "engine_unavailable", "pyannote.audio is not installed: %s" % error
        ) from None
    resolve_lazy_shell_files()
    try:
        with trusted_snapshot_load():
            pipeline = Pipeline.from_pretrained(DIARIZATION_MODEL)
    except Exception as error:
        raise TranscriptionFailure(
            "engine_unavailable",
            "cannot load diarization model %s: %s" % (DIARIZATION_MODEL, error),
        ) from None
    if pipeline is None:
        raise TranscriptionFailure(
            "engine_unavailable",
            "cannot load diarization model %s: the pipeline is unavailable" % DIARIZATION_MODEL,
        )
    return pipeline


def load_diarization_engine(device):
    """Moves the diarization pipeline onto the engine's device and returns (pipeline, device)."""
    pipeline = diarization_pipeline()
    if device == CUDA_DEVICE:
        try:
            import torch

            pipeline.to(torch.device(CUDA_DEVICE))
            return pipeline, CUDA_DEVICE
        except Exception as error:
            print("stt: CUDA diarization unavailable, falling back to CPU: %s" % error, file=sys.stderr)
    try:
        import torch

        pipeline.to(torch.device(CPU_DEVICE))
    except Exception as error:
        raise TranscriptionFailure(
            "engine_unavailable", "cannot move diarization model to the CPU: %s" % error
        ) from None
    return pipeline, CPU_DEVICE


def transcribe_on(model, path, batch_size):
    """Runs the batched engine over the file and returns its raw word objects."""
    try:
        from faster_whisper import BatchedInferencePipeline
    except ImportError:
        # An older faster-whisper has no batched pipeline; the plain engine still transcribes
        # and the batch-size setting simply does not apply.
        segments, _info = model.transcribe(path, language=LANGUAGE, word_timestamps=True)
    else:
        segments, _info = BatchedInferencePipeline(model).transcribe(
            path,
            language=LANGUAGE,
            batch_size=batch_size,
            word_timestamps=True,
        )
    raw_words = []
    for segment in segments:
        raw_words.extend(getattr(segment, "words", None) or [])
    return raw_words


def order_words(raw_words):
    """Returns ordered word dicts with text, start, and end, or raises a named failure."""
    words = []
    for word in raw_words:
        text = getattr(word, "word", None)
        start = getattr(word, "start", None)
        end = getattr(word, "end", None)
        if not isinstance(text, str) or not text.strip():
            continue
        if not isinstance(start, (int, float)) or not isinstance(end, (int, float)):
            continue
        if start < 0 or end < start:
            continue
        words.append({"text": text.strip(), "start": float(start), "end": float(end)})
    words.sort(key=lambda word: (word["start"], word["end"]))
    if not words:
        raise TranscriptionFailure("transcription_failed", "engine returned no usable words")
    return words


def transcribe_file(model_name, path, batch_size):
    """Transcribes one file and returns (ordered word dicts, device that ran it).

    A CUDA run that fails after the model loaded is retried once on CPU: a broken runtime
    library or an exhausted card must not lose the chapter, and the retry is the only silent
    degradation. The model is unloaded before the return so the diarizer loads alone.
    """
    read_audio_duration(path)
    model, device = load_engine(model_name)
    try:
        try:
            raw_words = transcribe_on(model, path, batch_size)
        except TranscriptionFailure:
            raise
        except Exception as error:
            if device == CPU_DEVICE:
                raise TranscriptionFailure("transcription_failed", str(error)) from None
            print("stt: CUDA transcription failed, retrying on CPU: %s" % error, file=sys.stderr)
            model = None
            release_device_memory()
            model, device = load_cpu_engine(model_name), CPU_DEVICE
            try:
                raw_words = transcribe_on(model, path, batch_size)
            except Exception as cpu_error:
                raise TranscriptionFailure(
                    "transcription_failed", "%s (CPU fallback: %s)" % (error, cpu_error)
                ) from None
    finally:
        model = None
        release_device_memory()
    return order_words(raw_words), device


def diarize_on(pipeline, path, batch_size):
    """Runs the diarization pipeline, passing the batch size when its callable accepts one."""
    kwargs = {}
    try:
        if "batch_size" in inspect.signature(pipeline.__call__).parameters:
            kwargs["batch_size"] = batch_size
    except (TypeError, ValueError):
        pass
    return pipeline(path, **kwargs)


def diarization_turns(output):
    """Returns the diarization's speaker turns, or raises a named failure."""
    # pyannote 3.1 wraps the annotation in DiarizeOutput; older releases return it directly.
    annotation = getattr(output, "speaker_diarization", output)
    if not hasattr(annotation, "itertracks"):
        raise TranscriptionFailure("transcription_failed", "diarization returned no speaker turns")
    turns = []
    for segment, _track, label in annotation.itertracks(yield_label=True):
        start = float(segment.start)
        end = float(segment.end)
        if end < start:
            continue
        turns.append({"start": start, "end": end, "speaker": str(label)})
    turns.sort(key=lambda turn: (turn["start"], turn["end"], turn["speaker"]))
    if not turns:
        raise TranscriptionFailure("transcription_failed", "diarization returned no speaker turns")
    return turns


def interval_gap(word, turn):
    """Returns the silent seconds between a word and a turn; zero when they touch or overlap."""
    return max(0.0, turn["start"] - word["end"], word["start"] - turn["end"])


class _TurnIndex:
    """Answers overlap and nearest-gap queries over sorted turns without scanning every turn."""

    def __init__(self, turns):
        self.turns = turns
        starts = []
        max_ends = []
        max_indices = []
        max_end = None
        max_index = 0
        for index, turn in enumerate(turns):
            starts.append(turn["start"])
            end = turn["end"]
            # Strict > keeps the earliest turn when two turns share the maximum end.
            if max_end is None or end > max_end:
                max_end = end
                max_index = index
            max_ends.append(max_end)
            max_indices.append(max_index)
        self.starts = starts
        self.max_ends = max_ends
        self.max_indices = max_indices

    def _overlapping_turn(self, word_start, word_end):
        if word_end <= word_start:
            return None
        limit = bisect.bisect_left(self.starts, word_end)
        first = bisect.bisect_right(self.max_ends, word_start, 0, limit)
        best = None
        best_overlap = 0.0
        for index in range(first, limit):
            turn = self.turns[index]
            overlap = min(word_end, turn["end"]) - max(word_start, turn["start"])
            if overlap > best_overlap:
                best = turn
                best_overlap = overlap
        return best

    def _nearest_turn(self, word_start, word_end):
        count = bisect.bisect_right(self.starts, word_start)
        best_index = None
        best_gap = None
        if count:
            max_end = self.max_ends[count - 1]
            if max_end >= word_start:
                best_index = bisect.bisect_left(self.max_ends, word_start, 0, count)
                best_gap = 0.0
            else:
                best_index = self.max_indices[count - 1]
                best_gap = word_start - max_end
        # In the nearest branch a turn starting inside the word must be zero-length and touch it.
        if count < len(self.turns) and self.starts[count] < word_end:
            if best_gap is None or 0.0 < best_gap:
                best_index = count
                best_gap = 0.0
        right_index = bisect.bisect_left(self.starts, word_end)
        if right_index < len(self.turns):
            right_gap = self.starts[right_index] - word_end
            if best_gap is None or right_gap < best_gap:
                best_index = right_index
                best_gap = right_gap
        if best_index is None:
            raise IndexError("list index out of range")
        return self.turns[best_index]

    def speaker_for(self, word):
        turn = self._overlapping_turn(word["start"], word["end"])
        if turn is None:
            turn = self._nearest_turn(word["start"], word["end"])
        return turn["speaker"]


def speaker_for_word(word, turns):
    """Returns the speaker of the turn the word overlaps most, else of the nearest turn."""
    return _TurnIndex(turns).speaker_for(word)


def merge_words(words, turns):
    """Returns the words with the speaker of their overlapping or nearest turn."""
    if not turns:
        raise TranscriptionFailure("transcription_failed", "diarization returned no speaker turns")
    index = _TurnIndex(turns)
    merged = []
    for word in words:
        if not isinstance(word.get("text"), str):
            raise TranscriptionFailure("transcription_failed", "a word carries no text")
        merged.append(dict(word, speaker=index.speaker_for(word)))
    return merged


def run_pipeline(path, batch_size):
    """Transcribes, unloads, diarizes, then merges on the CPU; returns (words, device)."""
    words, device = transcribe_file(DEFAULT_MODEL, path, batch_size)
    pipeline, diarize_device = load_diarization_engine(device)
    try:
        turns = diarization_turns(diarize_on(pipeline, path, batch_size))
    except TranscriptionFailure:
        raise
    except Exception as error:
        raise TranscriptionFailure("transcription_failed", "diarization failed: %s" % error) from None
    finally:
        pipeline = None
        release_device_memory()
    merged = merge_words(words, turns)
    used_device = CUDA_DEVICE if device == CUDA_DEVICE and diarize_device == CUDA_DEVICE else CPU_DEVICE
    return merged, used_device


def transcribe_request(protocol_stream, request):
    audio = request.get("audio")
    if not isinstance(audio, str) or not audio:
        raise TranscriptionFailure("invalid_request", "transcribe needs an audio file path")
    batch_size = read_batch_size(request)
    words, device = run_pipeline(audio, batch_size)
    protocol_stream.send("done", request["id"], words=words, device=device)


def self_check():
    """Runs the staged engine over the vendored fixture and asserts its done-event shape."""
    fixture_directory = os.path.dirname(os.path.abspath(__file__))
    fixture = os.path.join(fixture_directory, FIXTURE_NAME)
    duration = read_audio_duration(fixture)
    if duration <= 0:
        raise AssertionError("fixture carries no audio")
    container_fixture = os.path.join(fixture_directory, CONTAINER_FIXTURE_NAME)
    container_duration = read_audio_duration(container_fixture)
    if container_duration <= 0:
        raise AssertionError("m4a fixture carries no audio")
    try:
        words, device = run_pipeline(fixture, DEFAULT_BATCH_SIZE)
    except TranscriptionFailure as failure:
        if failure.category != "engine_unavailable":
            raise
        print("stt worker self-check skipped: %s" % failure.reason)
        return
    expected_device = CUDA_DEVICE if available_cuda_devices() > 0 else CPU_DEVICE
    if device != expected_device:
        raise AssertionError(
            "self-check transcribed on %r though %r was available" % (device, expected_device)
        )
    if not words:
        raise AssertionError("self-check transcribed no words")
    previous_end = 0.0
    punctuated = False
    for word in words:
        if not word["text"] or word["start"] < 0 or word["end"] < word["start"]:
            raise AssertionError("self-check word out of order: %r" % (word,))
        if word["start"] < previous_end:
            raise AssertionError("self-check words out of spoken order")
        if not word.get("speaker"):
            raise AssertionError("self-check word carries no speaker: %r" % (word,))
        previous_end = word["end"]
        if any(mark in word["text"] for mark in (".", ",", "?", "!")):
            punctuated = True
    if not punctuated:
        raise AssertionError("self-check words carry no punctuation")
    try:
        read_audio_duration(os.path.join(fixture_directory, "missing.wav"))
    except TranscriptionFailure as failure:
        if failure.category != "audio_unreadable":
            raise AssertionError("malformed path must be audio_unreadable")
    else:
        raise AssertionError("malformed path must fail")
    print("stt worker self-check ok: %d words on %s, %.2fs fixture" % (len(words), device, duration))


def main(protocol_stream):
    while True:
        line = sys.stdin.readline()
        if not line:
            return 0
        try:
            request = parse_request(line, OPS)
        except ProtocolError as error:
            # A protocol fault is not a per-chapter failure: answer once with no trusted id,
            # then stop serving so the application can restart the session.
            print("protocol error: %s" % error, file=sys.stderr)
            protocol_stream.send("error", "", message=str(error))
            return 2
        try:
            transcribe_request(protocol_stream, request)
        except TranscriptionFailure as failure:
            protocol_stream.send(
                "error", request["id"], category=failure.category, message=failure.reason
            )
        except Exception as error:
            # An unexpected worker bug is still a visible named error, never a traceback line.
            print("worker error: %r" % error, file=sys.stderr)
            protocol_stream.send(
                "error", request["id"], category="transcription_failed", message=str(error)
            )
        return 0


if __name__ == "__main__":
    if "--self-check" in sys.argv:
        self_check()
        sys.exit(0)
    # The protocol stream must pin the ORIGINAL stdout descriptor before the redirect: once
    # os.dup2(2, 1) has replaced fd 1 with the stderr pipe, dup(1) would pin stderr instead and
    # protocol lines would land on the wrong stream.
    stream = ProtocolStream()
    # Spawn handshake: the application waits for "started" before sending any request. Heavy
    # engine imports (faster-whisper, pyannote) happen later, inside the operation, so the
    # handshake stays timely.
    stream.send("started", "")
    redirect_stdout_to_stderr()
    # A library can leave a non-daemon thread alive on Windows, which hangs interpreter
    # finalization after the response; flush the diagnostic streams and exit hard.
    code = main(stream)
    sys.stdout.flush()
    sys.stderr.flush()
    os._exit(code)
