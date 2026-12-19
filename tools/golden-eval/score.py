#!/usr/bin/env python3
"""Score a captured online run against the golden keyed-line labels.

The golden labels are adjudicated per keyed line, not sampled from the candidate.
Coverage is labels / every keyed line in the capture. The scorer reports exact
keyed-line accuracy, speaker accuracy, N accuracy, and U accuracy.
"""

from __future__ import annotations

import argparse
import json
import sys
from collections import Counter
from pathlib import Path


def find_root() -> Path:
    current = Path(__file__).resolve()
    for parent in current.parents:
        if (parent / "StoneText.slnx").is_file():
            return parent
    raise SystemExit("Could not find StoneText.slnx")


def load(path: Path):
    with path.open("r", encoding="utf-8") as handle:
        return json.load(handle)


def canonical(value: str, canon: dict[str, str]) -> str:
    seen = set()
    while value in canon and value not in seen:
        seen.add(value)
        value = canon[value]
    return value


def candidate_for(run: dict, spine: int, char_start: int, char_end: int) -> str:
    for character in run["result"]["characters"]:
        for span in character["spans"]:
            if span["spineIndex"] == spine and span["charStart"] < char_end and span["charEnd"] > char_start:
                return character["displayName"]
    for span in run["result"]["unknownSpans"]:
        if span["spineIndex"] == spine and span["charStart"] < char_end and span["charEnd"] > char_start:
            return "U"
    return "N"


def percent(correct: int, total: int) -> float:
    return 100.0 * correct / total if total else 0.0


def escape(value: str) -> str:
    return value.replace("|", "\\|").replace("\r", " ").replace("\n", " ")


def write_markdown(path: Path, report: dict) -> None:
    lines: list[str] = []
    lines.append("# Golden keyed-line score")
    lines.append("")
    lines.append(f"- Capture: `{report['capture']}`")
    lines.append(f"- Golden: `{report['golden']}`")
    lines.append(f"- Coverage gate: **{'PASS' if report['coverageGate'] else 'FAIL'}** "
                 f"(minimum {report['minCoverage']:.0%} per run)")
    lines.append("")
    overall = report["overall"]
    lines.append("## Overall")
    lines.append("")
    lines.append("| Metric | Correct | Total | Score |")
    lines.append("| --- | ---: | ---: | ---: |")
    lines.append(f"| exact keyed line | {overall['correct']} | {overall['labels']} | {overall['accuracy']:.2f}% |")
    lines.append(f"| speaker | {overall['speakerCorrect']} | {overall['speakerLabels']} | {overall['speakerAccuracy']:.2f}% |")
    lines.append(f"| N | {overall['nCorrect']} | {overall['nLabels']} | {overall['nAccuracy']:.2f}% |")
    lines.append(f"| U | {overall['uCorrect']} | {overall['uLabels']} | {overall['uAccuracy']:.2f}% |")
    lines.append(f"| coverage | {overall['labels']} | {overall['keyed']} | {overall['coverage']:.2f}% |")
    lines.append("")
    lines.append("## Per run")
    lines.append("")
    lines.append("| Run | Keyed | Labels | Coverage | Correct | Accuracy | Speaker | N | U | Failed blocks |")
    lines.append("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |")
    for run in report["runs"]:
        lines.append(
            f"| {run['run']} | {run['keyed']} | {run['labels']} | {run['coverage']:.2f}% | "
            f"{run['correct']} | {run['accuracy']:.2f}% | {run['speakerCorrect']}/{run['speakerLabels']} | "
            f"{run['nCorrect']}/{run['nLabels']} | {run['uCorrect']}/{run['uLabels']} | {run['failedBlocks']} |"
        )
    lines.append("")
    lines.append("## Confusion (expected -> candidate)")
    lines.append("")
    lines.append("| Expected | Candidate | Count |")
    lines.append("| --- | --- | ---: |")
    for item in report["confusion"]:
        lines.append(f"| {escape(item['expected'])} | {escape(item['candidate'])} | {item['count']} |")
    lines.append("")
    lines.append("## All labels")
    lines.append("")
    lines.append("| Run | # | Expected | Candidate | Outcome | Text |")
    lines.append("| --- | ---: | --- | --- | --- | --- |")
    for run in report["runs"]:
        for index, label in enumerate(run["labelsDetail"]):
            lines.append(
                f"| {run['run']} | {index} | {escape(label['expected'])} | "
                f"{escape(label['candidate'])} | {label['outcome']} | {escape(label['text'])} |"
            )
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--capture", default="tools/golden-eval/captures/attempt-3")
    parser.add_argument("--golden", default="tools/golden-eval/golden")
    parser.add_argument("--report", help="write the full JSON report")
    parser.add_argument("--markdown", help="write the full Markdown report")
    parser.add_argument("--min-coverage", type=float, default=0.5)
    args = parser.parse_args()

    root = find_root()
    capture_dir = (root / args.capture).resolve()
    golden_dir = (root / args.golden).resolve()
    failures: list[str] = []
    runs: list[dict] = []
    totals = Counter()
    confusion: Counter[tuple[str, str]] = Counter()
    coverage_gate = True

    for golden_path in sorted(golden_dir.glob("*.json")):
        golden = load(golden_path)
        run_name = golden["run"]
        capture_path = capture_dir / (run_name + ".json")
        if not capture_path.is_file():
            failures.append(f"{run_name}: missing capture {capture_path}")
            continue
        run = load(capture_path)
        canon = dict(golden.get("canon", {}))
        for value in list(canon.values()):
            canon.setdefault(value, value)

        keyed_by_span: dict[tuple, dict] = {}
        for chapter in run["chapters"]:
            fixture = chapter["fixture"]
            for keyed in chapter["keyed"]:
                key = (fixture, keyed["spineIndex"], keyed["charStart"], keyed["charEnd"])
                if key in keyed_by_span:
                    failures.append(f"{run_name}: duplicate keyed record {key}")
                keyed_by_span[key] = keyed

        labels = golden["labels"]
        seen: set[tuple] = set()
        results: list[dict] = []
        correct = speaker_correct = n_correct = u_correct = 0
        speaker_labels = n_labels = u_labels = 0
        for label in labels:
            key = (label["fixture"], label["spineIndex"], label["charStart"], label["charEnd"])
            if key in seen:
                failures.append(f"{run_name}: duplicate golden label {key}")
            seen.add(key)
            keyed = keyed_by_span.get(key)
            if keyed is None:
                failures.append(f"{run_name}: label has no keyed record {key}")
                continue
            if keyed["text"] != label["text"]:
                failures.append(f"{run_name}: label text mismatch {key}")
            expected = label.get("expected", "").strip()
            if not expected:
                failures.append(f"{run_name}: empty expected {key}")
                continue
            candidate = candidate_for(
                run, keyed["spineIndex"], keyed["charStart"], keyed["charEnd"])
            expected_c = canonical(expected, canon)
            candidate_c = canonical(candidate, canon)
            is_correct = expected_c == candidate_c
            correct += int(is_correct)
            if expected_c not in {"N", "U"}:
                speaker_labels += 1
                speaker_correct += int(is_correct)
            elif expected_c == "N":
                n_labels += 1
                n_correct += int(is_correct)
            else:
                u_labels += 1
                u_correct += int(is_correct)
            if not is_correct:
                confusion[(expected_c, candidate_c)] += 1
            results.append(
                {
                    "fixture": key[0],
                    "spineIndex": key[1],
                    "charStart": key[2],
                    "charEnd": key[3],
                    "text": label["text"],
                    "expected": expected_c,
                    "candidate": candidate_c,
                    "outcome": "correct" if is_correct else "wrong",
                    "confidence": label.get("confidence", ""),
                    "why": label.get("why", ""),
                }
            )

        keyed_count = len(keyed_by_span)
        coverage = percent(len(results), keyed_count)
        if coverage < args.min_coverage * 100.0:
            coverage_gate = False
        run_score = {
            "run": run_name,
            "keyed": keyed_count,
            "labels": len(results),
            "coverage": coverage,
            "correct": correct,
            "accuracy": percent(correct, len(results)),
            "speakerCorrect": speaker_correct,
            "speakerLabels": speaker_labels,
            "speakerAccuracy": percent(speaker_correct, speaker_labels),
            "nCorrect": n_correct,
            "nLabels": n_labels,
            "nAccuracy": percent(n_correct, n_labels),
            "uCorrect": u_correct,
            "uLabels": u_labels,
            "uAccuracy": percent(u_correct, u_labels),
            "failedBlocks": len(run["result"]["failedBlocks"]),
            "unknownSpans": len(run["result"]["unknownSpans"]),
            "labelsDetail": results,
        }
        runs.append(run_score)
        for key_name in ("keyed", "labels", "correct", "speakerCorrect", "speakerLabels",
                         "nCorrect", "nLabels", "uCorrect", "uLabels"):
            totals[key_name] += run_score[key_name]

    overall = {
        "keyed": totals["keyed"],
        "labels": totals["labels"],
        "coverage": percent(totals["labels"], totals["keyed"]),
        "correct": totals["correct"],
        "accuracy": percent(totals["correct"], totals["labels"]),
        "speakerCorrect": totals["speakerCorrect"],
        "speakerLabels": totals["speakerLabels"],
        "speakerAccuracy": percent(totals["speakerCorrect"], totals["speakerLabels"]),
        "nCorrect": totals["nCorrect"],
        "nLabels": totals["nLabels"],
        "nAccuracy": percent(totals["nCorrect"], totals["nLabels"]),
        "uCorrect": totals["uCorrect"],
        "uLabels": totals["uLabels"],
        "uAccuracy": percent(totals["uCorrect"], totals["uLabels"]),
    }
    report = {
        "capture": str(capture_dir),
        "golden": str(golden_dir),
        "minCoverage": args.min_coverage,
        "coverageGate": coverage_gate,
        "overall": overall,
        "confusion": [
            {"expected": expected, "candidate": candidate, "count": count}
            for (expected, candidate), count in confusion.most_common()
        ],
        "runs": runs,
    }

    if args.report:
        report_path = Path(args.report)
        report_path.parent.mkdir(parents=True, exist_ok=True)
        report_path.write_text(
            json.dumps(report, ensure_ascii=False, indent=2) + "\n",
            encoding="utf-8",
            newline="\n",
        )
    if args.markdown:
        write_markdown(Path(args.markdown), report)

    print(f"Golden files: {len(runs)}")
    print(f"Keyed lines: {overall['keyed']}")
    print(f"Labels: {overall['labels']} ({overall['coverage']:.2f}% coverage)")
    print(f"Exact: {overall['correct']}/{overall['labels']} ({overall['accuracy']:.2f}%)")
    print(f"Speaker: {overall['speakerCorrect']}/{overall['speakerLabels']} ({overall['speakerAccuracy']:.2f}%)")
    print(f"N: {overall['nCorrect']}/{overall['nLabels']} ({overall['nAccuracy']:.2f}%)")
    print(f"U: {overall['uCorrect']}/{overall['uLabels']} ({overall['uAccuracy']:.2f}%)")
    print("Per run:")
    for run in runs:
        print(
            f"  {run['run']}: {run['correct']}/{run['labels']} exact ({run['accuracy']:.2f}%), "
            f"coverage {run['coverage']:.2f}%, speaker {run['speakerCorrect']}/{run['speakerLabels']}, "
            f"N {run['nCorrect']}/{run['nLabels']}, failed {run['failedBlocks']}"
        )
    if not coverage_gate:
        print(f"COVERAGE GATE FAIL: require {args.min_coverage:.0%} per run")
    if failures:
        print("VALIDATION FAILURES:")
        for failure in failures:
            print("  " + failure)
        return 1
    return 0 if coverage_gate else 1


if __name__ == "__main__":
    raise SystemExit(main())
