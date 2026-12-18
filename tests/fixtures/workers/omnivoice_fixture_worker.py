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
import queue
import sys
import threading
import wave

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from protocol import ProtocolError, ProtocolStream, parse_request, redirect_stdout_to_stderr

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
    entry = (
        json.dumps(
            {
                "event": event,
                "pid": os.getpid(),
                "text": request.get("text"),
                "instruct": request.get("instruct"),
                "ref_audio": request.get("ref_audio"),
                "ref_text": request.get("ref_text"),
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


def cancel_correlation_id(line):
    try:
        request = parse_request(line, ("cancel",))
    except ProtocolError:
        return None
    return request["id"]


def main(stream):
    requests = queue.Queue()
    state_lock = threading.Lock()
    active = {"id": None, "event": None}
    pending_cancels = set()
    queued_ids = set()

    def read_stdin():
        for line in sys.stdin:
            stripped = line.strip()
            if not stripped:
                continue
            cancel_id = cancel_correlation_id(stripped)
            if cancel_id is not None:
                with state_lock:
                    if active["id"] == cancel_id:
                        event = active["event"]
                        if event is not None:
                            event.set()
                    elif cancel_id in queued_ids or active["id"] is None:
                        pending_cancels.add(cancel_id)
                continue
            request_id = None
            try:
                request_id = parse_request(stripped, OPS)["id"]
            except ProtocolError:
                request_id = None
            if request_id is not None:
                with state_lock:
                    queued_ids.add(request_id)
            requests.put(stripped)
        requests.put(None)

    threading.Thread(target=read_stdin, daemon=True).start()
    while True:
        line = requests.get()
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
        with state_lock:
            queued_ids.discard(correlation_id)
            active["id"] = correlation_id
            active["event"] = cancel_event
            if correlation_id in pending_cancels:
                pending_cancels.discard(correlation_id)
                cancel_event.set()
        try:
            synthesize(stream, request, cancel_event)
        finally:
            with state_lock:
                active["id"] = None
                active["event"] = None
                pending_cancels.discard(correlation_id)
                queued_ids.discard(correlation_id)


if __name__ == "__main__":
    stream = ProtocolStream()
    stream.send("started", "")
    redirect_stdout_to_stderr()
    code = main(stream)
    sys.stdout.flush()
    sys.stderr.flush()
    os._exit(code)
