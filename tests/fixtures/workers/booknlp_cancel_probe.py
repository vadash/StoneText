"""Stdlib-only cancellation probe for the production BookNLP analysis and worker modules.

Builds the minimal models tree the analysis entry checks, injects a fake booknlp.booknlp.BookNLP
whose constructor sets the caller's cancel event during model load, and prints JSON with the
observed exceptions and worker protocol events. The C# test asserts the cancelled outcomes.
"""

import json
import os
import sys
import tempfile
import threading
import time
import types

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import analysis
import worker

LOAD_SLEEP_SECONDS = 0.02


class CaptureStream:
    def __init__(self):
        self.events = []

    def send(self, event, correlation_id, **fields):
        recorded = {"event": event, "id": correlation_id}
        recorded.update(fields)
        self.events.append(recorded)


def install_fake_booknlp(state):
    package = types.ModuleType("booknlp")
    package.__path__ = []
    module = types.ModuleType("booknlp.booknlp")

    class FakeBookNLP:
        def __init__(self, language, config):
            state["constructor_calls"] += 1
            time.sleep(LOAD_SLEEP_SECONDS)
            hook = state.get("on_construct")
            if hook is not None:
                hook()

    module.BookNLP = FakeBookNLP
    package.booknlp = module
    sys.modules["booknlp"] = package
    sys.modules["booknlp.booknlp"] = module


def make_models(root):
    big = os.path.join(root, "booknlp", "big")
    os.makedirs(big)
    for name in analysis.CHECKPOINT_NAMES:
        with open(os.path.join(big, name), "w", encoding="utf-8") as stream:
            stream.write("checkpoint")
    os.makedirs(os.path.join(root, "huggingface"))
    os.makedirs(os.path.join(root, "spacy", "en_core_web_sm"))


def write_input(path):
    with open(path, "w", encoding="utf-8") as stream:
        json.dump({
            "protocol_version": 1,
            "chapters": [{"spine_index": 1, "text": "Hello there."}],
        }, stream)


def arm_cancel(state, cancelled, pre_cancelled):
    if pre_cancelled:
        cancelled.set()
        state["on_construct"] = None
    else:
        state["on_construct"] = cancelled.set
    state["constructor_calls"] = 0


def run_analysis_case(models_root, case_dir, pre_cancelled, state):
    os.makedirs(case_dir)
    input_path = os.path.join(case_dir, "input.json")
    write_input(input_path)
    cancelled = threading.Event()
    arm_cancel(state, cancelled, pre_cancelled)
    exception = None
    try:
        analysis.run(
            input_path,
            os.path.join(case_dir, "output"),
            os.path.join(case_dir, "result.json"),
            models_root,
            cancelled,
        )
    except BaseException as error:
        exception = type(error).__name__
    return {"exception": exception, "constructorCalls": state["constructor_calls"]}


def run_worker_case(models_root, case_dir, correlation_id, pre_cancelled, state):
    os.makedirs(case_dir)
    input_path = os.path.join(case_dir, "input.json")
    write_input(input_path)
    result_path = os.path.join(case_dir, "result.json")
    cancelled = threading.Event()
    arm_cancel(state, cancelled, pre_cancelled)
    stream = CaptureStream()
    request = {
        "input": input_path,
        "output_dir": os.path.join(case_dir, "output"),
        "result": result_path,
        "models": models_root,
    }
    raised = None
    try:
        worker.run_analysis(request, correlation_id, stream, cancelled, threading.Event())
    except BaseException as error:
        raised = type(error).__name__
    return {
        "raised": raised,
        "constructorCalls": state["constructor_calls"],
        "resultExists": os.path.exists(result_path),
        "events": stream.events,
    }


def main():
    state = {"constructor_calls": 0, "on_construct": None}
    install_fake_booknlp(state)
    with tempfile.TemporaryDirectory(prefix="booknlp-cancel-probe-") as root:
        models_root = os.path.join(root, "models")
        make_models(models_root)
        observation = {
            "analysisPreCancelled": run_analysis_case(
                models_root, os.path.join(root, "analysis-pre"), True, state),
            "analysisMidLoad": run_analysis_case(
                models_root, os.path.join(root, "analysis-mid"), False, state),
            "workerPreCancelled": run_worker_case(
                models_root, os.path.join(root, "worker-pre"), "probe-pre", True, state),
            "workerMidLoad": run_worker_case(
                models_root, os.path.join(root, "worker-mid"), "probe-mid", False, state),
        }
    print(json.dumps(observation))
    return 0


if __name__ == "__main__":
    sys.exit(main())
