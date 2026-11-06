<#
.SYNOPSIS
    Worker runtime specs: the data build/bundle/WorkerRuntimeRail.ps1 assembles.

.DESCRIPTION
    One record per worker runtime. The record carries everything that differs between the
    runtimes: the vendor cache, the worker source, the resolve commands, the owned patch, the
    compile set, the self-check, the native DLLs, and the manifest section content and labels.
    The rail expands the placeholders and runs the same assembly steps for every record.

    Placeholders: {{ContextKey}} from the bundle context, {{Vendor}} for the runtime's cache
    vendor tree, {{ScratchVendor}} for the fresh scratch tree a resolve writes and the swap then
    moves into {{Vendor}}, {{Pin:file}} for a pinned download's SHA-256.

    Adding a runtime means adding a record here. No assembly code lives in this file.
#>

function Get-WorkerRuntimeSpecs {
    return @(
        # booknlp==1.0.8 is resolved WITHOUT dependencies: its metadata requires tensorflow,
        # which would drag the TensorFlow/Keras stack into the offline bundle, and the worker
        # never imports tensorflow. setuptools<81 stays because booknlp imports pkg_resources.
        # Every resolved package is pinned by build/pip-booknlp-constraints.txt: the ranges
        # below left transitives free, which let preshed 3.0.14 (a broken release) into the
        # bundle and broke every spaCy model load (explosion/spaCy#14058).
        @{
            Name                         = 'booknlp'
            VendorDir                    = '{{CacheVendor}}/booknlp'
            Constraints                  = 'build/pip-booknlp-constraints.txt'
            WorkerSource                 = 'workers/booknlp'
            SharedProtocol               = 'workers/shared/protocol.py'
            GuardRelative                = 'booknlp'
            EmbedZip                     = '{{Downloads}}/python-3.12.10-embed-amd64.zip'
            PthLines                     = @('python312.zip', '.', 'packages', '../../workers/booknlp')
            Resolve                      = @(
                @{
                    Arguments       = @('-m', 'pip', 'install', '--target', '{{ScratchVendor}}',
                        '-c', '{{ConstraintsFile}}',
                        'spacy>=3.8,<3.9', 'syntok==1.4.4', 'torch==2.14.1', 'transformers==5.20.2',
                        'tokenizers==0.23.3', 'numpy==2.5.4', 'setuptools<81')
                    DeadlineSeconds = 3600
                    LogName         = 'pip-resolve'
                    ErrorMessage    = 'vendored package resolution failed'
                    Message         = 'resolving vendored packages into {{ScratchVendor}}'
                    TailLines       = 3
                }
                @{
                    Arguments       = @('-m', 'pip', 'install', '--no-deps', '--target', '{{ScratchVendor}}',
                        'booknlp==1.0.8', '{{Downloads}}/en_core_web_sm-3.8.0-py3-none-any.whl')
                    DeadlineSeconds = 900
                    LogName         = 'pip-booknlp'
                    ErrorMessage    = 'booknlp/spacy-model install failed'
                    TailLines       = 3
                }
            )
            DedupeDistInfos              = $true
            PackageCopy                  = @{
                ExcludeDirs     = @('__pycache__', 'en_core_web_sm-3.8.0.dist-info')
                RemoveAfterCopy = @('packages/en_core_web_sm')
            }
            Patch                        = @{
                Directory       = 'build/patches/booknlp'
                Module          = 'strict_load_position_ids'
                Source          = 'build/patches/booknlp/strict_load_position_ids.py'
                Targets         = @('booknlp/english/entity_tagger.py', 'booknlp/english/bert_qa.py',
                    'booknlp/english/litbank_coref.py')
                DeadlineSeconds = 600
                LogName         = 'patch'
                ErrorMessage    = 'owned compatibility patch failed'
                SuccessPrefix   = 'applied patches:'
            }
            Compile                      = @{
                Files           = @('{{Vendor}}/booknlp/english/entity_tagger.py',
                    '{{Vendor}}/booknlp/english/bert_qa.py',
                    '{{Vendor}}/booknlp/english/litbank_coref.py')
                DeadlineSeconds = 600
                LogName         = 'compile'
                ErrorMessage    = 'patched vendored files do not compile'
                SuccessMessage  = 'patched files compile'
            }
            PostChecks                   = @()
            NativeDlls                   = @('vcruntime140.dll', 'vcruntime140_1.dll')
            OptionalNativeDll            = 'msvcp140.dll'
            MissingNativeDllErrorMessage = 'embeddable runtime is missing'
            SelfContainmentProof         = $true
            Manifest                     = @{
                SectionName  = 'interpreter'
                PackagesKey  = 'packages'
                StaticFields = [ordered]@{
                    distribution    = 'python-3.12.10-embed-amd64.zip'
                    version         = '3.12.10'
                    sha256          = '{{Pin:python-3.12.10-embed-amd64.zip}}'
                    launchArguments = '-B -I -X utf8 worker.py'
                }
                Labels       = @{
                    PythonExe          = 'interpreter python.exe'
                    Pth                = 'interpreter ._pth (no import site)'
                    NativeDll          = 'native DLL {0}'
                    PackageRecord      = 'package RECORD: {0} {1}'
                    PatchedFile        = 'owned patched file {0}'
                    RecordSkip         = @('en_core_web_sm-3.8.0.dist-info')
                    MissingRecordError = 'vendored distribution {0} has no RECORD.'
                    MissingTargetError = 'patch target missing from the vendored tree: {0}'
                }
            }
        }

        # Fully pinned resolve: every wheel is hash-checked by the bundle pin loop and installed
        # --no-index from the download cache, so this tree reproduces from the pins alone.
        @{
            Name                         = 'edge'
            VendorDir                    = '{{CacheVendor}}/edge'
            WorkerSource                 = 'workers/edge'
            SharedProtocol               = 'workers/shared/protocol.py'
            GuardRelative                = 'edge_tts'
            EmbedZip                     = '{{Downloads}}/python-3.12.10-embed-amd64.zip'
            PthLines                     = @('python312.zip', '.', 'packages', '../../workers/edge')
            Resolve                      = @(
                @{
                    Arguments       = @('-m', 'pip', 'install', '--no-index', '--find-links', '{{Downloads}}',
                        '--target', '{{ScratchVendor}}', 'edge-tts==7.3.1', 'aiohttp==3.14.5',
                        'aiohappyeyeballs==2.7.1', 'aiosignal==1.4.0', 'attrs==26.1.0',
                        'certifi==2026.10.19', 'frozenlist==1.8.0', 'idna==3.20', 'multidict==7.1.0',
                        'propcache==0.5.4', 'tabulate==0.10.0', 'typing-extensions==4.16.0',
                        'yarl==1.25.1')
                    DeadlineSeconds = 900
                    LogName         = 'pip-edge'
                    ErrorMessage    = 'edge vendored package resolution failed'
                    Message         = 'resolving vendored edge packages into {{ScratchVendor}}'
                    TailLines       = 3
                }
            )
            DedupeDistInfos              = $false
            PackageCopy                  = @{
                ExcludeDirs     = @('__pycache__')
                RemoveAfterCopy = @()
            }
            Patch                        = @{
                Directory       = 'build/patches/edge'
                Module          = 'select_96kbps_output'
                Source          = 'build/patches/edge/select_96kbps_output.py'
                Targets         = @('edge_tts/communicate.py', 'edge_tts/constants.py')
                DeadlineSeconds = 300
                LogName         = 'patch-edge'
                ErrorMessage    = 'owned edge output-format patch failed'
                SuccessPrefix   = 'applied edge patches:'
            }
            Compile                      = @{
                Files           = @('{{Workers}}/worker.py', '{{Workers}}/protocol.py',
                    '{{Vendor}}/edge_tts/communicate.py', '{{Vendor}}/edge_tts/constants.py')
                DeadlineSeconds = 300
                LogName         = 'compile-edge'
                ErrorMessage    = 'patched edge files do not compile'
                SuccessMessage  = 'edge patched tree compiles: 4 files'
            }
            PostChecks                   = @(
                @{
                    Exe             = '{{Runtime}}/python.exe'
                    # -B: -I implies -E, so PYTHONDONTWRITEBYTECODE does not reach this child;
                    # without the flag the self-check writes __pycache__ into the staged tree.
                    Arguments       = @('-B', '-I', '-X', 'utf8', '{{Workers}}/worker.py', '--self-check')
                    DeadlineSeconds = 300
                    LogName         = 'edge-self-check'
                    ErrorMessage    = 'edge worker self-check failed'
                    EchoOutput      = $true
                }
            )
            NativeDlls                   = @('vcruntime140.dll', 'vcruntime140_1.dll')
            OptionalNativeDll            = 'msvcp140.dll'
            MissingNativeDllErrorMessage = 'edge embeddable runtime is missing'
            SelfContainmentProof         = $false
            Manifest                     = @{
                SectionName  = 'edge'
                PackagesKey  = 'edgePackages'
                StaticFields = [ordered]@{
                    provider        = 'edge'
                    distribution    = 'edge-tts==7.3.1'
                    outputFormat    = 'audio-24khz-96kbitrate-mono-mp3'
                    outputPatch     = 'build/patches/edge/select_96kbps_output.py'
                    launchArguments = '-B -I -X utf8 worker.py'
                }
                Labels       = @{
                    PythonExe          = 'edge interpreter python.exe'
                    Pth                = 'edge interpreter ._pth (no import site)'
                    NativeDll          = 'edge native DLL {0}'
                    PackageRecord      = 'edge package RECORD: {0} {1}'
                    PatchedFile        = 'edge owned patched file {0}'
                    RecordSkip         = @()
                    MissingRecordError = 'vendored edge distribution {0} has no RECORD.'
                    MissingTargetError = 'edge patch target missing from the vendored tree: {0}'
                }
            }
        }

        # CUDA-only TTS provider. torch and torchaudio come from the pinned cu128 index; the
        # whole package closure is pinned in build/pip-omnivoice-requirements.txt and installed
        # --no-index from the download cache. It owns its vendor tree, so it never shares the
        # analysis runtime's CPU torch. The provider ships upstream bytes, so it declares no
        # Patch; the worker self-check fails by name when torch sees no CUDA device.
        @{
            Name                         = 'omnivoice'
            VendorDir                    = '{{CacheVendor}}/omnivoice'
            WorkerSource                 = 'workers/omnivoice'
            WorkerData                   = @('catalog.jsonl')
            SharedProtocol               = 'workers/shared/protocol.py'
            GuardRelative                = 'omnivoice'
            EmbedZip                     = '{{Downloads}}/python-3.12.10-embed-amd64.zip'
            PthLines                     = @('python312.zip', '.', 'packages', '../../workers/omnivoice')
            Resolve                      = @(
                @{
                    Arguments       = @('-m', 'pip', 'install', '--no-index', '--find-links', '{{Downloads}}',
                        '--target', '{{ScratchVendor}}', '-r', '{{Repo}}/build/pip-omnivoice-requirements.txt')
                    DeadlineSeconds = 1800
                    LogName         = 'pip-omnivoice'
                    ErrorMessage    = 'omnivoice vendored package resolution failed'
                    Message         = 'resolving vendored omnivoice packages into {{ScratchVendor}}'
                    TailLines       = 5
                }
            )
            DedupeDistInfos              = $true
            PackageCopy                  = @{
                ExcludeDirs     = @('__pycache__')
                RemoveAfterCopy = @()
            }
            Compile                      = @{
                Files           = @('{{Workers}}/worker.py', '{{Workers}}/protocol.py')
                DeadlineSeconds = 300
                LogName         = 'compile-omnivoice'
                ErrorMessage    = 'omnivoice worker files do not compile'
                SuccessMessage  = 'omnivoice worker files compile'
            }
            PostChecks                   = @(
                @{
                    Exe             = '{{Runtime}}/python.exe'
                    # -B: -I implies -E, so PYTHONDONTWRITEBYTECODE does not reach this child.
                    Arguments       = @('-B', '-I', '-X', 'utf8', '{{Workers}}/worker.py', '--self-check')
                    DeadlineSeconds = 600
                    LogName         = 'omnivoice-self-check'
                    ErrorMessage    = 'omnivoice worker self-check failed'
                    EchoOutput      = $true
                }
            )
            NativeDlls                   = @('vcruntime140.dll', 'vcruntime140_1.dll')
            OptionalNativeDll            = 'msvcp140.dll'
            MissingNativeDllErrorMessage = 'omnivoice embeddable runtime is missing'
            SelfContainmentProof         = $false
            Manifest                     = @{
                SectionName  = 'omnivoice'
                PackagesKey  = 'omnivoicePackages'
                StaticFields = [ordered]@{
                    provider        = 'omnivoice'
                    distribution    = 'omnivoice==0.2.1'
                    torch           = '2.8.0+cu128'
                    torchaudio      = '2.8.0+cu128'
                    indexUrl        = 'https://download.pytorch.org/whl/cu128'
                    sampleRateHz    = '24000'
                    device          = 'cuda'
                    model           = 'k2-fsa/OmniVoice'
                    modelRevision   = 'c5fdb5ccb189668d56333f77ba2629f4cd7535f4'
                    launchArguments = '-B -I -X utf8 worker.py'
                }
                Labels       = @{
                    PythonExe          = 'omnivoice interpreter python.exe'
                    Pth                = 'omnivoice interpreter ._pth (no import site)'
                    NativeDll          = 'omnivoice native DLL {0}'
                    PackageRecord      = 'omnivoice package RECORD: {0} {1}'
                    PatchedFile        = 'omnivoice owned patched file {0}'
                    RecordSkip         = @()
                    MissingRecordError = 'vendored omnivoice distribution {0} has no RECORD.'
                    MissingTargetError = 'omnivoice patch target missing from the vendored tree: {0}'
                }
            }
        }

        # CUDA-first speech-to-text: faster-whisper on ctranslate2 with float16 on the visible
        # device and int8 on CPU as the fallback. The package closure is pinned in
        # build/pip-stt-requirements.txt and installed --no-index from the download cache. It
        # ships upstream bytes, so it declares no Patch; the self-check resolves both model
        # snapshots offline through HF_HOME beside the bundle's models directory.
        #
        # CTranslate2 loads cuBLAS lazily, so its own wheel cannot start a CUDA run on Windows
        # without the runtime DLLs beside it. They are hard-linked from the omnivoice runtime's
        # pinned torch wheel: same bytes, no second download, and no version drift between the
        # two CUDA consumers.
        @{
            Name                         = 'stt'
            VendorDir                    = '{{CacheVendor}}/stt'
            Constraints                  = 'build/pip-stt-requirements.txt'
            WorkerSource                 = 'workers/stt'
            WorkerData                   = @('fixture.wav', 'fixture.m4a')
            SharedProtocol               = 'workers/shared/protocol.py'
            GuardRelative                = 'faster_whisper'
            EmbedZip                     = '{{Downloads}}/python-3.12.10-embed-amd64.zip'
            PthLines                     = @('python312.zip', '.', 'packages', '../../workers/stt')
            Resolve                      = @(
                @{
                    Arguments       = @('-m', 'pip', 'install', '--no-index', '--find-links', '{{Downloads}}',
                        '--target', '{{ScratchVendor}}', '-r', '{{ConstraintsFile}}')
                    DeadlineSeconds = 900
                    LogName         = 'pip-stt'
                    ErrorMessage    = 'stt vendored package resolution failed'
                    Message         = 'resolving vendored stt packages into {{ScratchVendor}}'
                    TailLines       = 5
                }
            )
            DedupeDistInfos              = $true
            PackageCopy                  = @{
                ExcludeDirs     = @('__pycache__')
                RemoveAfterCopy = @()
            }
            CudaDlls                     = @{
                SourceDir   = '{{CacheVendor}}/omnivoice/torch/lib'
                Destination = '.'
                Names       = @('cublas64_12.dll', 'cublasLt64_12.dll', 'cudart64_12.dll')
            }
            Compile                      = @{
                Files           = @('{{Workers}}/worker.py', '{{Workers}}/protocol.py')
                DeadlineSeconds = 300
                LogName         = 'compile-stt'
                ErrorMessage    = 'stt worker files do not compile'
                SuccessMessage  = 'stt worker files compile'
            }
            PostChecks                   = @(
                @{
                    Exe             = '{{Runtime}}/python.exe'
                    # -B: -I implies -E, so PYTHONDONTWRITEBYTECODE does not reach this child.
                    Arguments       = @('-B', '-I', '-X', 'utf8', '{{Workers}}/worker.py', '--self-check')
                    DeadlineSeconds = 900
                    LogName         = 'stt-self-check'
                    ErrorMessage    = 'stt worker self-check failed'
                    EchoOutput      = $true
                }
            )
            NativeDlls                   = @('vcruntime140.dll', 'vcruntime140_1.dll',
                'cublas64_12.dll', 'cublasLt64_12.dll', 'cudart64_12.dll')
            OptionalNativeDll            = 'msvcp140.dll'
            MissingNativeDllErrorMessage = 'stt embeddable runtime is missing'
            SelfContainmentProof         = $false
            Manifest                     = @{
                SectionName  = 'stt'
                PackagesKey  = 'sttPackages'
                StaticFields = [ordered]@{
                    provider         = 'stt'
                    distribution     = 'faster-whisper==1.2.1'
                    engine           = 'ctranslate2'
                    defaultModel     = 'distil-small.en'
                    fallbackModel    = 'tiny'
                    device           = 'cuda'
                    computeType      = 'float16'
                    fallbackDevice   = 'cpu'
                    fallbackCompute  = 'int8'
                    modelRevision    = 'ef77d90526ccd62cde3808ee70626a01e5cf83e4'
                    fallbackRevision = 'd90ca5fe260221311c53c58e660288d3deb8d356'
                    launchArguments  = '-B -I -X utf8 worker.py'
                }
                Labels       = @{
                    PythonExe          = 'stt interpreter python.exe'
                    Pth                = 'stt interpreter ._pth (no import site)'
                    NativeDll          = 'stt native DLL {0}'
                    PackageRecord      = 'stt package RECORD: {0} {1}'
                    PatchedFile        = 'stt owned patched file {0}'
                    RecordSkip         = @()
                    MissingRecordError = 'vendored stt distribution {0} has no RECORD.'
                    MissingTargetError = 'stt patch target missing from the vendored tree: {0}'
                }
            }
        }
    )
}
