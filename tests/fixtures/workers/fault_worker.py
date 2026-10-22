"""Controlled fault-injecting fixture worker for the IPC/lifetime tests.

Real worker process, stdlib only. Modes map one-to-one onto the protocol failure set:
ok, wrong-done-id, no-done-id, malformed, wrong-version, eof, exit-after-start, slow-cancel,
hang, slow-result.
Handshake-first like the production worker: "started" goes out before any request is read
(except the modes that exist to break the handshake itself). Every mode writes a diagnostic
line to stderr; stdout carries protocol only.
"""

import json
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import protocol


def emit(stream, correlation_id, event, **fields):
    if event == "protocol-raw-version":
        sys.stdout.write(json.dumps({"protocol": 99, "id": correlation_id, "event": "started"}) + "\n")
        sys.stdout.flush()
        return
    stream.send(event, correlation_id, **fields)


def write_result(path, characters=None):
    os.makedirs(os.path.dirname(path) or ".", exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as stream:
        json.dump({"protocol_version": 1, "characters": characters or []}, stream)


def read_request():
    line = sys.stdin.readline()
    if not line:
        return None
    return json.loads(line)


def main():
    mode = sys.argv[sys.argv.index("--mode") + 1]
    print("fixture worker diagnostic: mode %s" % mode, file=sys.stderr)

    if mode == "malformed":
        sys.stdout.write("this is not json at all\n")
        sys.stdout.flush()
        time.sleep(0.5)
        return 0

    if mode == "eof":
        return 0

    stream = protocol.ProtocolStream()

    if mode == "wrong-version":
        emit(None, "unknown", "protocol-raw-version")
        time.sleep(0.5)
        return 0

    if mode == "exit-after-start":
        emit(stream, "unknown", "started")
        time.sleep(0.2)
        sys.exit(3)

    if mode == "hang":
        emit(stream, "unknown", "started")
        time.sleep(600)
        return 0

    if mode == "slow-cancel":
        emit(stream, "unknown", "started")
        while True:
            line = sys.stdin.readline()
            if not line:
                return 0
            message = json.loads(line)
            if message.get("op") == "cancel":
                emit(stream, message.get("id", "unknown"), "cancelled")
                return 0

    emit(stream, "unknown", "started")

    # Remaining modes need the request before they can finish.
    request = read_request() or {}
    correlation_id = request.get("id", "unknown")

    if mode in ("ok", "wrong-done-id", "no-done-id"):
        result = request.get("result", "result.json")
        write_result(result)
        done_id = correlation_id
        if mode == "wrong-done-id":
            done_id = "not-" + correlation_id
        if mode == "no-done-id":
            # The mode exists to test a done event that carries no id at all, so it bypasses
            # ProtocolStream.send, which always writes an id field.
            sys.stdout.write(json.dumps(
                {"protocol": protocol.PROTOCOL_VERSION, "event": "done", "result": result}) + "\n")
            sys.stdout.flush()
            return 0
        emit(stream, done_id, "done", result=result)
        return 0

    if mode == "slow-result":
        time.sleep(6)
        result = request.get("result", "result.json")
        write_result(result)
        emit(stream, correlation_id, "done", result=result)
        return 0

    print("fixture worker diagnostic: unknown mode %s" % mode, file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main())
