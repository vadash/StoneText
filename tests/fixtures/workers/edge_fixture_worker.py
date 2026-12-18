"""Controlled fixture worker for the Edge provider-seam tests.

Real worker process, stdlib only. Speaks the Edge worker JSON-lines protocol with canned
edge-tts-shaped payloads so catalog normalization, typed failure mapping, and genuine asyncio
cancellation are testable with no internet. Handshake-first like the
production worker: "started" goes out before any request is read. Every mode writes a
diagnostic line to stderr; stdout carries protocol only.

Modes:
  catalog-ok, catalog-outage, catalog-personas,
  synthesize-ok, synthesize-mp3, synthesize-slow,
  fail-provider-unavailable, fail-voice-unusable, fail-invalid-request, fail-synthesis,
  fail-local-output,
  cancel-real (a real asyncio task cancelled through the cancel op),
  mixed (catalog requests use catalog-ok; synthesize requests take the mode named in
  smoke-synth-mode.txt, default synthesize-mp3),
  resident-mp3 and resident-mixed (serve catalog and synthesize requests until EOF on one
  process; mixed takes the synthesize mode from smoke-synth-mode.txt, default synthesize-mp3).
    Resident worker reuse can be observed through the JSON-lines log named by EDGE_FIXTURE_LOG.

Synthesize control files read from this script's directory at each one-shot spawn, so the
conversion-recovery smoke can change them between runs without rewording a command line:
  smoke-synth-mode.txt     synthesize mode for the mixed mode
  smoke-synth-delay-ms.txt sleep before writing the frames (default 0, synthesize-slow 4000)
  smoke-synth-log.txt      when this file exists, each mp3-modes synthesis appends its chunk id
  smoke-catalog-log.txt    when this file exists, each served catalog request appends one line
                           naming the mode and the outcome (voice count, or the error category)
"""

import asyncio
import json
import os
import queue
import sys
import threading
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import protocol


SOURCE_REVISION = "fixture-edge-tts 1.0"

# Raw edge-tts voice-list entries, shaped exactly like edge_tts.list_voices() output. The set
# exercises every normalization rule: en-US/en-GB accents, a non-filtered English accent
# (en-AU), a non-English locale, a missing Gender, a deprecated status, and a group name
# ("Characters") that must never be read as an accent or a gender.
VOICES = [
    {
        "Name": "Microsoft Aria Online (Natural) - English (United States)",
        "ShortName": "en-US-AriaNeural",
        "Gender": "Female",
        "Locale": "en-US",
        "SuggestedCodec": "audio-24khz-48kbitrate-mono-mp3",
        "FriendlyName": "Microsoft Aria Online (Natural) - English (United States)",
        "Status": "GA",
        "VoiceTag": {"ContentCategories": ["News", "Novel"], "VoicePersonalities": ["Positive", "Confident"]},
    },
    {
        "Name": "Microsoft Ryan Online (Natural) - English (United Kingdom)",
        "ShortName": "en-GB-RyanNeural",
        "Gender": "Male",
        "Locale": "en-GB",
        "SuggestedCodec": "audio-24khz-48kbitrate-mono-mp3",
        "FriendlyName": "Microsoft Ryan Online (Natural) - English (United Kingdom)",
        "Status": "GA",
        "VoiceTag": {"ContentCategories": ["News"], "VoicePersonalities": []},
    },
    {
        "Name": "Microsoft Natasha Online (Natural) - English (Australia)",
        "ShortName": "en-AU-NatashaNeural",
        "Gender": "Female",
        "Locale": "en-AU",
        "SuggestedCodec": "audio-24khz-48kbitrate-mono-mp3",
        "FriendlyName": "Microsoft Natasha Online (Natural) - English (Australia)",
        "Status": "GA",
        "VoiceTag": {"ContentCategories": ["General"], "VoicePersonalities": []},
    },
    {
        "Name": "Microsoft Katja Online (Natural) - German (Germany)",
        "ShortName": "de-DE-KatjaNeural",
        "Gender": "Female",
        "Locale": "de-DE",
        "SuggestedCodec": "audio-24khz-48kbitrate-mono-mp3",
        "FriendlyName": "Microsoft Katja Online (Natural) - German (Germany)",
        "Status": "GA",
        "VoiceTag": {"ContentCategories": ["Characters"], "VoicePersonalities": []},
    },
    {
        "Name": "Microsoft Undefined Online (Natural) - Test (Test)",
        "ShortName": "xx-XX-NoGenderNeural",
        "Locale": "xx-XX",
        "SuggestedCodec": "audio-24khz-48kbitrate-mono-mp3",
        "FriendlyName": "Microsoft Undefined Online (Natural) - Test (Test)",
        "Status": "GA",
        "VoiceTag": {"ContentCategories": [], "VoicePersonalities": []},
    },
    {
        "Name": "Microsoft Sonia Online (Natural) - English (United Kingdom)",
        "ShortName": "en-GB-SoniaNeural",
        "Gender": "Female",
        "Locale": "en-GB",
        "SuggestedCodec": "audio-24khz-48kbitrate-mono-mp3",
        "FriendlyName": "Microsoft Sonia Online (Natural) - English (United Kingdom)",
        "Status": "Deprecated",
        "VoiceTag": {"ContentCategories": [], "VoicePersonalities": []},
    },
]

# The two Ava personas: the plain voice and its multilingual sibling share a persona word,
# which is exactly the collision a display name must keep apart. Name carries the live service
# shape, so the persona is the segment after the last comma.
AVA_PERSONAS = [
    {
        "Name": "Microsoft Server Speech Text to Speech Voice (en-US, AvaNeural)",
        "ShortName": "en-US-AvaNeural",
        "Gender": "Female",
        "Locale": "en-US",
        "SuggestedCodec": "audio-24khz-48kbitrate-mono-mp3",
        "FriendlyName": "Microsoft Ava Online (Natural) - English (United States)",
        "Status": "GA",
        "VoiceTag": {"ContentCategories": ["News"], "VoicePersonalities": []},
    },
    {
        "Name": "Microsoft Server Speech Text to Speech Voice (en-US, AvaMultilingualNeural)",
        "ShortName": "en-US-AvaMultilingualNeural",
        "Gender": "Female",
        "Locale": "en-US",
        "SuggestedCodec": "audio-24khz-48kbitrate-mono-mp3",
        "FriendlyName": "Microsoft Ava Multilingual Online (Natural) - English (United States)",
        "Status": "GA",
        "VoiceTag": {"ContentCategories": ["News"], "VoicePersonalities": []},
    },
]

FAILURE_CATEGORIES = {
    "fail-provider-unavailable": "provider_unavailable",
    "fail-voice-unusable": "voice_unusable",
    "fail-invalid-request": "invalid_request",
    "fail-synthesis": "synthesis",
    "fail-local-output": "local_output",
}

FAILURE_REASONS = {
    "fail-provider-unavailable": "fixture canned outage: wss handshake to the service was refused",
    "fail-voice-unusable": "fixture canned voice failure: the service rejected voice xx-XX-VoidNeural",
    "fail-invalid-request": "fixture canned invalid request: the service refused the request payload",
    "fail-synthesis": "fixture canned synthesis failure: NoAudioReceived",
    "fail-local-output": "fixture canned local output failure: the destination path is not writable",
}


def read_request():
    line = sys.stdin.readline()
    if not line:
        return None
    return json.loads(line)


def emit_synthesis_failure(stream, correlation_id, mode, dest):
    # The synthesis failure mode discards its partial output before reporting, mirroring the
    # production contract: nothing is committed for a failed or empty synthesis.
    if dest and os.path.exists(dest):
        os.remove(dest)
    stream.send(
        "error",
        correlation_id,
        category=FAILURE_CATEGORIES[mode],
        message=FAILURE_REASONS[mode],
    )


# Pinned native output frames: MPEG-2 Layer III, 24 kHz, 96 kbit/s, mono. Each 4-byte header
# 0xFF 0xF3 0xA4 0xC0 is followed by zero padding to the 288-byte frame length.
NATIVE_HEADER = bytes([0xFF, 0xF3, 0xA4, 0xC0])
NATIVE_FRAME = NATIVE_HEADER + b"\x00" * (72 * 96 // 24 - 4)
NATIVE_SAMPLES_PER_FRAME = 576
NATIVE_SAMPLE_RATE = 24000


def write_native_audio(dest, frames, trailing=b""):
    os.makedirs(os.path.dirname(dest) or ".", exist_ok=True)
    with open(dest, "wb") as output:
        output.write(NATIVE_FRAME * frames + trailing)
    return len(NATIVE_FRAME) * frames + len(trailing)


SCRIPT_DIRECTORY = os.path.dirname(os.path.abspath(__file__))
SYNTH_MODE_FILE = "smoke-synth-mode.txt"
SYNTH_DELAY_FILE = "smoke-synth-delay-ms.txt"
SYNTH_LOG_FILE = "smoke-synth-log.txt"
CATALOG_LOG_FILE = "smoke-catalog-log.txt"
MP3_MODES = ("synthesize-mp3", "synthesize-slow")
RESIDENT_MODES = ("resident-mp3", "resident-mixed")
RESIDENT_LOG_ENV = "EDGE_FIXTURE_LOG"
RESIDENT_DELAY_ENV = "EDGE_FIXTURE_DELAY_MS"


def read_control(name):
    """The control file's trimmed value, or "" when the file is absent or empty."""
    path = os.path.join(SCRIPT_DIRECTORY, name)
    if not os.path.exists(path):
        return ""
    with open(path, "r", encoding="ascii", errors="replace") as handle:
        return handle.read().strip()


def synth_delay_ms(default):
    value = read_control(SYNTH_DELAY_FILE)
    if not value:
        return default
    try:
        return max(0, int(value))
    except ValueError:
        return default


def chunk_id_of(dest):
    """The chunk id of one synthesize destination.

    The application asks for <chunkId>.mp3 and hands the worker that path plus a random
    suffix ({path}.{guid}.tmp), so the chunk id is everything before the first dot.
    """
    return os.path.basename(dest or "").split(".", 1)[0]


def append_log_line(path, line):
    with open(path, "a", encoding="ascii") as handle:
        handle.write(line)


def append_existing_log_line(path, line, mutex_name):
    # Only an existing log file is appended to: absent means the app and the worker tests see
    # the unchanged fixture behavior, with no state created beside their own outputs.
    #
    # The app runs several one-shot fixture workers at once, and a plain append is not atomic
    # on Windows: two workers can seek to the same end offset and one line overwrites the
    # other. One process-wide named mutex serializes the appends across every worker generation.
    if not os.path.exists(path):
        return
    mutex = None
    kernel32 = None
    if sys.platform == "win32":
        import ctypes

        kernel32 = ctypes.windll.kernel32
        mutex = kernel32.CreateMutexW(None, False, mutex_name)
    if mutex:
        try:
            kernel32.WaitForSingleObject(mutex, 5000)
            append_log_line(path, line)
        finally:
            kernel32.ReleaseMutex(mutex)
            kernel32.CloseHandle(mutex)
        return
    append_log_line(path, line)


def log_synth_destination(dest):
    append_existing_log_line(
        os.path.join(SCRIPT_DIRECTORY, SYNTH_LOG_FILE),
        chunk_id_of(dest) + "\n",
        "Local\\StoneTextEdgeFixtureSynthLog",
    )


def log_catalog_request(mode, outcome):
    # One line per served catalog request names the mode and what the request produced, so a
    # smoke run can prove a read happened at all: a held catalog plus a typed refusal changes
    # nothing on the screen, and "nothing changed" cannot tell that apart from "nothing ran".
    append_existing_log_line(
        os.path.join(SCRIPT_DIRECTORY, CATALOG_LOG_FILE),
        "%s %s\n" % (mode, outcome),
        "Local\\StoneTextEdgeFixtureCatalogLog",
    )


def run_mp3_synthesis(stream, correlation_id, dest, mode):
    delay = synth_delay_ms(4000 if mode == "synthesize-slow" else 0)
    if delay > 0:
        time.sleep(delay / 1000.0)
    frames = 63
    written = write_native_audio(dest, frames)
    duration = frames * NATIVE_SAMPLES_PER_FRAME / NATIVE_SAMPLE_RATE
    log_synth_destination(dest)
    stream.send("done", correlation_id, result=dest, duration_seconds=duration, audio_bytes=written)
    return 0


def resident_log(event, request=None, **fields):
    path = os.environ.get(RESIDENT_LOG_ENV) or os.environ.get("STONETEXT_EDGE_FIXTURE_LOG")
    if not path:
        return
    request = request or {}
    entry = json.dumps(
        {
            "event": event,
            "pid": os.getpid(),
            "op": request.get("op"),
            "id": request.get("id"),
            "text": request.get("text"),
            "dest": request.get("dest"),
            **fields,
        },
        ensure_ascii=False,
    ) + "\n"
    try:
        with open(path, "a+b") as handle:
            handle.seek(0)
            locked = False
            if sys.platform == "win32":
                import msvcrt

                msvcrt.locking(handle.fileno(), msvcrt.LK_LOCK, 1)
                locked = True
            try:
                handle.write(entry.encode("utf-8"))
                handle.flush()
            finally:
                if locked:
                    handle.seek(0)
                    msvcrt.locking(handle.fileno(), msvcrt.LK_UNLCK, 1)
    except OSError:
        pass


def resident_synth_mode(mode):
    if mode == "resident-mp3":
        return "synthesize-mp3"
    return read_control(SYNTH_MODE_FILE) or "synthesize-mp3"


def resident_delay_ms(mode, synth_mode):
    value = os.environ.get(RESIDENT_DELAY_ENV, "").strip()
    if value:
        try:
            return max(0, int(value))
        except ValueError:
            pass
    if mode == "resident-mp3":
        return 0
    return synth_delay_ms(4000 if synth_mode == "synthesize-slow" else 0)


async def resident_catalog(stream, request):
    correlation_id = request["id"]
    log_catalog_request("catalog-ok", "voices=%d" % len(VOICES))
    resident_log("done", request)
    stream.send("done", correlation_id, result="catalog", voices=VOICES, source_revision=SOURCE_REVISION)


async def resident_synthesize(mode, stream, request):
    correlation_id = request["id"]
    dest = request.get("dest")
    synth_mode = resident_synth_mode(mode)
    delay = resident_delay_ms(mode, synth_mode)
    if synth_mode == "cancel-real" and delay == 0:
        delay = 30_000
    if delay > 0:
        await asyncio.sleep(delay / 1000.0)
    frames = 63
    if synth_mode == "synthesize-ok":
        os.makedirs(os.path.dirname(dest) or ".", exist_ok=True)
        with open(dest, "wb") as output:
            output.write(b"ID3fixture-canned-audio" * 16)
        resident_log("done", request, duration_seconds=1.5)
        stream.send("done", correlation_id, result=dest, duration_seconds=1.5, audio_bytes=352)
        return
    if synth_mode in MP3_MODES or synth_mode == "cancel-real":
        written = write_native_audio(dest, frames)
        duration = frames * NATIVE_SAMPLES_PER_FRAME / NATIVE_SAMPLE_RATE
        log_synth_destination(dest)
        resident_log("done", request, duration_seconds=duration)
        stream.send("done", correlation_id, result=dest, duration_seconds=duration, audio_bytes=written)
        return
    if synth_mode == "synthesize-empty":
        written = write_native_audio(dest, 0)
        resident_log("done", request, duration_seconds=1.5)
        stream.send("done", correlation_id, result=dest, duration_seconds=1.5, audio_bytes=written)
        return
    if synth_mode == "synthesize-partial":
        written = write_native_audio(dest, 3, trailing=NATIVE_FRAME[:100])
        resident_log("done", request, duration_seconds=0.2)
        stream.send("done", correlation_id, result=dest, duration_seconds=0.2, audio_bytes=written)
        return
    if synth_mode in FAILURE_REASONS:
        emit_synthesis_failure(stream, correlation_id, synth_mode, dest)
        resident_log("error", request, category=FAILURE_CATEGORIES[synth_mode])
        return
    raise OperationFailure("invalid_request", "unknown resident fixture synthesize mode: %s" % synth_mode)


def run_resident(mode, stream):
    requests = queue.Queue()
    state_lock = threading.Lock()
    active = {"task": None, "id": None}
    pending_cancels = set()
    queued_ids = set()
    loop_holder = {}

    def cancel_correlation_id(line):
        try:
            request = protocol.parse_request(line, ("cancel",))
        except protocol.ProtocolError:
            return None
        return request["id"]

    def read_stdin():
        for line in sys.stdin:
            stripped = line.strip()
            if not stripped:
                continue
            cancel_id = cancel_correlation_id(stripped)
            if cancel_id is not None:
                task = None
                matches = False
                with state_lock:
                    if active["id"] == cancel_id:
                        task = active["task"]
                        matches = True
                    elif cancel_id in queued_ids or active["id"] is None:
                        pending_cancels.add(cancel_id)
                if matches and task is not None and not task.done():
                    loop = loop_holder.get("loop")
                    if loop is not None:
                        loop.call_soon_threadsafe(task.cancel)
                continue
            request_id = None
            try:
                request_id = protocol.parse_request(stripped, ("catalog", "synthesize"))["id"]
            except protocol.ProtocolError:
                request_id = None
            if request_id is not None:
                with state_lock:
                    queued_ids.add(request_id)
            requests.put(stripped)
        requests.put(None)

    async def main_async():
        loop = asyncio.get_running_loop()
        loop_holder["loop"] = loop
        while True:
            line = await loop.run_in_executor(None, requests.get)
            if line is None:
                return 0
            try:
                request = protocol.parse_request(line, ("catalog", "synthesize", "cancel"))
            except protocol.ProtocolError as error:
                print("protocol error: %s" % error, file=sys.stderr)
                stream.send("error", "", message=str(error))
                return 2
            correlation_id = request["id"]
            op = request["op"]
            if op == "cancel":
                continue
            resident_log("request", request, op=op)
            task = asyncio.ensure_future(
                resident_catalog(stream, request) if op == "catalog" else resident_synthesize(mode, stream, request)
            )
            cancel_now = False
            with state_lock:
                queued_ids.discard(correlation_id)
                active["task"] = task
                active["id"] = correlation_id
                if correlation_id in pending_cancels:
                    pending_cancels.discard(correlation_id)
                    cancel_now = True
            if cancel_now:
                task.cancel()
            try:
                await task
            except asyncio.CancelledError:
                resident_log("cancelled", request, op=op)
                stream.send("cancelled", correlation_id)
            except OperationFailure as failure:
                resident_log("error", request, op=op, category=failure.category)
                stream.send("error", correlation_id, category=failure.category, message=failure.reason)
            except protocol.ProtocolError as error:
                stream.send("error", correlation_id, message=str(error))
                return 2
            except Exception as error:
                print("fixture worker error: %r" % error, file=sys.stderr)
                resident_log("error", request, op=op)
                stream.send("error", correlation_id, category="synthesis", message=str(error))
            finally:
                with state_lock:
                    active["task"] = None
                    active["id"] = None
                    pending_cancels.discard(correlation_id)
                    queued_ids.discard(correlation_id)

    threading.Thread(target=read_stdin, daemon=True).start()
    return asyncio.run(main_async())


def run_cancel_real(stream, correlation_id, request):
    """A genuinely running asyncio synthesize task cancelled through the real protocol path."""
    dest = request.get("dest")
    part = (dest or "") + ".part"
    loop = asyncio.new_event_loop()
    finished = threading.Event()

    async def synthesize():
        try:
            with open(part, "wb") as output:
                for tick in range(600):
                    output.write(b"\x00" * 288)
                    output.flush()
                    print("fixture synthesize tick %d" % tick, file=sys.stderr, flush=True)
                    await asyncio.sleep(0.05)
            os.replace(part, dest)
            stream.send("done", correlation_id, result=dest, duration_seconds=1.0, audio_bytes=172800)
        except asyncio.CancelledError:
            print(
                "fixture observed CancelledError; partial output discarded",
                file=sys.stderr,
                flush=True,
            )
            if os.path.exists(part):
                os.remove(part)
            stream.send("cancelled", correlation_id)

    def on_done(_task):
        finished.set()

    task = loop.create_task(synthesize())
    task.add_done_callback(on_done)
    thread = threading.Thread(target=loop.run_forever, daemon=True)
    thread.start()

    # Cancel is a control signal: it must interrupt the running task, not queue behind it.
    for line in sys.stdin:
        try:
            op = json.loads(line).get("op")
        except Exception:
            continue
        if op == "cancel":
            loop.call_soon_threadsafe(task.cancel)
            break

    finished.wait(60)
    loop.call_soon_threadsafe(loop.stop)
    time.sleep(0.1)
    print("fixture cancel-real finished", file=sys.stderr, flush=True)
    return 0


def main():
    mode = sys.argv[sys.argv.index("--mode") + 1]
    print("fixture edge worker diagnostic: mode %s" % mode, file=sys.stderr)

    # mixed serves both sides of the recovery smoke: catalog requests use catalog-ok, and the
    # synthesize mode comes from the control file, so the same staged worker can synthesize
    # slowly during the first run and quickly during a resume.
    synth_mode = mode
    if mode == "mixed":
        synth_mode = read_control(SYNTH_MODE_FILE) or "synthesize-mp3"
    elif mode in RESIDENT_MODES:
        synth_mode = resident_synth_mode(mode)
    print("fixture edge worker diagnostic: synthesize mode %s" % synth_mode, file=sys.stderr)

    stream = protocol.ProtocolStream()

    stream.send("started", "unknown")

    if mode in RESIDENT_MODES:
        return run_resident(mode, stream)

    request = read_request() or {}
    correlation_id = request.get("id", "unknown")
    op = request.get("op")
    dest = request.get("dest")

    if mode in ("catalog-ok", "mixed") and op == "catalog":
        log_catalog_request(mode, "voices=%d" % len(VOICES))
        stream.send("done", correlation_id, result="catalog", voices=VOICES, source_revision=SOURCE_REVISION)
        return 0

    if mode == "catalog-personas" and op == "catalog":
        log_catalog_request(mode, "voices=%d" % len(AVA_PERSONAS))
        stream.send("done", correlation_id, result="catalog", voices=AVA_PERSONAS, source_revision=SOURCE_REVISION)
        return 0

    if mode == "catalog-outage" and op == "catalog":
        log_catalog_request(mode, "error=provider_unavailable")
        stream.send(
            "error",
            correlation_id,
            category="provider_unavailable",
            message="fixture canned outage: the voice list endpoint was unreachable",
        )
        return 0

    if op == "synthesize":
        if synth_mode == "synthesize-ok":
            os.makedirs(os.path.dirname(dest) or ".", exist_ok=True)
            with open(dest, "wb") as output:
                output.write(b"ID3fixture-canned-audio" * 16)
            stream.send("done", correlation_id, result=dest, duration_seconds=1.5, audio_bytes=352)
            return 0
        if synth_mode in MP3_MODES:
            return run_mp3_synthesis(stream, correlation_id, dest, synth_mode)
        if synth_mode == "synthesize-empty":
            written = write_native_audio(dest, 0)
            stream.send("done", correlation_id, result=dest, duration_seconds=1.5, audio_bytes=written)
            return 0
        if synth_mode == "synthesize-partial":
            written = write_native_audio(dest, 3, trailing=NATIVE_FRAME[:100])
            stream.send("done", correlation_id, result=dest, duration_seconds=0.2, audio_bytes=written)
            return 0
        if synth_mode in FAILURE_REASONS:
            emit_synthesis_failure(stream, correlation_id, synth_mode, dest)
            return 0
        if synth_mode == "cancel-real":
            return run_cancel_real(stream, correlation_id, request)

    print("fixture edge worker diagnostic: unknown mode/op %s/%s" % (mode, op), file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main())
