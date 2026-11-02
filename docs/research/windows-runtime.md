# Windows runtime — primary-source facts for the accepted stack

Evidence for [ADR-0001](../adr/0001-wpf-with-isolated-python-workers.md) and [issue #11](https://github.com/vadash/StoneText/issues/11). Records what a primary source says and what a measurement showed. Rejected alternatives and implementation status live in the ADR and the build records, not here.

Accepted stack: C# WPF on .NET 10 LTS with isolated CPython embeddable BookNLP/Edge workers. Record date 2026-10-21; extractions from documentation and metadata, not a working build.

[INFERENCE] marks design-level reasoning.

## Limits of this file

- **No clean-Windows playback proof exists.** WPF `MediaPlayer` codec coverage on a stock Windows 11 machine is not stated in the API documentation and has not been tested; documented API support is the only claim this file makes.
- **No RAM figure exists in first-party BookNLP source.** None of the sources, and no BookNLP code, states a memory minimum; any budget is the project's own and needs measurement.
- Licensing and redistribution review is out of scope (personal-use decision).

## GUI runtime: .NET 10 LTS + WPF, self-contained folder publish

- .NET 10 is an active LTS release; the 10.0.13 runtime patch was current as of 2026-10-21, supported until 2028-11-14 ([.NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)).
- `dotnet publish -r win-x64 --self-contained true` writes a publishing folder with a platform-specific executable, app dependencies, and the needed .NET runtime, so the target needs no preinstalled runtime; self-contained apps don't roll forward to newer patches and are larger ([application publishing](https://learn.microsoft.com/en-us/dotnet/core/deploying/)).
- **Folder publish, not single-file**: single-file self-contained apps with embedded native binaries extract to disk before start — on Windows under `%TEMP%/.net` ([single-file overview](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview/)). A folder publish runs in place with no extraction step.
- WPF is a Windows-only UI framework ([WPF overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/overview/)); the project uses `Microsoft.NET.Sdk.Desktop`, a Windows TFM (e.g. `net10.0-windows`), and `UseWPF=true` ([desktop SDK MSBuild properties](https://learn.microsoft.com/en-us/dotnet/core/project-sdk/msbuild-props-desktop)).
- No trimming size mitigation: trimming for WPF is disabled in the SDK because almost no WPF app runs after it; ReadyToRun remains for startup ([trimming incompatibilities](https://learn.microsoft.com/en-us/dotnet/core/deploying/trimming/incompatibilities)).
- The .NET Windows prerequisites page lists the Visual C++ Redistributable only for Windows 7 SP1/8.1/Server 2012 and as DLL-error remediation, with no Windows 10/11 entry ([.NET on Windows prerequisites](https://learn.microsoft.com/en-us/dotnet/core/install/windows)); the self-contained folder ships the runtime's native binaries alongside the app.

## Workers: CPython embeddable, vendored dependencies

- The embeddable package is CPython's application-local distribution, almost fully isolated from the user's system (environment variables, registry, installed packages). The stdlib is pre-compiled `.pyc` in a ZIP; **pip and the documentation are not included** — pip management is unsupported, third-party packages should be vendored ([Using Python on Windows §4.4](https://docs.python.org/3.12/using/windows.html#the-embeddable-package)).
- It does **not** include the Microsoft C Runtime — the application installer must provide it; the docs' detection rule is finding `ucrtbase.dll` in the system directory (same section).
- Isolation: with a `._pth` file present, all registry and environment variables are ignored, isolated mode is on, and `site` is not imported unless the file specifies `import site`; each path line may be absolute or relative to the file ([sys.path initialization](https://docs.python.org/3/library/sys_path_init.html)).
- **A copied dev venv is not a shippable runtime**: venvs are not movable or copyable — recreate at the target; scripts and `pyvenv.cfg` bind to absolute paths on the creating machine ([venv](https://docs.python.org/3/library/venv.html)). Dependencies are vendored at build time; **pip is never invoked at runtime**.
- Worker-side native DLLs: torch documents the Windows `ImportError: DLL load failed: The specified module could not be found` and instructs installing the VC++ redistributable manually ([PyTorch Windows FAQ](https://docs.pytorch.org/docs/2.14/notes/windows.html)); the embeddable adds the UCRT responsibility above. Both are declared bundle prerequisites.
- The Edge worker is an online API client with no local model assets; bundling does not make Edge synthesis offline (issue #11 requirement).
- Pins are exact-path: the C# runtime gate and the publish step verify pinned content at the pinned path only, so right-content-somewhere-else never satisfies a pin. A duplicate-version dist-info pip leaves behind is a known residual of vendoring.

## BookNLP big model (English) — exact asset inventory

Source: BookNLP at pinned commit `3d900fc2224e55960c3363826ae28539b77b4204` (2024-07-12, latest `main`). Sizes verified 2026-10-21 by HTTP HEAD `Content-Length` and HF/PyPI API metadata.

**Checkpoints** — three first-run downloads into `model_path` (`english_booknlp.py:55-73`, from `people.ischool.berkeley.edu/~dbamman/booknlp_models/`):

| Component | File | Bytes | Base BERT |
|---|---|---:|---|
| entity tagger | `entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model` | 311,346,637 | `L-6_H-768_A-12` |
| coref | `coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model` | 446,250,373 | `L-12_H-768_A-12` |
| speaker attribution | `speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model` | 438,641,129 | `L-12_H-768_A-12` |
| **Total** | | **1,196,238,139 B = 1.114 GiB** | |

**Hugging Face assets** pulled at first component init — each component pulls `BertTokenizer.from_pretrained` (`vocab.txt` only) and `BertModel.from_pretrained` (`config.json` + `pytorch_model.bin`), then overwrites the BERT weights from the checkpoint with `load_state_dict` (torch path only; no TF/Flax artifacts). Both repos lastModified 2021-05-19, license tag `apache-2.0` (HF API): `google/bert_uncased_L-6_H-768_A-12` — `pytorch_model.bin` 270,341,459 B, `config.json` 384 B, `vocab.txt` 231,508 B; `google/bert_uncased_L-12_H-768_A-12` — `pytorch_model.bin` 440,472,395 B, `config.json` 385 B, `vocab.txt` 231,508 B.

Coref and speaker derive the same L-12 repo id (strip rules in `tagger.py`, `speaker_attribution.py`, `litbank_coref.py:15-16`, `bert_coref_quote_pronouns.py` @ `3d900fc`) — fetched once into the HF cache. Torch-path HF cache total ≈ **711 MB**.

**Everything else:**

- spaCy `en_core_web_sm` is **not on PyPI**; installed from the `explosion/spacy-models` release wheel `en_core_web_sm-3.8.0-py3-none-any.whl` = **12,806,118 B** ([release 3.8.0](https://github.com/explosion/spacy-models/releases/tag/en_core_web_sm-3.8.0)).
- `booknlp` 1.0.8 wheel = 2,421,582 B (PyPI). Its declared `requires_dist` includes `tensorflow>=1.15`, which the package never imports — the shipped dependency set must be owned explicitly, not taken from `install_requires` as-is.
- Computed asset total ≈ **1.9 GB** (1.114 GiB checkpoints + ≈711 MB HF cache + ≈13 MB spaCy), a one-time cache shared by all books. Download-size arithmetic; on-disk/bundle size is **U** (not measured).
- Single-host supply risk: all 1.196 GB of checkpoints come from one Berkeley host (the repo's latest commit is a fix to that URL) — bundling the assets is an availability requirement, not only an offline one.

## Big model on CPU — documented behavior only

- **CPU is the default path.** Each NN component auto-selects `torch.device("cuda" if torch.cuda.is_available() else "cpu")` (`entity_tagger.py:11`, `bert_qa.py:14`, `bert_coref_quote_pronouns.py:28` @ `3d900fc`); `requires_dist` has no CUDA constraint. PyPI's torch win_amd64 wheels are CPU builds; CUDA wheels exist only on `download.pytorch.org` ([PyTorch Windows FAQ](https://docs.pytorch.org/docs/2.14/notes/windows.html), [transformers installation](https://huggingface.co/docs/transformers/en/installation)).
- README timings for *The Secret Garden* (99K tokens), big model ([README.md:14-28](https://github.com/booknlp/booknlp/blob/main/README.md)): CPU 2019 MacBook Pro **15.4 min**; CPU 10-core server **5.2 min**; GPU Titan RTX **2.2 min**. README positioning ("fit for GPUs and multi-core computers") is not a hardware minimum; the 10-core datapoint is the strongest CPU scaling signal (≈3× the laptop). Core-count/time and token-length scaling are undocumented (no formula, max book size, or OOM guidance).
- **Documented memory limits: none.** No RAM figure, minimum spec, memory knob, or max-document guidance exists in the repository at the pinned commit; any "minimum spec" is the project's own budget and needs measurement.
- **No internal parallelism**: no `multiprocessing`/`threading`/pool in the pipeline sources; one process, one book, sequentially. The only intra-process parallelism is torch's CPU intra-op pool (default all physical cores; BookNLP never sets `torch.set_num_threads`/`OMP_NUM_THREADS`).
- Internal batching is hard-coded: entity 32 sentences/batch (`entity_tagger.py:92`), speaker 32 quotes/batch (`speaker_attribution.py:74`), coref 128 sentences/batch with `MAX_PREVIOUS_MENTIONS = 20` (`bert_coref_quote_pronouns.py:657,371`).
- Big's accuracy gains are README-reported, never re-measured locally (B³ 89.9 vs 86.4; coref 79.0 vs 76.4; entity 90.0 vs 88.2).
- **Strict dependency ownership, no blanket non-strict shim** (issue #13): no blanket non-strict checkpoint loading that could hide model mismatches. The shipped set must load big's three checkpoints with strict `load_state_dict`; it is verified on the small model's checkpoints only, so big under it is an open verification item. Replacing the declared deps (dropping never-imported `tensorflow`) requires a resolution run.
- The only strict-loading gap is the obsolete non-persistent `bert.embeddings.position_ids` buffer; dropping exactly it keeps every real weight strict without `strict=False` (`build/patches/booknlp/strict_load_position_ids.py`).
- Windows launcher fact (source-verified): `model_file.split("/")[-1]` on a backslashed `model_path` returns the whole path → `HFValidationError`; pass `model_path` with trailing forward slashes (three components do this split independently, `english_booknlp.py` @ `3d900fc`).

## Direct preview playback (WPF)

- WPF ships `System.Windows.Media.MediaPlayer`: independent mode controls playback via `Open`/`Play`/`Pause`/`Stop` with `Position`/`Volume`, and audio-only use is supported — video output is optional ([MediaPlayer API](https://learn.microsoft.com/en-us/dotnet/api/system.windows.media.mediaplayer); [Multimedia overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/graphics-multimedia/multimedia-overview)).
- **U — no clean-Windows playback proof.** The API docs do not enumerate MP3/WAV codec coverage for a stock machine, and no playback probe was run. Direct preview playback is documented-API-supported; actual codec behavior on a clean Windows 11 target must be proven by the later smoke check before any support claim.

## Process containment primitives

**Named mutex (single instance):**

- Kernel named objects have one namespace per session plus a `Global\` namespace; per-session single-instance is the default, `Global\` reaches all sessions, and `SeCreateGlobalPrivilege` covers only file-mapping/symlink objects, not mutexes ([Kernel object namespaces](https://learn.microsoft.com/en-us/windows/win32/termserv/kernel-object-namespaces)).
- Detection is `CreateMutex` + `GetLastError() == ERROR_ALREADY_EXISTS`. A name matching an existing event/semaphore/waitable timer/job/file-mapping fails with `ERROR_INVALID_HANDLE`, so use a distinctive name ([CreateMutexW](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-createmutexw)).
- .NET `System.Threading.Mutex`: named system mutexes are visible system-wide, with `Global\`/`Local\` prefixes; by default not restricted to the creating user ([Mutex API](https://learn.microsoft.com/en-us/dotnet/api/system.threading.mutex)).
- Scope choice (per-session vs machine-wide) and the data-folder lock are issue #11 decisions; this file records only mechanism facts.

**Job object (worker kill-on-close):**

- By default a child created with `CreateProcess` joins its parent's job (breakaway flags can change this) ([Job Objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)).
- With `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`, closing the last job handle terminates all associated processes and destroys the job; `TerminateJobObject` is the explicit bulk terminate (same page).
- The association cannot be broken absent breakaway limits; nested jobs are supported since Windows 8 / Server 2012, which the Windows 11 target qualifies (same page).
- **[INFERENCE — design]**: the GUI creates a kill-on-close job, holds the handle for its lifetime, and spawns all workers into it; GUI death by any means closes the handle and the OS kills the workers. Pitfall: workers must not inherit duplicate job handles, or a survivor keeps the job alive.
