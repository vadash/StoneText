"""Controlled fixture worker for the STT provider-seam tests.

Mirrors the real STT protocol exactly: one transcribe request line names one merged audio
file, and the worker answers one done event carrying ordered, speaker-labeled words with start
and end times, or one error event with a named category. The malformed-audio mode answers the
audio_unreadable category instead of canned words, so the seam test proves the named failure
over real IPC.
"""

import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from protocol import ProtocolError, ProtocolStream, parse_request, redirect_stdout_to_stderr

OPS = ("transcribe", "transcribe_only")

WORDS = [
    {"text": "Hello,", "start": 0.0, "end": 0.42, "speaker": "SPEAKER_00"},
    {"text": "world.", "start": 0.42, "end": 0.9, "speaker": "SPEAKER_00"},
]


def transcribe_only(stream, request):
    correlation_id = request["id"]
    audio = request.get("audio")
    if not isinstance(audio, str) or not audio:
        stream.send(
            "error",
            correlation_id,
            category="invalid_request",
            message="transcribe_only needs an audio file path",
        )
        return
    stream.send(
        "done",
        correlation_id,
        transcript="Hello, world.",
        duration_seconds=0.9,
        device="fixture",
        words=WORDS,
    )


def transcribe(stream, request):
    correlation_id = request["id"]
    audio = request.get("audio")
    if not isinstance(audio, str) or not audio:
        stream.send(
            "error",
            correlation_id,
            category="invalid_request",
            message="transcribe needs an audio file path",
        )
        return
    if "--mode" in sys.argv and sys.argv[sys.argv.index("--mode") + 1] == "malformed-audio":
        stream.send(
            "error",
            correlation_id,
            category="audio_unreadable",
            message="fixture canned malformed audio: not a decodable chapter file",
        )
        return
    stream.send("done", correlation_id, words=WORDS)


def main(stream):
    while True:
        line = sys.stdin.readline()
        if not line:
            return 0
        try:
            request = parse_request(line, OPS)
        except ProtocolError as error:
            # A protocol fault is not a per-chapter failure: answer once, then stop so the
            # application can start a fresh session.
            print("protocol error: %s" % error, file=sys.stderr)
            stream.send("error", "", message=str(error))
            return 2
        if request.get("op") == "transcribe_only":
            transcribe_only(stream, request)
            continue
        transcribe(stream, request)
        return 0


if __name__ == "__main__":
    stream = ProtocolStream()
    stream.send("started", "")
    redirect_stdout_to_stderr()
    code = main(stream)
    sys.stdout.flush()
    sys.stderr.flush()
    os._exit(code)
