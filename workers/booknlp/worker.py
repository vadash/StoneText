"""StoneText BookNLP worker.

One worker process serves one analysis request, then exits. The 4/1 CPU policy (torch intra-op
4, BLAS/OpenMP 4, inter-op 1) is applied before any model work. Heavy imports happen after the
"started" event so the app always gets a timely protocol handshake.

Usage: python worker.py
"""

import json
import os
import sys
import threading
import queue

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

# Thread policy env must exist before torch/numpy are imported anywhere. The inter-op count has
# no environment variable; worker.py applies it through torch.set_num_interop_threads(1) before
# any model work runs.
for _name in ("OMP_NUM_THREADS", "MKL_NUM_THREADS", "OPENBLAS_NUM_THREADS"):
    os.environ.setdefault(_name, "4")

import protocol
from protocol import ProtocolError, ProtocolStream, parse_request, redirect_stdout_to_stderr


def apply_thread_policy():
    """4 intra-op threads and 1 inter-op thread, set before any model work."""
    try:
        import torch
    except ImportError:
        # Protocol-only environments (the IPC regression fixtures) ship no torch. The policy
        # governs model work only; without torch the analysis import below still fails as a
        # visible worker error, so there is no silent downgrade on this path.
        return

    torch.set_num_threads(4)
    torch.set_num_interop_threads(1)


def main(protocol_stream):
    requests = queue.Queue()
    cancelled = threading.Event()
    shutting_down = threading.Event()

    def read_stdin():
        for line in sys.stdin:
            line = line.strip()
            if not line:
                continue
            # Cancel is a control signal, not a queued request: the main loop is blocked
            # inside run_analysis for the whole model run, so a queued cancel would only be
            # dispatched after the run — and its committed result — were already done.
            # Parse minimally here and flip the event the moment the line lands.
            try:
                op = json.loads(line).get("op")
                if op == "cancel":
                    cancelled.set()
                elif op == "shutdown":
                    shutting_down.set()
            except Exception:
                pass
            requests.put(line)
        requests.put(None)  # EOF

    threading.Thread(target=read_stdin, daemon=True).start()

    exit_code = 0
    active_id = None
    while True:
        line = requests.get()
        if line is None:
            break
        try:
            request = parse_request(line, ("analyze", "cancel", "shutdown"))
        except ProtocolError as error:
            # A malformed request can carry no trusted id; the mismatch detail goes to stderr.
            print("protocol error: %s" % error, file=sys.stderr)
            protocol_stream.send("error", "", message=str(error))
            exit_code = 2
            break
        correlation_id = request["id"]
        op = request["op"]
        if op == "shutdown":
            shutting_down.set()
            break
        if op == "cancel":
            cancelled.set()
            continue
        if shutting_down.is_set():
            break
        active_id = correlation_id
        try:
            if request["op"] == "analyze":
                run_analysis(request, correlation_id, protocol_stream, cancelled, shutting_down)
                # One analysis request per worker (class contract). Without this the loop
                # blocks on requests.get() forever: the client holds stdin open and only
                # reaps the worker after its exit timeout, reading the exit as a failure.
                break
        except ProtocolError as error:
            protocol_stream.send("error", correlation_id, message=str(error))
            exit_code = 2
            break
        except BaseException as error:  # analysis failure is a visible worker-reported error
            print("worker error: %r" % error, file=sys.stderr)
            protocol_stream.send("error", correlation_id, message=str(error))
            exit_code = 1
            break

    protocol_stream.close()
    return exit_code


def run_analysis(request, correlation_id, protocol_stream, cancelled, shutting_down):
    # Lazy import: the "started" handshake must not wait behind the multi-gigabyte model stack.
    import analysis
    from booknlp_result import build_result

    try:
        input_path = request["input"]
        output_dir = request["output_dir"]
        result_path = request["result"]
        models_root = request["models"]
    except KeyError as missing:
        raise ProtocolError("analyze request missing %s" % missing) from None

    if cancelled.is_set():
        protocol_stream.send("cancelled", correlation_id)
        return

    def report(percent, stage):
        # Coarse phase progress for the review UI: the model stages dominate wall time, so the
        # steps are few and honest (no fabricated intra-phase smoothness).
        protocol_stream.send("progress", correlation_id, percent=percent, stage=stage)

    # Torch was already imported (and the 4/1 policy applied) before the reader thread started;
    # run() only needs the coarse phase progress callback from here on.

    try:
        measurements = analysis.run(input_path, output_dir, result_path, models_root, cancelled, report)
    except analysis.AnalysisCancelled:
        protocol_stream.send("cancelled", correlation_id)
        return
    if cancelled.is_set() or shutting_down.is_set():
        # Results of a cancelled or shutting-down run are discarded; nothing commits after
        # either. (The app side additionally deletes any racing commit in its cancel path.)
        protocol_stream.send("cancelled", correlation_id)
        return
    # The normalized result is built from the raw BookNLP output files; measurements ride in
    # the same file so the app and any post-run tooling see them without the protocol stream.
    # The base must be the one process() wrote ("book", fixed inside analysis.run), not the
    # result file's stem — a mismatch reads result.* and dies with Errno 2 after a full run.
    result = build_result(input_path, output_dir, "book")
    result["measurements"] = measurements
    analysis.write_json(result_path, result)
    protocol_stream.send("done", correlation_id, result=result_path, measurements=measurements)


if __name__ == "__main__":
    # The protocol stream must pin the ORIGINAL stdout descriptor before the redirect: once
    # os.dup2(2, 1) has replaced fd 1 with the stderr pipe, dup(1) would pin stderr instead,
    # the application would see stdout EOF while the worker is still alive, and protocol
    # lines would land on the wrong stream.
    stream = ProtocolStream()
    # Spawn handshake: the application waits for "started" before sending any request. Heavy
    # imports happen later, inside run_analysis, so the handshake stays timely.
    stream.send("started", "")
    redirect_stdout_to_stderr()
    # Torch is imported BEFORE the stdin reader thread starts and before any request is
    # processed. Importing it later — with a blocked-on-stdin reader thread already live and a
    # queued request — deadlocked the native numpy extension load under the Windows loader
    # (observed live: identical stack in numpy create_module at 60s and 180s). The handshake
    # timeout is 120s; a cold torch import is well inside it.
    apply_thread_policy()
    # A daemon reader blocked in a stdin pipe read can hang interpreter finalization on
    # Windows, leaving the process alive after "done" (observed live). The protocol stream is
    # flushed inside main(); flush the diagnostic streams and exit hard.
    code = main(stream)
    sys.stdout.flush()
    sys.stderr.flush()
    os._exit(code)
