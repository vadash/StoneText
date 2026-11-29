"""Smoke-only deterministic analysis fixture worker for the cast carry-over scenario.

It never runs BookNLP and never loads the pinned model assets. Staged over the bundle's
booknlp worker script, it answers one analyze request with a canned result so the smoke can
exercise the whole analysis handshake and then record the Randomize preview duration over a
500-character book. The row shape is fixed and byte-for-byte reproducible: ids 0..4 are five
named characters carrying the top passage counts (500 down to 496), and ids 5..499 are
"Filler NNN" rows whose counts descend from 490 to 1 and clamp at 1. Containment-based name
matching must never hit a filler, so no filler name shares a token with a named character and
none uses the "Unknown (N)" placeholder form.
"""

import json
import os
import sys

PROTOCOL_VERSION = 1

NAMED_CHARACTERS = (
    ("0", "Bob", 500),
    ("1", "Carol", 499),
    ("2", "Dave", 498),
    ("3", "Eve", 497),
    ("4", "Frank", 496),
)


def build_characters():
    characters = [
        {
            "character_id": character_id,
            "display_name": display_name,
            "passage_count": passage_count,
            "aliases": ["Frankie"] if display_name == "Frank" else [],
            "spans": [],
        }
        for character_id, display_name, passage_count in NAMED_CHARACTERS
    ]
    for character_id in range(5, 500):
        characters.append({
            "character_id": str(character_id),
            "display_name": "Filler %03d" % character_id,
            "passage_count": max(490 - (character_id - 5), 1),
            "aliases": [],
            "spans": [],
        })
    return characters


def send(event, correlation_id, **fields):
    line = json.dumps({"protocol": PROTOCOL_VERSION, "id": correlation_id, "event": event, **fields}, ensure_ascii=False)
    sys.stdout.write(line + "\n")
    sys.stdout.flush()


def main():
    # Handshake first, like the production worker, so the client's handshake-first flow can
    # never deadlock against stdin.
    send("started", "unknown")
    request = json.loads(sys.stdin.readline())
    print("carry-over analysis fixture worker: canned 500-character result", file=sys.stderr, flush=True)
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
