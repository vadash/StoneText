"""Smoke-only deterministic analysis fixture worker for the casting-automatic book.

It never runs BookNLP and never loads the pinned model assets. Staged over the bundle's
booknlp worker script, it answers one analyze request with the book's canned two-character
result (Marcus, 7 passages; Ella, 6 passages) so conversion and recovery scenarios can
exercise the whole analysis handshake in under a second. The row shape matches the
production worker's contract: ranked ids with display names, passage counts, aliases, and
spans. Test infrastructure only.
"""

import json
import os
import sys

PROTOCOL_VERSION = 1

CHARACTERS = (
    ("0", "Marcus", 7, []),
    ("1", "Ella", 6, []),
)


def build_characters():
    return [
        {
            "character_id": character_id,
            "display_name": display_name,
            "passage_count": passage_count,
            "aliases": list(aliases),
            "spans": [],
        }
        for character_id, display_name, passage_count, aliases in CHARACTERS
    ]


def send(event, correlation_id, **fields):
    line = json.dumps({"protocol": PROTOCOL_VERSION, "id": correlation_id, "event": event, **fields}, ensure_ascii=False)
    sys.stdout.write(line + "\n")
    sys.stdout.flush()


def main():
    # Handshake first, like the production worker, so the client's handshake-first flow can
    # never deadlock against stdin.
    send("started", "unknown")
    request = json.loads(sys.stdin.readline())
    result_path = request["result"]
    os.makedirs(os.path.dirname(os.path.abspath(result_path)), exist_ok=True)
    measurements = {"peak_working_set_bytes": 123456789, "elapsed_seconds": 0.05}
    document = {"characters": build_characters(), "measurements": measurements}
    with open(result_path, "w", encoding="utf-8", newline="\n") as handle:
        json.dump(document, handle, ensure_ascii=False)
    send("done", request["id"], result=result_path, measurements=measurements)
    return 0


if __name__ == "__main__":
    sys.exit(main())
