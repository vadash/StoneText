"""Weights-free probe for the shared worker protocol's request validation.

Feeds protocol values that Python equality treats as 1 but JSON callers can send, so the
integer-only version check is proven without starting a worker. Prints a JSON array.
"""

import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from protocol import ProtocolError, parse_request

OPS = ("synthesize",)


def case(name, protocol):
    line = json.dumps({"protocol": protocol, "id": "id-" + name, "op": "synthesize"})
    try:
        request = parse_request(line, OPS)
    except ProtocolError as error:
        return {"case": name, "accepted": False, "message": str(error)}
    return {"case": name, "accepted": True, "id": request["id"]}


results = [
    case("integer", 1),
    case("bool", True),
    case("float", 1.0),
    case("string", "1"),
]
print(json.dumps(results))
