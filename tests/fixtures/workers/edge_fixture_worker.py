"""Controlled fixture worker for the Edge provider-seam tests.

Real worker process, stdlib only. Speaks the Edge worker JSON-lines protocol with canned
edge-tts-shaped payloads so catalog normalization, typed failure mapping, and genuine asyncio
cancellation are testable with no internet. Handshake-first like the
production worker: "started" goes out before any request is read. Every mode writes a
diagnostic line to stderr; stdout carries protocol only.

Modes:
  catalog-ok, catalog-outage,
  synthesize-ok,
  fail-provider-unavailable, fail-voice-unusable, fail-invalid-request, fail-synthesis,
  fail-local-output,
  cancel-real (a real asyncio task cancelled through the cancel op).
"""

import asyncio
import json
import os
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

    stream = protocol.ProtocolStream()

    stream.send("started", "unknown")

    request = read_request() or {}
    correlation_id = request.get("id", "unknown")
    op = request.get("op")
    dest = request.get("dest")

    if mode == "catalog-ok" and op == "catalog":
        stream.send("done", correlation_id, result="catalog", voices=VOICES, source_revision=SOURCE_REVISION)
        return 0

    if mode == "catalog-outage" and op == "catalog":
        stream.send(
            "error",
            correlation_id,
            category="provider_unavailable",
            message="fixture canned outage: the voice list endpoint was unreachable",
        )
        return 0

    if op == "synthesize":
        if mode == "synthesize-ok":
            os.makedirs(os.path.dirname(dest) or ".", exist_ok=True)
            with open(dest, "wb") as output:
                output.write(b"ID3fixture-canned-audio" * 16)
            stream.send("done", correlation_id, result=dest, duration_seconds=1.5, audio_bytes=352)
            return 0
        if mode == "synthesize-mp3":
            frames = 63
            written = write_native_audio(dest, frames)
            duration = frames * NATIVE_SAMPLES_PER_FRAME / NATIVE_SAMPLE_RATE
            stream.send("done", correlation_id, result=dest, duration_seconds=duration, audio_bytes=written)
            return 0
        if mode == "synthesize-empty":
            written = write_native_audio(dest, 0)
            stream.send("done", correlation_id, result=dest, duration_seconds=1.5, audio_bytes=written)
            return 0
        if mode == "synthesize-partial":
            written = write_native_audio(dest, 3, trailing=NATIVE_FRAME[:100])
            stream.send("done", correlation_id, result=dest, duration_seconds=0.2, audio_bytes=written)
            return 0
        if mode in FAILURE_REASONS:
            emit_synthesis_failure(stream, correlation_id, mode, dest)
            return 0
        if mode == "cancel-real":
            return run_cancel_real(stream, correlation_id, request)

    print("fixture edge worker diagnostic: unknown mode/op %s/%s" % (mode, op), file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main())
