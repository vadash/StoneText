"""StoneText OmniVoice CUDA TTS worker.

One worker process serves one request, then exits. This slice proves the runtime: the
`self-check` op reports the vendored torch and torchaudio builds and the CUDA device the
interpreter can see. The provider is CUDA-only, so when torch sees no usable device the
worker fails with the stable reason "no usable CUDA device" and never falls back to CPU.

Heavy imports happen after the "started" event so the application always gets a timely
protocol handshake.

Usage: python worker.py [--self-check]
"""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from protocol import ProtocolError, ProtocolStream, parse_request, redirect_stdout_to_stderr

# The one op this slice serves. Catalog and synthesis arrive with the model staging slice.
OPS = ("self-check",)

# Stable failure reason: a test asserts this exact string, and the application maps it onto a
# named provider-unavailable outcome. Do not reword it.
CUDA_UNAVAILABLE_REASON = "no usable CUDA device"


class CudaUnavailable(Exception):
    """torch sees no CUDA device; the provider has no CPU mode to fall back to."""

    def __init__(self, torch_version):
        super().__init__("%s (torch %s)" % (CUDA_UNAVAILABLE_REASON, torch_version))
        self.category = "cuda_unavailable"
        self.torch_version = torch_version


def probe_cuda():
    """Returns the self-check report, or raises CudaUnavailable.

    torch.cuda.is_available() is the whole gate: a machine without a visible device must fail
    here, before any tensor is created, because an allocation on CPU would silently turn the
    CUDA-only provider into a different product.
    """
    import torch
    import torchaudio

    torch_version = torch.__version__
    if not torch.cuda.is_available():
        raise CudaUnavailable(torch_version)
    properties = torch.cuda.get_device_properties(0)
    return {
        "torch": torch_version,
        "torchaudio": torchaudio.__version__,
        "device": torch.cuda.get_device_name(0),
        "capability": "%d.%d" % torch.cuda.get_device_capability(0),
        "total_memory_bytes": int(properties.total_memory),
    }


def self_check():
    report = probe_cuda()
    print(
        "omnivoice worker self-check ok: torch %s, torchaudio %s, CUDA %s (%s, %d MiB)"
        % (
            report["torch"],
            report["torchaudio"],
            report["device"],
            report["capability"],
            report["total_memory_bytes"] // (1024 * 1024),
        )
    )


def main(protocol_stream):
    line = sys.stdin.readline()
    if not line.strip():
        return 0
    try:
        request = parse_request(line, OPS)
    except ProtocolError as error:
        # A malformed request can carry no trusted id; the mismatch detail goes to stderr.
        print("protocol error: %s" % error, file=sys.stderr)
        protocol_stream.send("error", "", message=str(error))
        return 2
    correlation_id = request["id"]
    try:
        report = probe_cuda()
    except CudaUnavailable as unavailable:
        protocol_stream.send(
            "error", correlation_id, category=unavailable.category, message=str(unavailable)
        )
        return 1
    protocol_stream.send("self-check", correlation_id, **report)
    return 0


if __name__ == "__main__":
    if "--self-check" in sys.argv:
        try:
            self_check()
        except CudaUnavailable as unavailable:
            print("omnivoice worker self-check failed: %s" % unavailable, file=sys.stderr)
            sys.exit(1)
        sys.exit(0)
    # The protocol stream must pin the ORIGINAL stdout descriptor before the redirect: once
    # os.dup2(2, 1) has replaced fd 1 with the stderr pipe, dup(1) would pin stderr instead and
    # protocol lines would land on the wrong stream.
    stream = ProtocolStream()
    stream.send("started", "")
    redirect_stdout_to_stderr()
    # A library can leave a non-daemon thread alive on Windows, which hangs interpreter
    # finalization after the response; flush the diagnostic streams and exit hard.
    code = main(stream)
    sys.stdout.flush()
    sys.stderr.flush()
    os._exit(code)
