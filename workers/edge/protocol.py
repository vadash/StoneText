"""StoneText Edge worker JSON-lines protocol.

One UTF-8 JSON object per line. Requests arrive on stdin; every response is one event line on
stdout. stdout carries protocol only: the worker redirects the C-level stdout to stderr and keeps
a private descriptor for protocol writes, so library prints never corrupt the stream.

Requests: {"protocol":1,"id":"<correlation>","op":"catalog"} and
{"protocol":1,"id":"<correlation>","op":"synthesize","voice":"<ShortName>","text":"<chunk>",
"dest":"<path>"} plus {"op":"cancel"} / {"op":"shutdown"}.
Events:   {"protocol":1,"id":"<correlation>","event":"started"|"done"|"error"|"cancelled", ...}.
A done event carries the operation result: catalog returns "voices" (raw edge-tts entries) and
"source_revision"; synthesize returns "result" (committed path), "duration_seconds",
"audio_bytes". An error event carries "category" ("provider_unavailable" | "voice_unusable" |
"invalid_request" | "synthesis" | "local_output") and the native reason in "message".
"""

import json
import os
import sys

PROTOCOL_VERSION = 1


class ProtocolError(Exception):
    """A malformed request or a protocol-version mismatch."""


class ProtocolStream:
    """Protocol writer on the saved original stdout descriptor.

    Must be constructed BEFORE redirect_stdout_to_stderr(): the descriptor is dup(1), which
    only refers to the application's stdout pipe until fd 1 is redirected to stderr.
    """

    def __init__(self):
        self._fd = os.dup(1) if hasattr(os, "dup") else None
        self._stream = os.fdopen(self._fd, "w", encoding="utf-8", newline="\n") if self._fd is not None else sys.stdout

    def send(self, event, correlation_id, **fields):
        line = json.dumps({"protocol": PROTOCOL_VERSION, "id": correlation_id, "event": event, **fields}, ensure_ascii=False)
        self._stream.write(line + "\n")
        self._stream.flush()

    def close(self):
        try:
            self._stream.flush()
        except Exception:
            pass


def redirect_stdout_to_stderr():
    """Route everything the TTS libraries print to stderr before they are imported."""
    sys.stdout.flush()
    os.dup2(2, 1)
    sys.stdout = os.fdopen(1, "w", encoding="utf-8", newline="\n", closefd=False)


def parse_request(line):
    try:
        request = json.loads(line)
    except (json.JSONDecodeError, UnicodeDecodeError) as error:
        raise ProtocolError("malformed request JSON: %s" % error) from None
    if not isinstance(request, dict):
        raise ProtocolError("request must be a JSON object")
    version = request.get("protocol")
    if version != PROTOCOL_VERSION:
        raise ProtocolError("protocol version mismatch: expected %d, got %r" % (PROTOCOL_VERSION, version))
    if not isinstance(request.get("id"), str):
        raise ProtocolError("request must carry a string correlation id")
    if request.get("op") not in ("catalog", "synthesize", "cancel", "shutdown"):
        raise ProtocolError("unknown op: %r" % (request.get("op"),))
    return request
