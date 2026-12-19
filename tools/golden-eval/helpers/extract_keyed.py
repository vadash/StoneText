#!/usr/bin/env python3
"""Build a golden-label template for one golden-eval run.

The output is JSON with every keyed line, its fixture offsets, surrounding text,
the candidate assignment, and the old truth canon. Fill "expected" for at least
50% of the lines, then save it as tools/golden-eval/golden/<run>.json.
"""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path


def find_root() -> Path:
    current = Path(__file__).resolve()
    for parent in current.parents:
        if (parent / "StoneText.slnx").is_file():
            return parent
    raise SystemExit("Could not find StoneText.slnx above " + str(current))


def load_json(path: Path):
    with path.open("r", encoding="utf-8") as handle:
        return json.load(handle)


def overlaps(span: dict, char_start: int, char_end: int) -> bool:
    return span["charStart"] < char_end and span["charEnd"] > char_start


def candidate_for(run: dict, keyed: dict) -> str:
    spine = keyed["spineIndex"]
    char_start = keyed["charStart"]
    char_end = keyed["charEnd"]
    for character in run["result"]["characters"]:
        for span in character["spans"]:
            if span["spineIndex"] == spine and overlaps(span, char_start, char_end):
                return character["displayName"]
    for span in run["result"]["unknownSpans"]:
        if span["spineIndex"] == spine and overlaps(span, char_start, char_end):
            return "U"
    return "N"


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--run", required=True)
    parser.add_argument(
        "--capture",
        default="tools/golden-eval/captures/attempt-3",
        help="capture directory relative to the repo root",
    )
    args = parser.parse_args()

    root = find_root()
    capture_path = root / args.capture / (args.run + ".json")
    if not capture_path.is_file():
        raise SystemExit("Missing capture: " + str(capture_path))
    run = load_json(capture_path)

    fixture_root = root / "tests" / "fixtures" / "online-chapters"
    chapters = {chapter["index"]: chapter for chapter in run["chapters"]}
    fixture_texts: dict[str, dict] = {}
    labels = []
    for chapter in run["chapters"]:
        fixture = chapter["fixture"]
        if fixture not in fixture_texts:
            fixture_texts[fixture] = load_json(fixture_root / fixture)
        source = fixture_texts[fixture]
        text = source["text"]
        for keyed in chapter["keyed"]:
            start = keyed["charStart"]
            end = keyed["charEnd"]
            context = text[max(0, start - 400): min(len(text), end + 400)]
            labels.append(
                {
                    "fixture": fixture,
                    "spineIndex": keyed["spineIndex"],
                    "charStart": start,
                    "charEnd": end,
                    "text": keyed["text"],
                    "candidate": candidate_for(run, keyed),
                    "chapterTitle": source.get("title", ""),
                    "context": context,
                    "expected": "",
                    "confidence": "",
                    "why": "",
                }
            )

    result = {
        "run": args.run,
        "canon": {},
        "totalKeyed": len(labels),
        "characters": [character["displayName"] for character in run["result"]["characters"]],
        "labels": labels,
    }
    sys.stdout.reconfigure(encoding="utf-8")
    json.dump(result, sys.stdout, ensure_ascii=False, indent=2)
    sys.stdout.write("\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
