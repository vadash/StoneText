"""Deterministic attribution fixture worker.

A real worker process that speaks the real protocol and runs the production normalizer
(workers/booknlp/booknlp_result.py) over canned BookNLP output files. The request's
``output_dir`` names the canned directory; no model runs. This keeps the deterministic
suite free of the big model while still exercising protocol framing, correlation ids,
worker exit ordering, and the full normalization math end to end.
"""

import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import protocol
from booknlp_result import build_result


def main():
    stream = protocol.ProtocolStream()
    # Handshake first, like the production worker: "started" goes out before any request
    # is read, so the client's handshake-first flow can never deadlock against stdin.
    stream.send("started", "unknown")
    line = sys.stdin.readline()
    request = json.loads(line)
    correlation_id = request["id"]
    result = build_result(request["input"], request["output_dir"], "book")
    os.makedirs(os.path.dirname(request["result"]), exist_ok=True)
    with open(request["result"], "w", encoding="utf-8", newline="\n") as handle:
        json.dump(result, handle, ensure_ascii=False)
    stream.send("done", correlation_id, result=request["result"], measurements={
        "peak_working_set_bytes": 123456789,
        "elapsed_seconds": 0.05,
    })
    return 0


if __name__ == "__main__":
    sys.exit(main())
