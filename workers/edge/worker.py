"""StoneText Edge TTS worker.

One worker process serves requests until stdin reaches EOF. `catalog` returns the raw edge-tts
voice list; `synthesize` streams native MP3 from the edge_tts.Communicate async generator into the
caller-owned destination, commits atomically via a sibling temporary file, and measures the
committed audio by walking its MP3 frame headers. Cancellation goes through the real asyncio
task, so the active request/generator/stream is released and any partial file is discarded
before the cancelled event is sent. A per-request error or cancellation leaves the worker
serving the next request; a protocol parse fault stops the session. Heavy imports happen after
the "started" event so the application always gets a timely protocol handshake.

Usage: python worker.py [--self-check]
"""

import asyncio
import json
import os
import queue
import re
import sys
import tempfile
import threading

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import protocol
from protocol import ProtocolError, ProtocolStream, parse_request, redirect_stdout_to_stderr

# Application chunk-limit policy: one synthesize request carries at most 2,000 Unicode
# characters. The client rejects over-limit text already; the worker repeats the check as the
# trust boundary.
MAX_TEXT_CHARS = 2000

# Short voice names carrying a four-letter script subtag, such as iu-Cans-CA-SiqiniqNeural.
SHORT_VOICE_NAME_WITH_SCRIPT = re.compile(r"^([a-z]{2,3})-([A-Za-z]{4})-([A-Z]{2})-(.+Neural)$")


class OperationFailure(Exception):
    """A provider-domain failure carried to the client as a categorized error event."""

    def __init__(self, category, reason):
        super().__init__(reason)
        self.category = category
        self.reason = reason


def source_revision():
    import importlib.metadata

    import edge_tts

    return "edge-tts %s" % importlib.metadata.version("edge-tts")


def apply_forced_outage_hooks():
    """Test-only endpoint overrides for a deterministic offline ProviderUnavailable.

    The shipped worker always talks to the real service. With the hook variables set, both
    endpoints point at an unroutable local port so the offline test needs no network
    manipulation. The package binds its endpoint constants into each using module at import
    time, so every consumer module is overridden directly.
    """
    voice_list = os.environ.get("STONETEXT_EDGE_VOICE_LIST")
    if voice_list:
        import edge_tts.voices

        edge_tts.voices.VOICE_LIST = voice_list
    wss_url = os.environ.get("STONETEXT_EDGE_WSS_URL")
    if wss_url:
        import edge_tts.communicate

        edge_tts.communicate.WSS_URL = wss_url


# --- MP3 frame walking: Layer III header fields (4-byte headers). ---
MPEG_VERSION_BITS = {"3": "1", "2": "2", "0": "2.5"}
MPEG_BITRATE_KBPS = {
    "1": [None, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, None],
    "2": [None, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, None],
}
MPEG_SAMPLE_RATES = {
    "1": {0: 44100, 1: 48000, 2: 32000},
    "2": {0: 22050, 1: 24000, 2: 16000},
    "2.5": {0: 11025, 1: 12000, 2: 8000},
}
# Layer III samples per frame: MPEG-1 1152, MPEG-2/2.5 576.
MPEG_SAMPLES_PER_FRAME = {"1": 1152, "2": 576, "2.5": 576}


def measure_mp3(path):
    """Walks Layer III frame headers and returns (frames, duration_seconds).

    Returns (0, 0.0) when the file holds no complete MP3 frame: the caller treats that as no
    valid audio and discards the output. The walk stops at the first header discontinuity or a
    truncated trailing frame; the pinned service output is CBR, so a discontinuity means the
    stream is not the committed format and must not be reported as complete audio.
    """
    total = os.path.getsize(path)
    frames = 0
    samples = 0
    offset = 0
    sample_rate = 0
    with open(path, "rb") as audio:
        while True:
            header = audio.read(4)
            if len(header) < 4 or header[0] != 0xFF or header[1] & 0xE0 != 0xE0:
                break
            version = MPEG_VERSION_BITS.get(str((header[1] >> 3) & 0x03))
            if version is None or (header[1] >> 1) & 0x03 != 0x01:
                break  # reserved version bits or not Layer III
            bitrate = MPEG_BITRATE_KBPS["1" if version == "1" else "2"][header[2] >> 4]
            rate_index = (header[2] >> 2) & 0x03
            if bitrate is None or rate_index == 3:
                break
            sample_rate = MPEG_SAMPLE_RATES[version][rate_index]
            padding = (header[2] >> 1) & 0x01
            frame_length = MPEG_SAMPLES_PER_FRAME[version] // 8 * bitrate * 1000 // sample_rate + padding
            if frame_length <= 0 or offset + frame_length > total:
                break
            frames += 1
            samples += MPEG_SAMPLES_PER_FRAME[version]
            offset += frame_length
            audio.seek(offset)
    if frames == 0:
        return 0, 0.0
    return frames, samples / sample_rate


def self_check():
    """Builds pinned-format frames (24 kHz, 96 kbit/s, MPEG-2 Layer III) and checks the walk."""
    # 0xFF 0xF3 0xA4 0xC0: MPEG-2, Layer III, 96 kbit/s index, 24 kHz index, no CRC, mono.
    header = bytes([0xFF, 0xF3, 0xA4, 0xC0])
    frame = header + b"\x00" * (72 * 96 // 24 - 4)
    with tempfile.NamedTemporaryFile(suffix=".mp3", delete=False) as probe:
        probe.write(frame * 10)
        path = probe.name
    try:
        frames, duration = measure_mp3(path)
        assert frames == 10, frames
        assert abs(duration - 10 * 576 / 24000) < 1e-9, duration
        with open(path, "wb") as broken:
            broken.write(b"not an mp3 stream at all")
        frames, duration = measure_mp3(path)
        assert frames == 0 and duration == 0.0, (frames, duration)
    finally:
        os.remove(path)
    print("edge worker self-check ok")


def classify_package_failure(error):
    """Maps a package exception onto a protocol category.

    Package exception text travels as the native reason only; the category is the contract,
    and raw package exceptions never reach the client as anything else.
    """
    import aiohttp

    import edge_tts.exceptions

    reason = "%s: %s" % (type(error).__name__, error)
    if isinstance(error, edge_tts.exceptions.NoAudioReceived):
        return OperationFailure("synthesis", reason)
    # Connection refusals and timeouts arrive as aiohttp client errors (which are OSError
    # subclasses) or raw ConnectionErrors; they are service unavailability, not local I/O.
    if isinstance(error, (aiohttp.ClientError, asyncio.TimeoutError, ConnectionError)):
        return OperationFailure("provider_unavailable", reason)
    if isinstance(error, edge_tts.exceptions.EdgeTTSException):
        return OperationFailure("provider_unavailable", reason)
    if isinstance(error, OSError):
        return OperationFailure("local_output", reason)
    if isinstance(error, (ValueError, TypeError)):
        return OperationFailure("invalid_request", reason)
    return OperationFailure("provider_unavailable", reason)


def discard_quietly(path):
    """Deletes a partial output file; the cancel/failure outcome never depends on the delete."""
    try:
        if os.path.exists(path):
            os.remove(path)
    except OSError:
        pass


def normalize_voice_name(voice):
    """Returns the full Microsoft voice name for a short name with a script subtag.

    edge-tts 7.3.1 converts a short voice name to the full form with a regex that admits
    only a two-letter region subtag, so iu-Cans-CA-SiqiniqNeural fails as an invalid voice
    before any request leaves the machine (ADR-0028). The worker performs the conversion for
    script-subtag names itself. Every other name, including a name already in the full form,
    passes through unchanged, so the package keeps handling the names it already accepts.
    """
    match = SHORT_VOICE_NAME_WITH_SCRIPT.match(voice)
    if match is None:
        return voice
    language, script, region, name = match.groups()
    return "Microsoft Server Speech Text to Speech Voice (%s-%s-%s, %s)" % (
        language,
        script,
        region,
        name,
    )


async def run_catalog(correlation_id, protocol_stream):
    import edge_tts

    apply_forced_outage_hooks()
    voices = await edge_tts.list_voices()
    protocol_stream.send(
        "done", correlation_id, result="catalog", voices=voices, source_revision=source_revision()
    )


def validate_synthesize_request(request):
    voice = request.get("voice")
    text = request.get("text")
    dest = request.get("dest")
    for name, value in (("voice", voice), ("text", text), ("dest", dest)):
        if not isinstance(value, str) or not value:
            raise OperationFailure("invalid_request", "synthesize needs a nonempty string %s" % name)
    if len(text) > MAX_TEXT_CHARS:
        raise OperationFailure(
            "invalid_request", "text chunk is %d characters; the limit is %d" % (len(text), MAX_TEXT_CHARS)
        )
    return voice, text, dest


async def run_synthesize(request, correlation_id, protocol_stream):
    import edge_tts

    apply_forced_outage_hooks()
    voice, text, dest = validate_synthesize_request(request)
    # The destination is committed atomically: the stream writes a sibling temporary file and
    # a completed os.replace publishes it, so the destination never holds partial audio.
    part = dest + ".part"
    written = 0
    try:
        audio = open(part, "wb")
    except OSError as error:
        raise OperationFailure("local_output", "could not open the output file: %s" % error) from None
    try:
        try:
            communicate = edge_tts.Communicate(text, normalize_voice_name(voice))
            # The async stream is the real cancellation path: task.cancel() interrupts the
            # websocket read here. asyncio.CancelledError is not an Exception subclass, so it
            # passes this handler untouched. The sync save()/run() wrappers leave an
            # uncancellable worker and are never used.
            async for chunk in communicate.stream():
                if chunk["type"] == "audio":
                    audio.write(chunk["data"])
                    written += len(chunk["data"])
        except Exception as error:
            # One classifier for everything the stream can raise: connect/refusal errors are
            # OSError subclasses, so the classifier — not this handler — decides the category.
            raise classify_package_failure(error) from None
        # The writer must close before anything else reads the file: Python's buffered writer
        # holds the tail back from measure_mp3, and Windows refuses to rename an open file.
        # The close in the handlers below and the finally is idempotent.
        audio.close()
        frames, duration = measure_mp3(part)
        if frames == 0:
            raise OperationFailure("synthesis", "no valid MP3 audio in %d received bytes" % written)
        try:
            os.replace(part, dest)
        except OSError as error:
            raise OperationFailure("local_output", "could not commit the output file: %s" % error) from None
    except asyncio.CancelledError:
        audio.close()
        discard_quietly(part)
        raise
    except OperationFailure:
        audio.close()
        discard_quietly(part)
        raise
    finally:
        audio.close()

    protocol_stream.send(
        "done", correlation_id, result=dest, duration_seconds=round(duration, 3), audio_bytes=written
    )


async def dispatch_request(request, correlation_id, protocol_stream):
    if request["op"] == "catalog":
        await run_catalog(correlation_id, protocol_stream)
    elif request["op"] == "synthesize":
        await run_synthesize(request, correlation_id, protocol_stream)
    else:
        raise ProtocolError("unknown op: %r" % (request["op"],))


def cancel_correlation_id(line):
    """The id of a valid cancel control line, or None for any other line."""
    try:
        request = parse_request(line, ("cancel",))
    except ProtocolError:
        return None
    return request["id"]


def main(protocol_stream):
    requests = queue.Queue()
    state_lock = threading.Lock()
    active = {"task": None, "id": None}
    pending_cancels = set()
    queued_ids = set()
    loop_holder = {}

    def read_stdin():
        for line in sys.stdin:
            stripped = line.strip()
            if not stripped:
                continue
            # Cancel is a control signal, not a queued request: the event loop is blocked
            # inside the running operation, so a queued cancel would only run after the
            # result were already committed. Match the active correlation id and interrupt
            # that live task; an id queued for dispatch is remembered as pending.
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
                request_id = parse_request(stripped, ("catalog", "synthesize"))["id"]
            except ProtocolError:
                request_id = None
            if request_id is not None:
                with state_lock:
                    queued_ids.add(request_id)
            requests.put(stripped)
        requests.put(None)  # EOF

    threading.Thread(target=read_stdin, daemon=True).start()

    async def main_async():
        loop = asyncio.get_running_loop()
        loop_holder["loop"] = loop
        while True:
            line = await loop.run_in_executor(None, requests.get)
            if line is None:
                return 0
            try:
                request = parse_request(line, ("catalog", "synthesize", "cancel"))
            except ProtocolError as error:
                # A malformed request can carry no trusted id; the mismatch detail goes to stderr.
                print("protocol error: %s" % error, file=sys.stderr)
                protocol_stream.send("error", "", message=str(error))
                return 2
            correlation_id = request["id"]
            if request["op"] == "cancel":
                continue
            task = asyncio.ensure_future(dispatch_request(request, correlation_id, protocol_stream))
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
                # run_synthesize already discarded its partial output; nothing was committed.
                protocol_stream.send("cancelled", correlation_id)
            except OperationFailure as failure:
                protocol_stream.send(
                    "error", correlation_id, category=failure.category, message=failure.reason
                )
            except ProtocolError as error:
                protocol_stream.send("error", correlation_id, message=str(error))
                return 2
            except BaseException as error:  # an unexpected worker bug is still a visible error
                print("worker error: %r" % error, file=sys.stderr)
                protocol_stream.send("error", correlation_id, message=str(error))
            finally:
                with state_lock:
                    active["task"] = None
                    active["id"] = None
                    pending_cancels.discard(correlation_id)
                    queued_ids.discard(correlation_id)

    return asyncio.run(main_async())


if __name__ == "__main__":
    if "--self-check" in sys.argv:
        self_check()
        sys.exit(0)
    # The protocol stream must pin the ORIGINAL stdout descriptor before the redirect: once
    # os.dup2(2, 1) has replaced fd 1 with the stderr pipe, dup(1) would pin stderr instead,
    # the application would see stdout EOF while the worker is still alive, and protocol
    # lines would land on the wrong stream.
    stream = ProtocolStream()
    # Spawn handshake: the application waits for "started" before sending any request. Heavy
    # imports (edge_tts, aiohttp) happen later, inside the operation, so the handshake stays
    # timely.
    stream.send("started", "")
    redirect_stdout_to_stderr()
    # A daemon reader blocked in a stdin pipe read can hang interpreter finalization on
    # Windows, leaving the process alive after "done" (mirrors the BookNLP worker). Flush the
    # diagnostic streams and exit hard.
    code = main(stream)
    sys.stdout.flush()
    sys.stderr.flush()
    os._exit(code)
