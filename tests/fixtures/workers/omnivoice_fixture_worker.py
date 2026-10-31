"""Controlled fixture worker for the OmniVoice provider-seam tests.

Serves the shared JSON-lines protocol as a resident worker: one process answers every
``synthesize`` request until stdin reaches EOF. Each success writes a real 24 kHz mono 16-bit
PCM WAV of 2,400 sample frames (0.1 seconds) to the request's destination and answers ``done``
with the byte count, the duration, and a zero VRAM figure.

Failure injection is one failure per distinct text: when ``OMNIVOICE_FIXTURE_FAIL_MARKER`` is
set, the first request whose text contains it answers ``error`` with the synthesis category and
writes nothing; every later request for that text succeeds in the same process. The optional log
at ``OMNIVOICE_FIXTURE_LOG`` records one JSON line per request, failure, and completion, which
lets a test prove which process served a chunk and that a retry reused it.
"""

import json
import os
import sys
import wave

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from protocol import ProtocolError, ProtocolStream, parse_request, redirect_stdout_to_stderr

OPS = ("synthesize",)

SAMPLE_RATE = 24000

SAMPLES = 2400

FAIL_MARKER_ENV = "OMNIVOICE_FIXTURE_FAIL_MARKER"

LOG_ENV = "OMNIVOICE_FIXTURE_LOG"

_failed_texts = set()


def log(event, request):
    path = os.environ.get(LOG_ENV)
    if not path:
        return
    with open(path, "a", encoding="utf-8") as handle:
        handle.write(
            json.dumps(
                {
                    "event": event,
                    "pid": os.getpid(),
                    "text": request.get("text"),
                    "voice": request.get("voice"),
                    "instruct": request.get("instruct"),
                    "hf_home": os.environ.get("HF_HOME"),
                    "hf_hub_offline": os.environ.get("HF_HUB_OFFLINE"),
                    "transformers_offline": os.environ.get("TRANSFORMERS_OFFLINE"),
                    "temp": os.environ.get("TEMP"),
                },
                ensure_ascii=False,
            )
            + "\n"
        )


def write_wav(dest):
    """Writes a complete PCM WAV: mono, 16-bit, 24 kHz, 0.1 seconds of silence."""
    os.makedirs(os.path.dirname(dest) or ".", exist_ok=True)
    with wave.open(dest, "wb") as output:
        output.setnchannels(1)
        output.setsampwidth(2)
        output.setframerate(SAMPLE_RATE)
        output.writeframes(b"\x00\x00" * SAMPLES)


def synthesize(stream, request):
    correlation_id = request["id"]
    log("request", request)
    marker = os.environ.get(FAIL_MARKER_ENV, "")
    text = request["text"]
    if marker and marker in text and text not in _failed_texts:
        _failed_texts.add(text)
        log("failed", request)
        stream.send(
            "error",
            correlation_id,
            category="synthesis",
            message="fixture failure once for this text",
        )
        return
    try:
        write_wav(request["dest"])
    except OSError as error:
        stream.send("error", correlation_id, category="local_output", message=str(error))
        return
    log("done", request)
    stream.send(
        "done",
        correlation_id,
        audio_bytes=SAMPLES * 2,
        duration_seconds=SAMPLES / SAMPLE_RATE,
        peak_vram_gib=0.0,
    )


def main(stream):
    while True:
        line = sys.stdin.readline()
        if not line:
            return 0
        try:
            request = parse_request(line, OPS)
        except ProtocolError as error:
            # A protocol fault is not a per-chunk failure: answer once, then stop so the
            # application can start a fresh session.
            print("protocol error: %s" % error, file=sys.stderr)
            stream.send("error", "", message=str(error))
            return 2
        synthesize(stream, request)


if __name__ == "__main__":
    stream = ProtocolStream()
    stream.send("started", "")
    redirect_stdout_to_stderr()
    code = main(stream)
    sys.stdout.flush()
    sys.stderr.flush()
    os._exit(code)
