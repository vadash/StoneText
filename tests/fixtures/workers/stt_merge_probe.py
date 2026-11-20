"""Weights-free probe for the real STT worker's word-to-speaker merge.

Loads the production worker module by path and feeds it one canned transcript and one canned
diarization from the JSON fixture, so the merge rule is proven without importing torch,
pyannote, or faster-whisper. Prints the merged word list as JSON.
"""

import importlib.util
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))


def load_worker(path):
    spec = importlib.util.spec_from_file_location("stonetext_stt_worker_under_test", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def main(argv):
    if len(argv) != 3:
        print("usage: stt_merge_probe.py <worker.py> <fixture.json>", file=sys.stderr)
        return 2
    worker = load_worker(argv[1])
    with open(argv[2], encoding="utf-8") as fixture_file:
        fixture = json.load(fixture_file)
    merged = worker.merge_words(fixture["words"], fixture["turns"])
    json.dump(merged, sys.stdout)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
