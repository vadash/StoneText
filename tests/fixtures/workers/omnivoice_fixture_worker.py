"""Controlled fixture worker for the OmniVoice provider-seam tests.

Serves the shared JSON-lines protocol as a resident worker: one process answers every
``synthesize`` request until stdin reaches EOF. Each success writes a real 24 kHz mono 16-bit
PCM WAV of 2,400 sample frames (0.1 seconds) to the request's destination and answers ``done``
with the byte count, the duration, and a zero VRAM figure.

Failure injection is one failure per distinct text: when ``OMNIVOICE_FIXTURE_FAIL_MARKER`` is
set, the first request whose text contains it answers ``error`` with the synthesis category and
writes nothing; every later request for that text succeeds in the same process. The optional log
at ``OMNIVOICE_FIXTURE_LOG`` records one JSON line per request, failure, and completion, which
lets a test prove which process served a chunk and that a retry reused it. When
``OMNIVOICE_FIXTURE_DELAY_MS`` is set, every request is held that many milliseconds after it is
logged and before it answers, so two requests sent together stay in flight together.
"""

import json
import msvcrt
import os
import sys
import threading
import wave

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from protocol import ProtocolError, ProtocolStream, RequestRouter, parse_request, redirect_stdout_to_stderr

OPS = ("synthesize",)

SAMPLE_RATE = 24000

SAMPLES = 2400

FAIL_MARKER_ENV = "OMNIVOICE_FIXTURE_FAIL_MARKER"

LOG_ENV = "OMNIVOICE_FIXTURE_LOG"

DELAY_ENV = "OMNIVOICE_FIXTURE_DELAY_MS"

DELAY_SECONDS = int(os.environ.get(DELAY_ENV) or "0") / 1000.0

_failed_texts = set()


def log(event, request):
    path = os.environ.get(LOG_ENV)
    if not path:
        return
    anchor_path = request.get("anchor_path")
    entry = (
        json.dumps(
            {
                "event": event,
                "pid": os.getpid(),
                "voice": request.get("voice"),
                "text": request.get("text"),
                "instruct": request.get("instruct"),
                "ref_audio": request.get("ref_audio"),
                "ref_text": request.get("ref_text"),
                "anchor_path": anchor_path,
                "seed": request.get("seed"),
                "language": request.get("language"),
                "anchor_existed": os.path.exists(anchor_path) if anchor_path else None,
                "hf_home": os.environ.get("HF_HOME"),
                "hf_hub_offline": os.environ.get("HF_HUB_OFFLINE"),
                "transformers_offline": os.environ.get("TRANSFORMERS_OFFLINE"),
                "omnivoice_revision": os.environ.get("STONETEXT_OMNIVOICE_REVISION"),
                "temp": os.environ.get("TEMP"),
            },
            ensure_ascii=False,
        )
        + "\n"
    )
    # Two resident workers log at the same moment, and append mode is not atomic on Windows:
    # the writes would overwrite each other. One locked byte makes each line whole.
    with open(path, "a+b") as handle:
        handle.seek(0)
        msvcrt.locking(handle.fileno(), msvcrt.LK_LOCK, 1)
        try:
            handle.write(entry.encode("utf-8"))
            handle.flush()
        finally:
            handle.seek(0)
            msvcrt.locking(handle.fileno(), msvcrt.LK_UNLCK, 1)


def ensure_anchor(request):
    """Writes a placeholder anchor atomically when the request names one that does not exist."""
    anchor_path = request.get("anchor_path")
    if not anchor_path or os.path.exists(anchor_path):
        return
    os.makedirs(os.path.dirname(anchor_path) or ".", exist_ok=True)
    part_path = "%s.part.%d.%d" % (anchor_path, os.getpid(), threading.get_ident())
    with open(part_path, "wb") as handle:
        handle.write(b"fixture-voice-clone-prompt\n")
        handle.flush()
        os.fsync(handle.fileno())
    os.replace(part_path, anchor_path)


def write_wav(dest):
    """Writes a complete PCM WAV: mono, 16-bit, 24 kHz, 0.1 seconds of silence."""
    os.makedirs(os.path.dirname(dest) or ".", exist_ok=True)
    with wave.open(dest, "wb") as output:
        output.setnchannels(1)
        output.setsampwidth(2)
        output.setframerate(SAMPLE_RATE)
        output.writeframes(b"\x00\x00" * SAMPLES)


def synthesize(stream, request, cancel_event):
    correlation_id = request["id"]
    log("request", request)
    if DELAY_SECONDS > 0 and cancel_event.wait(DELAY_SECONDS):
        log("cancelled", request)
        stream.send("cancelled", correlation_id)
        return
    if cancel_event.is_set():
        log("cancelled", request)
        stream.send("cancelled", correlation_id)
        return
    ensure_anchor(request)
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
    router = RequestRouter(OPS, lambda cancel_event: cancel_event.set())
    router.start()
    while True:
        line = router.requests.get()
        if line is None:
            return 0
        try:
            request = parse_request(line, OPS)
        except ProtocolError as error:
            # A protocol fault is not a per-chunk failure: answer once, then stop so the
            # application can start a fresh session.
            print("protocol error: %s" % error, file=sys.stderr)
            stream.send("error", "", message=str(error))
            return 2
        correlation_id = request["id"]
        cancel_event = threading.Event()
        if router.activate(correlation_id, cancel_event):
            cancel_event.set()
        try:
            synthesize(stream, request, cancel_event)
        finally:
            router.finish(correlation_id)


if __name__ == "__main__":
    stream = ProtocolStream()
    stream.send("started", "")
    redirect_stdout_to_stderr()
    code = main(stream)
    sys.stdout.flush()
    sys.stderr.flush()
    os._exit(code)
