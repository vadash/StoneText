"""StoneText OmniVoice CUDA TTS worker.

One resident worker process serves ``synthesize`` requests until stdin reaches EOF. The model
loads once for the process lifetime, on the first request that passes validation, and every later
request reuses it. The provider is CUDA-only: when torch sees no usable device the worker answers
with the stable reason "no usable CUDA device" and never falls back to CPU.

Each request carries the correlation id, the voice id, the text, the design instruction, and the
absolute destination path. A successful synthesis writes native 24 kHz mono 16-bit PCM WAV and
answers ``done`` with the byte count, the duration read from the written header, and the peak
reserved VRAM.

Heavy imports happen after the "started" event so the application always gets a timely protocol
handshake.

Usage: python worker.py [--self-check]
"""

import os
import sys
import wave

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from protocol import ProtocolError, ProtocolStream, parse_request, redirect_stdout_to_stderr

# The one op this worker serves.
OPS = ("synthesize",)

# Stable failure reason: a test asserts this exact string, and the application maps it onto a
# named provider-unavailable outcome. Do not reword it.
CUDA_UNAVAILABLE_REASON = "no usable CUDA device"

SAMPLE_RATE = 24000

MODEL_ID = "k2-fsa/OmniVoice"

# The loaded runtime survives every request: loading the model costs seconds and its VRAM must
# stay reserved for chunk-to-chunk latency.
_runtime = None


class CudaUnavailable(Exception):
    """torch sees no CUDA device; the provider has no CPU mode to fall back to."""

    def __init__(self, torch_version):
        super().__init__("%s (torch %s)" % (CUDA_UNAVAILABLE_REASON, torch_version))
        self.category = "cuda_unavailable"
        self.torch_version = torch_version


class Runtime:
    def __init__(self, torch, numpy, model):
        self.torch = torch
        self.numpy = numpy
        self.model = model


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


def empty_cache():
    """Returns reserved CUDA memory after a failure; a machine without CUDA has nothing to free."""
    try:
        import torch

        if torch.cuda.is_available():
            torch.cuda.empty_cache()
    except Exception:
        pass


def runtime():
    """Loads torch, numpy, and the model once; raises CudaUnavailable or a library error."""
    global _runtime
    if _runtime is not None:
        return _runtime
    # Probe before the import of omnivoice so a CPU-only machine never reaches model loading.
    probe_cuda()
    import numpy
    import torch
    from omnivoice import OmniVoice

    torch.cuda.reset_peak_memory_stats()
    model = OmniVoice.from_pretrained(MODEL_ID, device_map="cuda:0", dtype=torch.float16)
    _runtime = Runtime(torch, numpy, model)
    return _runtime


def peak_vram_gib(torch):
    try:
        if torch.cuda.is_available():
            return round(torch.cuda.max_memory_reserved() / (1024 ** 3), 3)
    except Exception:
        pass
    return 0.0


def discard(path):
    try:
        if os.path.exists(path):
            os.remove(path)
    except OSError:
        pass


def invalid_request_field(request):
    for field in ("id", "text", "instruct", "dest"):
        value = request.get(field)
        if not isinstance(value, str) or not value.strip():
            return "%s must not be empty" % field
    if not os.path.isabs(request["dest"]):
        return "dest must be an absolute path"
    return None


def synthesize(protocol_stream, request):
    correlation_id = request["id"]
    invalid = invalid_request_field(request)
    if invalid is not None:
        protocol_stream.send(
            "error", correlation_id, category="invalid_request", message="invalid request: " + invalid
        )
        return

    try:
        state = runtime()
    except CudaUnavailable:
        protocol_stream.send(
            "error", correlation_id, category="provider_unavailable", message=CUDA_UNAVAILABLE_REASON
        )
        return
    except Exception as error:
        empty_cache()
        protocol_stream.send("error", correlation_id, category="synthesis", message=str(error))
        return

    try:
        audio = state.model.generate(text=request["text"], instruct=request["instruct"])
        samples = state.numpy.asarray(audio, dtype=state.numpy.float32).reshape(-1)
        samples = state.numpy.clip(samples, -1.0, 1.0)
        pcm = (samples * 32767.0).astype(state.numpy.int16).tobytes()
    except Exception as error:
        empty_cache()
        protocol_stream.send("error", correlation_id, category="synthesis", message=str(error))
        return

    dest = request["dest"]
    try:
        with wave.open(dest, "wb") as output:
            output.setnchannels(1)
            output.setsampwidth(2)
            output.setframerate(SAMPLE_RATE)
            output.writeframes(pcm)
            frames = output.getnframes()
            framerate = output.getframerate()
    except OSError as error:
        # Never leave a half-written WAV behind for the application to mistake for a result.
        discard(dest)
        protocol_stream.send("error", correlation_id, category="local_output", message=str(error))
        return

    protocol_stream.send(
        "done",
        correlation_id,
        audio_bytes=len(pcm),
        duration_seconds=frames / framerate,
        peak_vram_gib=peak_vram_gib(state.torch),
    )


def main(protocol_stream):
    while True:
        line = sys.stdin.readline()
        if not line:
            return 0
        try:
            request = parse_request(line, OPS)
        except ProtocolError as error:
            # A protocol fault is not a per-chunk failure: answer once with no trusted id, then
            # stop serving so the application can restart the session.
            print("protocol error: %s" % error, file=sys.stderr)
            protocol_stream.send("error", "", message=str(error))
            return 2
        synthesize(protocol_stream, request)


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
