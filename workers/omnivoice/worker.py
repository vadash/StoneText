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

Usage: python worker.py [--self-check | --synth-check --instruct <string> --text-file <path> --out <wav>]
"""

import argparse
import hashlib
import json
import os
import re
import subprocess
import sys
import threading
import uuid
import wave
from collections import OrderedDict

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from protocol import ProtocolError, ProtocolStream, RequestRouter, parse_request, redirect_stdout_to_stderr

# The one op this worker serves.
OPS = ("synthesize",)

# Stable failure reason: a test asserts this exact string, and the application maps it onto a
# named provider-unavailable outcome. Do not reword it.
CUDA_UNAVAILABLE_REASON = "no usable CUDA device"

SAMPLE_RATE = 24000

# OmniVoice scales generated audio by ref_rms / 0.1, so a reference clip padded with digital-zero
# joins loses loudness. Every prompt this worker builds or loads is pinned to this healthy value.
TARGET_REF_RMS = 0.1

PAD_DURATION = 0.02
FADE_DURATION = 0.015
PEAK_LIMIT = 0.98
PROMPT_CACHE_MAX = 64

ANCHOR_TEXT = "The morning light settled quietly across the wooden desk as the pages turned."

MODEL_ID = "k2-fsa/OmniVoice"

MODEL_REVISION_ENV = "STONETEXT_OMNIVOICE_REVISION"

# The loaded runtime survives every request: loading the model costs seconds and its VRAM must
# stay reserved for chunk-to-chunk latency.
_runtime = None

# The per-request cancel event the loaded model's forward pre-hook observes while generating.
_active_cancel_event = None


class GenerationCancelled(Exception):
    """A cooperative cancel arrived while the model was generating."""


class CudaUnavailable(Exception):
    """torch sees no CUDA device; the provider has no CPU mode to fall back to."""

    def __init__(self, torch_version):
        super().__init__("%s (torch %s)" % (CUDA_UNAVAILABLE_REASON, torch_version))
        self.category = "cuda_unavailable"
        self.torch_version = torch_version


class Runtime:
    def __init__(self, torch, numpy, model, prompt_class=None):
        self.torch = torch
        self.numpy = numpy
        self.model = model
        self.prompt_class = prompt_class
        self.prompt_cache = OrderedDict()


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
    from omnivoice import OmniVoice, VoiceClonePrompt

    torch.cuda.reset_peak_memory_stats()
    options = {"device_map": "cuda:0", "dtype": torch.float16}
    revision = os.environ.get(MODEL_REVISION_ENV, "").strip()
    if revision:
        options["revision"] = revision
    model = OmniVoice.from_pretrained(MODEL_ID, **options)
    register_cancel_hook(model)
    _runtime = Runtime(torch, numpy, model, prompt_class=VoiceClonePrompt)
    return _runtime


def register_cancel_hook(model):
    """Registers the one forward pre-hook that aborts generation when the request is cancelled."""
    register = getattr(model, "register_forward_pre_hook", None)
    if register is None:
        return
    register(raise_if_cancelled)


def raise_if_cancelled(_module, _args, *_rest):
    event = _active_cancel_event
    if event is not None and event.is_set():
        raise GenerationCancelled()


def peak_vram_gib(torch):
    try:
        if torch.cuda.is_available():
            return round(torch.cuda.max_memory_reserved() / (1024 ** 3), 3)
    except Exception:
        pass
    return 0.0


def driver_version():
    """The driver version nvidia-smi reports, bounded to 10 seconds; empty when unavailable."""
    try:
        completed = subprocess.run(
            ["nvidia-smi", "--query-gpu=driver_version", "--format=csv,noheader"],
            capture_output=True,
            text=True,
            timeout=10,
        )
    except (OSError, subprocess.SubprocessError):
        return ""
    for line in completed.stdout.splitlines():
        if line.strip():
            return line.strip()
    return ""


def synth_check(arguments):
    """Synthesizes one chunk through the resident path and prints one JSON report.

    The CUDA gate and the one-time model load are the resident ones, and the WAV comes from the
    same writer, so the report describes the runtime the application serves chunks with.
    """
    with open(arguments.text_file, "r", encoding="utf-8") as handle:
        text = handle.read()
    probed = probe_cuda()
    state = runtime()
    pcm = render(state, text, arguments.instruct)
    frames, framerate = write_wav(arguments.out, pcm)
    report = {
        "torch": probed["torch"],
        "torchaudio": probed["torchaudio"],
        "device": probed["device"],
        "capability": probed["capability"],
        "driver": driver_version(),
        "peak_vram_gib": peak_vram_gib(state.torch),
        "audio_seconds": frames / framerate,
        "sample_rate_hz": framerate,
        "channels": 1,
        "wav": arguments.out,
    }
    print(json.dumps(report))


def synth_check_arguments(argv):
    parser = argparse.ArgumentParser(prog="worker.py --synth-check")
    parser.add_argument("--instruct", required=True, help="the catalog row's design string")
    parser.add_argument("--text-file", required=True, help="UTF-8 file holding the chunk text")
    parser.add_argument("--out", required=True, help="destination WAV path")
    return parser.parse_args(argv)


def discard(path):
    try:
        if os.path.exists(path):
            os.remove(path)
    except OSError:
        pass


_LINE_BREAK = re.compile(r"[ \t]*\r?\n+[ \t]*")
_PAUSE_TERMINAL = frozenset(".!?…:;,—–")
_CLOSING_DELIMITERS = frozenset(("\"", "'", ")", "]", "}", "”", "’", "»", "›"))


def normalize_newlines(text):
    """Joins line breaks before OmniVoice, which would otherwise delete them with no separator."""
    if "\n" not in text and "\r" not in text:
        return text

    def replace(match):
        before = match.start() - 1
        while before >= 0 and text[before].isspace():
            before -= 1
        while before >= 0 and text[before] in _CLOSING_DELIMITERS:
            before -= 1
        if before < 0:
            return ""
        after = match.end()
        while after < len(text) and text[after].isspace():
            after += 1
        if after >= len(text):
            return ""
        return " " if text[before] in _PAUSE_TERMINAL else ". "

    return _LINE_BREAK.sub(replace, text)


SPEED_MIN = 0.85
SPEED_MAX = 1.25


def _valid_speed(value):
    return (
        isinstance(value, (int, float))
        and not isinstance(value, bool)
        and SPEED_MIN <= float(value) <= SPEED_MAX
    )


def _is_nonempty(value):
    return isinstance(value, str) and bool(value.strip())


def invalid_request_field(request):
    for field in ("id", "text", "dest"):
        value = request.get(field)
        if not _is_nonempty(value):
            return "%s must not be empty" % field
    has_instruct = _is_nonempty(request.get("instruct"))
    has_ref = _is_nonempty(request.get("ref_audio")) and _is_nonempty(request.get("ref_text"))
    if has_instruct == has_ref:
        return "exactly one of instruct or ref_audio with ref_text must be present"
    if has_ref and not os.path.isabs(request["ref_audio"]):
        return "ref_audio must be an absolute path"
    anchor_path = request.get("anchor_path")
    if anchor_path is not None:
        if not _is_nonempty(anchor_path):
            return "anchor_path must not be empty"
        if not has_instruct:
            return "anchor_path requires instruct"
        if not os.path.isabs(anchor_path):
            return "anchor_path must be an absolute path"
    seed = request.get("seed")
    if seed is not None and (isinstance(seed, bool) or not isinstance(seed, int) or seed < 0):
        return "seed must be a non-negative integer"
    language = request.get("language")
    if language is not None and not _is_nonempty(language):
        return "language must be a non-empty string"
    if not os.path.isabs(request["dest"]):
        return "dest must be an absolute path"
    return None


def _apply_seed(state, seed):
    if seed is None:
        return
    state.torch.manual_seed(seed)
    if state.torch.cuda.is_available():
        state.torch.cuda.manual_seed_all(seed)


def _prompt_cache(state):
    cache = getattr(state, "prompt_cache", None)
    if cache is None:
        cache = OrderedDict()
        state.prompt_cache = cache
    return cache


def _cached_prompt(state, key):
    cache = _prompt_cache(state)
    prompt = cache.get(key)
    if prompt is not None:
        cache.move_to_end(key)
    return prompt


def _remember_prompt(state, key, prompt):
    cache = _prompt_cache(state)
    cache[key] = prompt
    cache.move_to_end(key)
    while len(cache) > PROMPT_CACHE_MAX:
        cache.popitem(last=False)


def _custom_prompt(state, ref_audio, ref_text):
    normalized_ref_text = None if ref_text is None else normalize_newlines(ref_text)
    digest = hashlib.sha256((normalized_ref_text or "").encode("utf-8")).hexdigest()
    key = ("ref", ref_audio, os.stat(ref_audio).st_mtime_ns, digest)
    prompt = _cached_prompt(state, key)
    if prompt is not None:
        return prompt
    prompt = state.model.create_voice_clone_prompt(
        ref_audio=ref_audio,
        ref_text=normalized_ref_text,
        preprocess_prompt=True,
    )
    prompt.ref_rms = TARGET_REF_RMS
    _remember_prompt(state, key, prompt)
    return prompt


def _save_anchor_prompt(prompt, anchor_path):
    os.makedirs(os.path.dirname(anchor_path), exist_ok=True)
    temp = "%s.part-%d-%s" % (anchor_path, os.getpid(), uuid.uuid4().hex)
    try:
        prompt.save(temp)
        os.replace(temp, anchor_path)
    except BaseException:
        discard(temp)
        raise


def _anchor_prompt(state, anchor_path, normalized_instruct, seed, language):
    if os.path.exists(anchor_path):
        key = ("anchor", anchor_path, os.stat(anchor_path).st_mtime_ns)
        prompt = _cached_prompt(state, key)
        if prompt is not None:
            return prompt
        prompt = state.prompt_class.load(anchor_path, map_location="cpu")
        prompt.ref_rms = TARGET_REF_RMS
        _remember_prompt(state, key, prompt)
        return prompt

    _apply_seed(state, seed)
    audio = state.model.generate(
        text=ANCHOR_TEXT,
        instruct=normalized_instruct,
        language=language,
        pad_duration=PAD_DURATION,
        fade_duration=FADE_DURATION,
    )
    anchor_samples = state.numpy.asarray(audio, dtype=state.numpy.float32).reshape(-1)
    prompt = state.model.create_voice_clone_prompt(
        ref_audio=(anchor_samples, SAMPLE_RATE),
        ref_text=ANCHOR_TEXT,
        preprocess_prompt=True,
    )
    prompt.ref_rms = TARGET_REF_RMS
    _save_anchor_prompt(prompt, anchor_path)
    key = ("anchor", anchor_path, os.stat(anchor_path).st_mtime_ns)
    _remember_prompt(state, key, prompt)
    return prompt


def render(
    state,
    text,
    instruct=None,
    ref_audio=None,
    ref_text=None,
    anchor_path=None,
    seed=None,
    language="en",
    speed=None,
):
    """Generates the one chunk this worker serves and returns its int16 PCM bytes."""
    text = normalize_newlines(text)
    if language is None:
        language = "en"
    speed_kwargs = {"speed": float(speed)} if speed is not None else {}
    if instruct is not None:
        normalized_instruct = normalize_newlines(instruct)
        if anchor_path is not None:
            prompt = _anchor_prompt(state, anchor_path, normalized_instruct, seed, language)
            _apply_seed(state, seed)
            audio = state.model.generate(
                text=text,
                voice_clone_prompt=prompt,
                language=language,
                pad_duration=PAD_DURATION,
                fade_duration=FADE_DURATION,
                **speed_kwargs,
            )
        else:
            _apply_seed(state, seed)
            audio = state.model.generate(
                text=text,
                instruct=normalized_instruct,
                language=language,
                pad_duration=PAD_DURATION,
                fade_duration=FADE_DURATION,
                **speed_kwargs,
            )
    else:
        prompt = _custom_prompt(state, ref_audio, ref_text)
        _apply_seed(state, seed)
        audio = state.model.generate(
            text=text,
            voice_clone_prompt=prompt,
            language=language,
            pad_duration=PAD_DURATION,
            fade_duration=FADE_DURATION,
            **speed_kwargs,
        )
    samples = state.numpy.asarray(audio, dtype=state.numpy.float32).reshape(-1)
    peak = float(state.numpy.max(state.numpy.abs(samples))) if samples.size else 0.0
    if peak > PEAK_LIMIT:
        samples = samples * (PEAK_LIMIT / peak)
    return (samples * 32767.0).astype(state.numpy.int16).tobytes()


def write_wav(path, pcm):
    """Writes the provider's one native format atomically and returns its frame count and frame rate."""
    temp = "%s.part-%d-%s" % (path, os.getpid(), uuid.uuid4().hex)
    try:
        with wave.open(temp, "wb") as output:
            output.setnchannels(1)
            output.setsampwidth(2)
            output.setframerate(SAMPLE_RATE)
            output.writeframes(pcm)
            frames, framerate = output.getnframes(), output.getframerate()
        os.replace(temp, path)
        return frames, framerate
    except BaseException:
        discard(temp)
        raise


def synthesize(protocol_stream, request, cancel_event=None):
    global _active_cancel_event
    if cancel_event is None:
        cancel_event = threading.Event()
    correlation_id = request["id"]
    invalid = invalid_request_field(request)
    if invalid is not None:
        protocol_stream.send(
            "error", correlation_id, category="invalid_request", message="invalid request: " + invalid
        )
        return
    speed = request.get("speed")
    if speed is not None and not _valid_speed(speed):
        protocol_stream.send(
            "error",
            correlation_id,
            category="invalid_request",
            message="invalid request: speed must be a factor in 0.85..1.25",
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

    if cancel_event.is_set():
        protocol_stream.send("cancelled", correlation_id)
        return

    previous_cancel_event = _active_cancel_event
    _active_cancel_event = cancel_event
    try:
        try:
            seed = request.get("seed")
            language = request.get("language") or "en"
            if _is_nonempty(request.get("instruct")):
                pcm = render(
                    state,
                    request["text"],
                    instruct=request["instruct"],
                    anchor_path=request.get("anchor_path"),
                    seed=seed,
                    language=language,
                    speed=speed,
                )
            else:
                pcm = render(
                    state,
                    request["text"],
                    ref_audio=request["ref_audio"],
                    ref_text=request["ref_text"],
                    seed=seed,
                    language=language,
                    speed=speed,
                )
        except GenerationCancelled:
            protocol_stream.send("cancelled", correlation_id)
            return
        except Exception as error:
            empty_cache()
            protocol_stream.send("error", correlation_id, category="synthesis", message=str(error))
            return
    finally:
        _active_cancel_event = previous_cancel_event

    if cancel_event.is_set():
        protocol_stream.send("cancelled", correlation_id)
        return

    dest = request["dest"]
    try:
        frames, framerate = write_wav(dest, pcm)
    except OSError as error:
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
    router = RequestRouter(OPS, lambda cancel_event: cancel_event.set())
    router.start()

    while True:
        line = router.requests.get()
        if line is None:
            return 0
        try:
            request = parse_request(line, OPS)
        except ProtocolError as error:
            # A protocol fault is not a per-chunk failure: answer once with no trusted id, then
            # stop serving so the application can restart the session.
            print("protocol error: %s" % error, file=sys.stderr)
            protocol_stream.send("error", "", message=str(error))
            return 2
        correlation_id = request["id"]
        cancel_event = threading.Event()
        if router.activate(correlation_id, cancel_event):
            cancel_event.set()
        try:
            synthesize(protocol_stream, request, cancel_event)
        except Exception as error:
            print("worker error: %r" % error, file=sys.stderr)
            protocol_stream.send("error", correlation_id, category="synthesis", message=str(error))
        finally:
            router.finish(correlation_id)


if __name__ == "__main__":
    if "--self-check" in sys.argv:
        try:
            self_check()
        except CudaUnavailable as unavailable:
            print("omnivoice worker self-check failed: %s" % unavailable, file=sys.stderr)
            sys.exit(1)
        sys.exit(0)
    if "--synth-check" in sys.argv:
        # One chunk on stdout, nothing else: the smoke parses the report as the runtime's own
        # measurement of this machine.
        arguments = synth_check_arguments(
            [argument for argument in sys.argv[1:] if argument != "--synth-check"]
        )
        try:
            synth_check(arguments)
        except CudaUnavailable as unavailable:
            print("omnivoice worker synth-check failed: %s" % unavailable, file=sys.stderr)
            sys.exit(1)
        except Exception as error:
            print("omnivoice worker synth-check failed: %s" % error, file=sys.stderr)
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
