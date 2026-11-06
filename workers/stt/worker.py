"""StoneText isolated speech-to-text worker.

Serves one op, ``transcribe``, over the shared JSON-lines protocol v1: one request line names
one chapter audio file, and the worker answers one ``done`` event carrying ordered words
{text, start, end} with punctuation, or one ``error`` event with a named category.

CUDA first: the engine loads on the visible CUDA device with float16 compute, so a chapter
transcribes at GPU speed. A machine with no usable device, or a CUDA build that cannot load,
falls back to CPU int8, so the helper still works. The two paths share one pinned snapshot.
Heavy engine imports happen after the ``started`` handshake, so the handshake stays timely.
Machines without the engine or weights still behave: they answer a named error event.
"""

import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from protocol import ProtocolError, ProtocolStream, parse_request, redirect_stdout_to_stderr

# The one op this worker serves.
OPS = ("transcribe",)

# The default engine and the smaller fallback; their weights ship as pinned snapshots in the
# bundle's models/huggingface cache and both devices load the same files.
DEFAULT_MODEL = "distil-small.en"
FALLBACK_MODEL = "tiny"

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


def available_cuda_devices():
    """Returns the visible CUDA device count; an absent or broken runtime is zero."""
    try:
        import ctranslate2

        return int(ctranslate2.get_cuda_device_count())
    except Exception:
        return 0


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
    if not words:
        raise TranscriptionFailure("transcription_failed", "engine returned no usable words")
    return words


def transcribe_on(model, path):
    """Runs one engine over the file and returns its raw word objects."""
    segments, _info = model.transcribe(path, word_timestamps=True)
    raw_words = []
    for segment in segments:
        raw_words.extend(getattr(segment, "words", None) or [])
    return raw_words


def transcribe_file(model_name, path):
    """Transcribes one chapter file and returns (ordered word dicts, device that ran it).

    A CUDA run that fails after the model loaded is retried once on CPU: a broken runtime
    library or an exhausted card must not lose the chapter, and the retry is the only silent
    degradation. A second failure is the real one.
    """
    read_audio_duration(path)
    model, device = load_engine(model_name)
    try:
        raw_words = transcribe_on(model, path)
    except TranscriptionFailure:
        raise
    except Exception as error:
        if device == CPU_DEVICE:
            raise TranscriptionFailure("transcription_failed", str(error)) from None
        print("stt: CUDA transcription failed, retrying on CPU: %s" % error, file=sys.stderr)
        model, device = load_cpu_engine(model_name), CPU_DEVICE
        try:
            raw_words = transcribe_on(model, path)
        except Exception as cpu_error:
            raise TranscriptionFailure(
                "transcription_failed", "%s (CPU fallback: %s)" % (error, cpu_error)
            ) from None
    return order_words(raw_words), device


def transcribe_request(protocol_stream, request):
    correlation_id = request["id"]
    audio = request.get("audio")
    if not isinstance(audio, str) or not audio:
        protocol_stream.send(
            "error", correlation_id, category="invalid_request",
            message="transcribe needs an audio file path",
        )
        return
    for model_name in (DEFAULT_MODEL, FALLBACK_MODEL):
        try:
            words, device = transcribe_file(model_name, audio)
        except TranscriptionFailure as failure:
            if failure.category == "audio_unreadable" or model_name == FALLBACK_MODEL:
                protocol_stream.send(
                    "error", correlation_id, category=failure.category, message=failure.reason
                )
                return
            continue
        protocol_stream.send("done", correlation_id, words=words, device=device)
        return


def self_check():
    """Transcribes the vendored fixture and asserts ordered punctuated words plus the malformed path."""
    fixture = os.path.join(os.path.dirname(os.path.abspath(__file__)), FIXTURE_NAME)
    duration = read_audio_duration(fixture)
    if duration <= 0:
        raise AssertionError("fixture carries no audio")
    container_fixture = os.path.join(
        os.path.dirname(os.path.abspath(__file__)), CONTAINER_FIXTURE_NAME
    )
    container_duration = read_audio_duration(container_fixture)
    if container_duration <= 0:
        raise AssertionError("m4a fixture carries no audio")
    try:
        words, device = transcribe_file(DEFAULT_MODEL, fixture)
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
        previous_end = word["end"]
        if any(mark in word["text"] for mark in (".", ",", "?", "!")):
            punctuated = True
    if not punctuated:
        raise AssertionError("self-check words carry no punctuation")
    try:
        read_audio_duration(os.path.join(os.path.dirname(os.path.abspath(__file__)), "missing.wav"))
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
    # engine imports (faster-whisper) happen later, inside the operation, so the handshake
    # stays timely.
    stream.send("started", "")
    redirect_stdout_to_stderr()
    # A library can leave a non-daemon thread alive on Windows, which hangs interpreter
    # finalization after the response; flush the diagnostic streams and exit hard.
    code = main(stream)
    sys.stdout.flush()
    sys.stderr.flush()
    os._exit(code)
