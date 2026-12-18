"""StoneText worker JSON-lines protocol.

THE single Python protocol source: build/Invoke-WorkerBundle.ps1 vendors this file into each
worker tree (workers/booknlp/, workers/edge/) as protocol.py at bundle time, and the test
fixtures stage it the same way. Edit protocol behavior HERE only; a vendored copy is a build
output, never a second source.

One UTF-8 JSON object per line. Requests arrive on stdin; every response is one event line on
stdout. stdout carries protocol only: the worker redirects the C-level stdout to stderr and keeps
a private descriptor for protocol writes, so library prints never corrupt the stream.

parse_request takes the ops tuple its worker serves, so one source serves every tree.
"""

import json
import os
import queue
import sys
import threading
from collections import OrderedDict

PROTOCOL_VERSION = 1

# A cancel id that arrives before its request is activated can be remembered until the
# request shows up; bound that memory so a stream of never-served cancel ids cannot grow it
# without limit.
MAX_PENDING_CANCELS = 1024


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
    """Route everything the worker's libraries print to stderr before they are imported."""
    sys.stdout.flush()
    os.dup2(2, 1)
    sys.stdout = os.fdopen(1, "w", encoding="utf-8", newline="\n", closefd=False)


def parse_request(line, allowed_ops):
    try:
        request = json.loads(line)
    except (json.JSONDecodeError, UnicodeDecodeError) as error:
        raise ProtocolError("malformed request JSON: %s" % error) from None
    if not isinstance(request, dict):
        raise ProtocolError("request must be a JSON object")
    version = request.get("protocol")
    if not isinstance(version, int) or isinstance(version, bool) or version != PROTOCOL_VERSION:
        raise ProtocolError("protocol version mismatch: expected %d, got %r" % (PROTOCOL_VERSION, version))
    if not isinstance(request.get("id"), str):
        raise ProtocolError("request must carry a string correlation id")
    if request.get("op") not in allowed_ops:
        raise ProtocolError("unknown op: %r" % (request.get("op"),))
    return request


def cancel_correlation_id(line):
    """The id of a valid cancel control line, or None for any other line."""
    try:
        request = parse_request(line, ("cancel",))
    except ProtocolError:
        return None
    return request["id"]


class RequestRouter:
    """Stdin read loop and cancel routing for one serving worker.

    Ordinary request lines are queued on `requests` (EOF is a trailing None); valid cancel
    lines are intercepted here. Cancel is a control signal, not a queued request: the worker's
    main loop is blocked inside the running operation, so a queued cancel would only run after
    the result were committed. A matching active cancel invokes `interrupt(handle)` from the
    reader thread, so `interrupt` must apply the worker's thread-safe cancellation mechanism.
    A cancel for a queued or not-yet-read id is remembered pending until `activate` applies it.

    `served_ops` names the ordinary ops used to track queued ids; `handle` is opaque to this
    router and is handed back to `interrupt` or the worker when a cancel applies.
    """

    def __init__(self, served_ops, interrupt):
        self.requests = queue.Queue()
        self._served_ops = tuple(served_ops)
        self._interrupt = interrupt
        self._lock = threading.Lock()
        self._active_id = None
        self._active_handle = None
        self._pending = OrderedDict()
        self._queued = set()

    def start(self):
        threading.Thread(target=self._read_stdin, daemon=True).start()
        return self

    def activate(self, correlation_id, handle):
        """Makes correlation_id active; returns whether a pending cancel applies immediately."""
        with self._lock:
            self._queued.discard(correlation_id)
            self._active_id = correlation_id
            self._active_handle = handle
            if correlation_id in self._pending:
                del self._pending[correlation_id]
                return True
            return False

    def finish(self, correlation_id):
        """Clears the active registration and pending state for a finished request."""
        with self._lock:
            self._active_id = None
            self._active_handle = None
            self._pending.pop(correlation_id, None)
            self._queued.discard(correlation_id)

    def _remember_pending(self, cancel_id):
        if cancel_id in self._pending:
            return
        if len(self._pending) >= MAX_PENDING_CANCELS:
            self._pending.popitem(last=False)
        self._pending[cancel_id] = None

    def _route_cancel(self, cancel_id):
        handle = None
        with self._lock:
            if self._active_id == cancel_id:
                handle = self._active_handle
            elif cancel_id in self._queued or self._active_id is None:
                self._remember_pending(cancel_id)
        if handle is not None:
            self._interrupt(handle)

    def _read_stdin(self):
        for line in sys.stdin:
            stripped = line.strip()
            if not stripped:
                continue
            cancel_id = cancel_correlation_id(stripped)
            if cancel_id is not None:
                self._route_cancel(cancel_id)
                continue
            request_id = None
            try:
                request_id = parse_request(stripped, self._served_ops)["id"]
            except ProtocolError:
                request_id = None
            if request_id is not None:
                with self._lock:
                    self._queued.add(request_id)
            self.requests.put(stripped)
        self.requests.put(None)
