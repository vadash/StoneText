"""Bundle-local strict big-model analysis.

Input chapters: [{spine_index: int, text: str}] (see WorkerAssets.WriteInput); texts join on "\\n\\n".

Every asset loads from the application's own model tree; nothing is downloaded. The three big
checkpoints must exist before anything is imported; the Hugging Face cache is pointed inside the
bundle and forced offline before transformers is imported, so a missing snapshot is a hard
failure instead of a download. Model paths are passed with trailing forward slashes because
BookNLP derives file names with `model_file.split("/")[-1]`, which misparses backslashes.
"""

import ctypes
import json
import os
import time

CHECKPOINT_NAMES = [
    "entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model",
    "coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model",
    "speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model",
]

HF_REPOSITORIES = [
    ("google/bert_uncased_L-6_H-768_A-12", "c132ecc85d3d73b460b741cc50aa9ed18446c335"),
    ("google/bert_uncased_L-12_H-768_A-12", "cc478efa3482fefe275eb2733363db9713d499ef"),
]


class AnalysisError(Exception):
    pass


class AnalysisCancelled(Exception):
    pass


def _raise_if_cancelled(cancelled):
    if cancelled.is_set():
        raise AnalysisCancelled()


def write_json(path, payload):
    directory = os.path.dirname(path)
    if directory:
        os.makedirs(directory, exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as stream:
        json.dump(payload, stream, ensure_ascii=False)


def _require_asset(path, kind):
    if not os.path.isfile(path) or os.path.getsize(path) == 0:
        raise AnalysisError("missing %s asset: %s" % (kind, path))
    return path


def _require_directory(path, kind):
    if not os.path.isdir(path):
        raise AnalysisError("missing %s asset: %s" % (kind, path))
    return path


def peak_working_set_bytes():
    class PROCESS_MEMORY_COUNTERS(ctypes.Structure):
        _fields_ = [
            ("cb", ctypes.c_uint32),
            ("PageFaultCount", ctypes.c_uint32),
            ("PeakWorkingSetSize", ctypes.c_size_t),
            ("WorkingSetSize", ctypes.c_size_t),
            ("QuotaPeakPagedPoolUsage", ctypes.c_size_t),
            ("QuotaPagedPoolUsage", ctypes.c_size_t),
            ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
            ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
            ("PagefileUsage", ctypes.c_size_t),
            ("PeakPagefileUsage", ctypes.c_size_t),
        ]

    counters = PROCESS_MEMORY_COUNTERS()
    counters.cb = ctypes.sizeof(counters)
    # Explicit typing: without it the (HANDLE)-1 pseudo handle is read as a 32-bit -1 and
    # zero-extended on the call, which fails GetProcessMemoryInfo on x64 and reports 0.
    kernel32 = ctypes.windll.kernel32
    kernel32.GetCurrentProcess.restype = ctypes.c_void_p
    psapi = ctypes.windll.psapi
    psapi.GetProcessMemoryInfo.argtypes = [
        ctypes.c_void_p,
        ctypes.POINTER(PROCESS_MEMORY_COUNTERS),
        ctypes.c_uint32,
    ]
    psapi.GetProcessMemoryInfo.restype = ctypes.c_int
    if not psapi.GetProcessMemoryInfo(kernel32.GetCurrentProcess(), ctypes.byref(counters), counters.cb):
        return None
    return counters.PeakWorkingSetSize


def read_chapters(input_path):
    with open(input_path, encoding="utf-8") as stream:
        payload = json.load(stream)
    chapters = payload.get("chapters")
    if not isinstance(chapters, list) or not chapters:
        raise AnalysisError("analysis input has no chapters: %s" % input_path)
    return payload, chapters


def concatenated_text(chapters):
    # The single separator lives in exactly one place: the normalizer rebuilds offsets from the
    # same join, so the two must never drift.
    return "\n\n".join(chapter["text"] for chapter in chapters)


def run(input_path, output_dir, result_path, models_root, cancelled, progress=None):
    started = time.time()
    input_path = os.path.abspath(input_path)
    output_dir = os.path.abspath(output_dir)
    models_root = os.path.abspath(models_root)
    _raise_if_cancelled(cancelled)

    def report(percent, stage):
        if progress is not None:
            progress(percent, stage)

    big_dir = os.path.join(models_root, "booknlp", "big")
    _require_directory(big_dir, "checkpoint directory")
    for name in CHECKPOINT_NAMES:
        _require_asset(os.path.join(big_dir, name), "model checkpoint")
    hf_home = _require_directory(os.path.join(models_root, "huggingface"), "Hugging Face cache")
    spacy_model = _require_directory(os.path.join(models_root, "spacy", "en_core_web_sm"), "spaCy pipeline")

    # Offline flags must exist before transformers/huggingface_hub are imported anywhere.
    os.environ["HF_HOME"] = hf_home
    os.environ["HF_HUB_OFFLINE"] = "1"
    os.environ["TRANSFORMERS_OFFLINE"] = "1"
    os.environ["HF_DATASETS_OFFLINE"] = "1"

    payload, chapters = read_chapters(input_path)
    os.makedirs(output_dir, exist_ok=True)
    book_txt = os.path.join(output_dir, "book.txt")
    with open(book_txt, "w", encoding="utf-8", newline="") as stream:
        stream.write(concatenated_text(chapters))
    report(5, "input ready")
    _raise_if_cancelled(cancelled)

    from booknlp.booknlp import BookNLP

    report(10, "loading big models")
    model_path = os.path.join(big_dir, "").replace("\\", "/")  # trailing forward slash
    try:
        nlp = BookNLP("en", {
            "pipeline": "entity,coref,quote",
            "model": "big",
            "model_path": model_path,
            "spacy_model": spacy_model,
        })
    except Exception as error:
        raise AnalysisError(
            "could not load the BookNLP checkpoints from %s: the bundled assets are corrupt "
            "or incomplete and nothing was downloaded (%s)" % (big_dir, error)) from None
    _raise_if_cancelled(cancelled)
    report(40, "models loaded")
    report(45, "analyzing text")
    _raise_if_cancelled(cancelled)
    nlp.process(book_txt, output_dir, "book")
    _raise_if_cancelled(cancelled)
    report(90, "writing results")

    measurements = {
        "peak_working_set_bytes": peak_working_set_bytes(),
        "elapsed_seconds": round(time.time() - started, 3),
    }
    return measurements
