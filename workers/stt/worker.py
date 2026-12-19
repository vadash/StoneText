"""StoneText isolated speech-to-text worker.

Serves two ops over the shared JSON-lines protocol. ``transcribe`` names one merged audio file
and the batch size, and answers one ``done`` event carrying ordered words
``{text, start, end, speaker}``, or one ``error`` event with a named category.
``transcribe_only`` names one audio file and answers with the transcript text, the measured
duration, and the device, running faster-whisper alone with no diarization; the worker stays
resident across those requests and caches the loaded model in-process.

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

# The ops this worker serves.
OPS = ("transcribe", "transcribe_only")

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


# Words farther than this from every turn stay unassigned instead of taking a distant speaker.
MAX_NEAREST_TURN_GAP_SECONDS = 0.5


class _TurnIndex:
    """Answers overlap and nearest-gap queries over sorted turns without scanning every turn."""

    def __init__(self, turns):
        self.turns = turns
        count = len(turns)
        starts = []
        max_ends = []
        max_indices = []
        max_end = None
        max_index = 0
        frontier_indices = []
        frontier_sums = []
        max_size = 1
        while max_size < count:
            max_size <<= 1
        max_tree = [float("-inf")] * (2 * max_size)
        for index, turn in enumerate(turns):
            start = turn["start"]
            end = turn["end"]
            starts.append(start)
            max_tree[max_size + index] = end
            # Strict > keeps the earliest turn when two turns share the maximum end.
            if max_end is None or end > max_end:
                max_end = end
                max_index = index
                frontier_indices.append(index)
                frontier_sums.append(start + end)
            max_ends.append(max_end)
            max_indices.append(max_index)
        for node in range(max_size - 1, 0, -1):
            left = max_tree[node * 2]
            right = max_tree[node * 2 + 1]
            max_tree[node] = left if left >= right else right
        self.starts = starts
        self.max_ends = max_ends
        self.max_indices = max_indices
        self._max_size = max_size
        self._max_tree = max_tree
        # Frontier turns have strictly increasing ends. Every non-frontier turn begins at or
        # after an earlier frontier turn with an end at or after its own, so an earlier
        # frontier turn has no greater gap and wins any tie.
        self._frontier_indices = frontier_indices
        self._frontier_sums = frontier_sums
        self._build_duration_roots(turns)
        self._build_overlap_intervals(turns)

    def _build_overlap_intervals(self, turns):
        # A sweep over turn boundaries: between consecutive event times the active speaker
        # set is constant, so a span with two or more active speakers is an overlap region.
        events = {}
        for turn in turns:
            if turn["end"] <= turn["start"]:
                continue
            events.setdefault(turn["start"], []).append((turn["speaker"], 1))
            events.setdefault(turn["end"], []).append((turn["speaker"], -1))
        starts = []
        ends = []
        active = {}
        previous = None
        for moment in sorted(events):
            if previous is not None and moment > previous and len(active) >= 2:
                if ends and ends[-1] == previous:
                    ends[-1] = moment
                else:
                    starts.append(previous)
                    ends.append(moment)
            for speaker, delta in events[moment]:
                count = active.get(speaker, 0) + delta
                if count > 0:
                    active[speaker] = count
                else:
                    active.pop(speaker, None)
            previous = moment
        self.overlap_starts = starts
        self.overlap_ends = ends

    def is_overlap(self, word_start, word_end):
        """Returns whether the word intersects a span two or more distinct speakers cover."""
        if word_end <= word_start or not self.overlap_starts:
            return False
        index = bisect.bisect_right(self.overlap_starts, word_start)
        for candidate in (index - 1, index):
            if 0 <= candidate < len(self.overlap_starts) and min(
                word_end, self.overlap_ends[candidate]
            ) > max(word_start, self.overlap_starts[candidate]):
                return True
        return False

    def _build_duration_roots(self, turns):
        # Each version holds turns ending before one threshold, so a word can query the
        # greatest turn duration inside its span without scanning those turns.
        count = len(turns)
        order = sorted(range(count), key=lambda index: turns[index]["end"])
        sorted_ends = [turns[index]["end"] for index in order]
        size = 1
        while size < count:
            size <<= 1
        left_nodes = [0]
        right_nodes = [0]
        best_values = [float("-inf")]
        best_indices = [count]

        def update(previous, low, high, position, value, index):
            node = len(best_values)
            left_nodes.append(left_nodes[previous])
            right_nodes.append(right_nodes[previous])
            best_values.append(best_values[previous])
            best_indices.append(best_indices[previous])
            if high - low == 1:
                best_values[node] = value
                best_indices[node] = index
            else:
                middle = (low + high) // 2
                if position < middle:
                    left_nodes[node] = update(
                        left_nodes[previous], low, middle, position, value, index
                    )
                else:
                    right_nodes[node] = update(
                        right_nodes[previous], middle, high, position, value, index
                    )
                left = left_nodes[node]
                right = right_nodes[node]
                left_value = best_values[left]
                right_value = best_values[right]
                if left_value > right_value or (
                    left_value == right_value and best_indices[left] <= best_indices[right]
                ):
                    best_values[node] = left_value
                    best_indices[node] = best_indices[left]
                else:
                    best_values[node] = right_value
                    best_indices[node] = best_indices[right]
            return node

        roots = [0]
        root = 0
        for index in order:
            turn = turns[index]
            root = update(
                root, 0, size, index, turn["end"] - turn["start"], index
            )
            roots.append(root)
        self._duration_size = size
        self._duration_ends = sorted_ends
        self._duration_roots = roots
        self._duration_left = left_nodes
        self._duration_right = right_nodes
        self._duration_values = best_values
        self._duration_indices = best_indices

    def _duration_query(self, root, query_low, query_high):
        left_nodes = self._duration_left
        right_nodes = self._duration_right
        best_values = self._duration_values
        best_indices = self._duration_indices

        def query(node, low, high):
            if node == 0 or high <= query_low or query_high <= low:
                return float("-inf"), len(self.turns)
            if query_low <= low and high <= query_high:
                return best_values[node], best_indices[node]
            middle = (low + high) // 2
            if query_high <= middle:
                return query(left_nodes[node], low, middle)
            if query_low >= middle:
                return query(right_nodes[node], middle, high)
            left_value, left_index = query(left_nodes[node], low, middle)
            right_value, right_index = query(right_nodes[node], middle, high)
            if left_value > right_value or (
                left_value == right_value and left_index <= right_index
            ):
                return left_value, left_index
            return right_value, right_index

        if root == 0:
            return float("-inf"), len(self.turns)
        return query(root, 0, self._duration_size)

    def _first_turn_ending_at_least(self, query_low, query_high, threshold):
        tree = self._max_tree
        max_size = self._max_size
        count = len(self.turns)

        def search(node, low, high):
            if high <= query_low or query_high <= low or tree[node] < threshold:
                return -1
            if node >= max_size:
                index = node - max_size
                return index if index < count else -1
            middle = (low + high) // 2
            result = search(node * 2, low, middle)
            if result != -1:
                return result
            return search(node * 2 + 1, middle, high)

        return search(1, 0, max_size)

    def _overlapping_turn(self, word_start, word_end):
        if word_end <= word_start or not self.turns:
            return None
        starts = self.starts
        prefix_limit = bisect.bisect_right(starts, word_start)
        best_index = -1
        best_overlap = 0.0
        if prefix_limit:
            max_end = self.max_ends[prefix_limit - 1]
            if max_end >= word_end:
                # A turn starting at or before the word and ending at or after it achieves
                # the full word length, the greatest possible overlap.
                index = bisect.bisect_left(
                    self.max_ends, word_end, 0, prefix_limit
                )
                return self.turns[index]
            if max_end > word_start:
                best_index = self.max_indices[prefix_limit - 1]
                best_overlap = max_end - word_start
        middle_limit = bisect.bisect_left(starts, word_end)
        if prefix_limit < middle_limit:
            index = self._first_turn_ending_at_least(
                prefix_limit, middle_limit, word_end
            )
            if index != -1:
                overlap = word_end - starts[index]
                if overlap > best_overlap or (
                    overlap == best_overlap
                    and (best_index == -1 or index < best_index)
                ):
                    best_index = index
                    best_overlap = overlap
            active = bisect.bisect_left(self._duration_ends, word_end)
            value, index = self._duration_query(
                self._duration_roots[active], prefix_limit, middle_limit
            )
            if value > 0.0 and (
                value > best_overlap
                or (
                    value == best_overlap
                    and (best_index == -1 or index < best_index)
                )
            ):
                best_index = index
                best_overlap = value
        return self.turns[best_index] if best_index != -1 else None

    def _nearest_turn(self, word_start, word_end):
        prefix_limit = bisect.bisect_right(self.starts, word_end)
        if prefix_limit and self.max_ends[prefix_limit - 1] >= word_start:
            index = bisect.bisect_left(
                self.max_ends, word_start, 0, prefix_limit
            )
            return self.turns[index]
        sums = self._frontier_sums
        if not sums:
            raise IndexError("list index out of range")
        position = bisect.bisect_left(sums, word_start + word_end)
        best_index = -1
        best_gap = None
        for candidate in (position - 1, position):
            if 0 <= candidate < len(sums):
                turn_index = self._frontier_indices[candidate]
                turn = self.turns[turn_index]
                gap = max(
                    0.0,
                    turn["start"] - word_end,
                    word_start - turn["end"],
                )
                if (
                    best_gap is None
                    or gap < best_gap
                    or (gap == best_gap and turn_index < best_index)
                ):
                    best_gap = gap
                    best_index = turn_index
        return self.turns[best_index]

    def speaker_for(self, word):
        turn = self._overlapping_turn(word["start"], word["end"])
        if turn is None:
            turn = self._nearest_turn(word["start"], word["end"])
        low = min(word["start"], word["end"])
        high = max(word["start"], word["end"])
        gap = max(0.0, turn["start"] - high, low - turn["end"])
        if gap > MAX_NEAREST_TURN_GAP_SECONDS + 1e-9:
            return ""
        return turn["speaker"]


def speaker_for_word(word, turns):
    """Returns the speaker of the turn the word overlaps most, else of the nearest turn within the gap cap, else empty."""
    return _TurnIndex(turns).speaker_for(word)


def merge_words(words, turns):
    """Returns the words with their speaker and whether they intersect multi-speaker overlap."""
    if not turns:
        raise TranscriptionFailure("transcription_failed", "diarization returned no speaker turns")
    index = _TurnIndex(turns)
    merged = []
    for word in words:
        if not isinstance(word.get("text"), str):
            raise TranscriptionFailure("transcription_failed", "a word carries no text")
        merged.append(
            dict(
                word,
                speaker=index.speaker_for(word),
                overlap=index.is_overlap(word["start"], word["end"]),
            )
        )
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


# The transcribe-only model cache: one loaded engine per model name, reused across requests for
# the life of this resident worker process. Diarization never enters this path.
_TRANSCRIBE_ONLY_CACHE = {}


def cached_transcribe_engine(model_name):
    """Returns the cached (model, device) for the model, loading it on first use."""
    if model_name not in _TRANSCRIBE_ONLY_CACHE:
        _TRANSCRIBE_ONLY_CACHE[model_name] = load_engine(model_name)
    return _TRANSCRIBE_ONLY_CACHE[model_name]


def transcribe_only_file(path, batch_size):
    """Transcribes one file with faster-whisper alone; returns (text, duration, device, words).

    A CUDA run that fails after the model loaded evicts the cache and retries once on CPU, the
    same single silent degradation the diarized pipeline makes. Silence yields an empty
    transcript with its measured duration instead of a failure, because the caller judges the
    words, not the engine.
    """
    duration = read_audio_duration(path)
    model, device = cached_transcribe_engine(DEFAULT_MODEL)
    try:
        raw_words = transcribe_on(model, path, batch_size)
    except TranscriptionFailure:
        raise
    except Exception as error:
        if device == CPU_DEVICE:
            raise TranscriptionFailure("transcription_failed", str(error)) from None
        print("stt: CUDA transcription failed, retrying on CPU: %s" % error, file=sys.stderr)
        _TRANSCRIBE_ONLY_CACHE.pop(DEFAULT_MODEL, None)
        release_device_memory()
        model, device = load_cpu_engine(DEFAULT_MODEL)
        _TRANSCRIBE_ONLY_CACHE[DEFAULT_MODEL] = (model, device)
        try:
            raw_words = transcribe_on(model, path, batch_size)
        except Exception as cpu_error:
            raise TranscriptionFailure(
                "transcription_failed", "%s (CPU fallback: %s)" % (error, cpu_error)
            ) from None
    try:
        words = order_words(raw_words)
    except TranscriptionFailure:
        words = []
    text = " ".join(word["text"] for word in words)
    return text, duration, device, words


def transcribe_only_request(protocol_stream, request):
    audio = request.get("audio")
    if not isinstance(audio, str) or not audio:
        raise TranscriptionFailure("invalid_request", "transcribe_only needs an audio file path")
    batch_size = read_batch_size(request)
    text, duration, device, words = transcribe_only_file(audio, batch_size)
    protocol_stream.send(
        "done",
        request["id"],
        transcript=text,
        duration_seconds=duration,
        device=device,
        words=words,
    )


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
        op = request.get("op")
        try:
            if op == "transcribe_only":
                transcribe_only_request(protocol_stream, request)
            else:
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
        # The diarized op is one-shot and exits after its answer; transcribe_only keeps the
        # session (and its cached model) alive until the client closes stdin.
        if op != "transcribe_only":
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
