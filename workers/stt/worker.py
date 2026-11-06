"""StoneText isolated speech-to-text worker.

Serves one op, ``transcribe``, over the shared JSON-lines protocol v1: one request line names
one chapter audio file, and the worker answers one ``done`` event carrying ordered words
{text, start, end} with punctuation, or one ``error`` event with a named category.

CPU-side by construction: the engine loads with device cpu and int8 compute, so the CUDA
synthesis worker keeps its GPU context while this worker runs. No CUDA path is imported.
Heavy engine imports happen after the ``started`` handshake, so the handshake stays timely.
Machines without the engine or weights still behave: they answer a named error event.
"""

import json
import os
import sys
import wave

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from protocol import ProtocolError, ProtocolStream, parse_request, redirect_stdout_to_stderr

# The one op this worker serves.
OPS = ("transcribe",)

# The default engine and the zero-VRAM fallback, both CPU-only; their weights ship as pinned
# snapshots in the bundle's models/huggingface cache.
DEFAULT_MODEL = "distil-small.en"
FALLBACK_MODEL = "tiny"

FIXTURE_NAME = "fixture.wav"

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
    """Returns the duration of a WAV chapter file, or raises TranscriptionFailure."""
    if not isinstance(path, str) or not path:
        raise TranscriptionFailure("invalid_request", "transcribe needs an audio file path")
    if not os.path.exists(path):
        raise TranscriptionFailure("audio_unreadable", "audio file not found: %s" % path)
    try:
        with wave.open(path, "rb") as audio:
            frames = audio.getnframes()
            framerate = audio.getframerate()
            if framerate <= 0 or frames <= 0:
                raise TranscriptionFailure(
                    "audio_unreadable", "audio file carries no decodable frames: %s" % path
                )
            return frames / framerate
    except (wave.Error, EOFError, OSError) as error:
        raise TranscriptionFailure(
            "audio_unreadable", "audio file is not decodable: %s (%s)" % (path, error)
        ) from None


def load_engine(model_name):
    """Imports faster-whisper lazily and builds a CPU-only model, or raises a named failure."""
    try:
        from faster_whisper import WhisperModel
    except ImportError as error:
        raise TranscriptionFailure(
            "engine_unavailable", "faster-whisper is not installed: %s" % error
        ) from None
    try:
        # CPU-only with int8 compute: this worker never touches the CUDA synthesis context.
        return WhisperModel(model_name, device="cpu", compute_type="int8")
    except Exception as error:
        raise TranscriptionFailure("engine_unavailable", "cannot load model %s: %s" % (model_name, error)) from None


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


def transcribe_file(model_name, path):
    """Transcribes one chapter file through a CPU-only engine into ordered word dicts."""
    read_audio_duration(path)
    model = load_engine(model_name)
    try:
        segments, _info = model.transcribe(path, word_timestamps=True)
        raw_words = []
        for segment in segments:
            raw_words.extend(getattr(segment, "words", None) or [])
    except TranscriptionFailure:
        raise
    except Exception as error:
        raise TranscriptionFailure("transcription_failed", str(error)) from None
    return order_words(raw_words)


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
            words = transcribe_file(model_name, audio)
        except TranscriptionFailure as failure:
            if failure.category == "audio_unreadable" or model_name == FALLBACK_MODEL:
                protocol_stream.send(
                    "error", correlation_id, category=failure.category, message=failure.reason
                )
                return
            continue
        protocol_stream.send("done", correlation_id, words=words)
        return


def self_check():
    """Transcribes the vendored fixture and asserts ordered punctuated words plus the malformed path."""
    fixture = os.path.join(os.path.dirname(os.path.abspath(__file__)), FIXTURE_NAME)
    duration = read_audio_duration(fixture)
    if duration <= 0:
        raise AssertionError("fixture carries no audio")
    try:
        words = transcribe_file(DEFAULT_MODEL, fixture)
    except TranscriptionFailure as failure:
        if failure.category != "engine_unavailable":
            raise
        print("stt worker self-check skipped: %s" % failure.reason)
        return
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
    print("stt worker self-check ok: %d words, %.2fs fixture" % (len(words), duration))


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
