"""Weights-free probe for the real STT worker's word merge and word ordering.

Loads the production worker module by path and feeds it a JSON fixture, so both rules are
proven without importing torch, pyannote, or faster-whisper. The default operation merges one
canned transcript onto one canned diarization; an order_words operation feeds raw words through
the engine's word filter; a scale operation builds a large deterministic merge. Prints JSON.
"""

import importlib.util
import json
import os
import sys
from types import SimpleNamespace

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))


def load_worker(path):
    spec = importlib.util.spec_from_file_location("stonetext_stt_worker_under_test", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


WORDS_PER_TURN = 10


def order_words(worker, fixture):
    raw_words = [SimpleNamespace(**item) for item in fixture["rawWords"]]
    return worker.order_words(raw_words)


def scaled_merge(worker, fixture):
    turns = []
    words = []
    for turn_index in range(fixture["turns"]):
        base = turn_index * 2.0
        turns.append(
            {"start": base, "end": base + 0.5, "speaker": "SPEAKER_%02d" % (turn_index % 3)}
        )
        for slot in range(WORDS_PER_TURN):
            if slot < 8:
                start = base + 0.05 + slot * 0.05
            elif slot == 8:
                start = base + 0.8
            else:
                start = base + 1.7
            words.append(
                {"text": "w%d_%d" % (turn_index, slot), "start": start, "end": start + 0.03}
            )
    merged = worker.merge_words(words, turns)
    speakers = {}
    for word in merged:
        speaker = word["speaker"]
        speakers[speaker] = speakers.get(speaker, 0) + 1
    return {
        "count": len(merged),
        "firstWords": merged[:WORDS_PER_TURN],
        "lastWords": merged[-2:],
        "speakers": speakers,
    }


def overlapping_scale_merge(worker, fixture):
    turn_count = fixture["turns"]
    word_count = fixture["words"]
    turns = [{"start": 0.0, "end": 1000.0, "speaker": "SPEAKER_LONG"}]
    step = 1000.0 / turn_count
    for turn_index in range(1, turn_count):
        base = turn_index * step
        turns.append(
            {"start": base, "end": base + step * 0.5, "speaker": "SPEAKER_SMALL"}
        )
    words = []
    for word_index in range(word_count):
        start = 250.0 + word_index * (500.0 / word_count)
        words.append({"text": "v%d" % word_index, "start": start, "end": start + 0.03})
    merged = worker.merge_words(words, turns)
    speakers = {}
    for word in merged:
        speaker = word["speaker"]
        speakers[speaker] = speakers.get(speaker, 0) + 1
    return {
        "count": len(merged),
        "firstWords": merged[:2],
        "lastWords": merged[-2:],
        "speakers": speakers,
    }


def main(argv):
    if len(argv) != 3:
        print("usage: stt_merge_probe.py <worker.py> <fixture.json>", file=sys.stderr)
        return 2
    worker = load_worker(argv[1])
    with open(argv[2], encoding="utf-8") as fixture_file:
        fixture = json.load(fixture_file)
    operation = fixture.get("op", "merge")
    if operation == "order_words":
        result = order_words(worker, fixture)
    elif operation == "scale":
        result = scaled_merge(worker, fixture)
    elif operation == "overlap_scale":
        result = overlapping_scale_merge(worker, fixture)
    else:
        result = worker.merge_words(fixture["words"], fixture["turns"])
    json.dump(result, sys.stdout)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
