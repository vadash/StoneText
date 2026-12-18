<#
.SYNOPSIS
    Worker runtime specs: the data build/bundle/rail/Plan.ps1 and Assembly.ps1 assemble.

.DESCRIPTION
    One record per worker runtime. The record carries everything that differs between the
    runtimes: the vendor cache, the worker source, the resolve commands, the owned patch, the
    native DLLs, and the manifest section content. The rail expands the placeholders and runs the
    same assembly steps for every record.

    Placeholders: {{ContextKey}} from the bundle context, {{Vendor}} for the runtime's cache
    vendor tree, {{ScratchVendor}} for the fresh scratch tree a resolve writes and the swap then
    moves into {{Vendor}}.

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
            NativeDlls                   = @('vcruntime140.dll', 'vcruntime140_1.dll')
            OptionalNativeDll            = 'msvcp140.dll'
            MissingNativeDllErrorMessage = 'embeddable runtime is missing'
            Manifest                     = @{
                SectionName  = 'interpreter'
                PackagesKey  = 'packages'
                StaticFields = [ordered]@{
                    distribution    = 'python-3.12.10-embed-amd64.zip'
                    version         = '3.12.10'
                    launchArguments = '-B -I -X utf8 worker.py'
                }
            }
        }

        # Fully pinned resolve: every wheel is installed --no-index from the download cache, so
        # this tree reproduces from the pins alone.
        @{
            Name                         = 'edge'
            VendorDir                    = '{{CacheVendor}}/edge'
            WorkerSource                 = 'workers/edge'
            SharedProtocol               = 'workers/shared/protocol.py'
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
            NativeDlls                   = @('vcruntime140.dll', 'vcruntime140_1.dll')
            OptionalNativeDll            = 'msvcp140.dll'
            MissingNativeDllErrorMessage = 'edge embeddable runtime is missing'
            Manifest                     = @{
                SectionName  = 'edge'
                StaticFields = [ordered]@{
                    provider        = 'edge'
                    distribution    = 'edge-tts==7.3.1'
                    outputFormat    = 'audio-24khz-96kbitrate-mono-mp3'
                    outputPatch     = 'build/patches/edge/select_96kbps_output.py'
                    launchArguments = '-B -I -X utf8 worker.py'
                }
            }
        }

        # Shared CUDA torch stack: omnivoice and stt pin the same torch/torchaudio cu128 wheels, so
        # staging them once under runtime/shared-cu128/packages keeps a single copy of the
        # multi-gigabyte torch tree in both the cache and the bundle. Packages only: no
        # interpreter, worker source, or manifest section of its own.
        @{
            Name                         = 'shared-cu128'
            PackagesOnly                 = $true
            VendorDir                    = '{{CacheVendor}}/shared-cu128'
            Resolve                      = @(
                @{
                    Arguments       = @('-m', 'pip', 'install', '--no-index', '--no-deps', '--find-links',
                        '{{Downloads}}', '--target', '{{ScratchVendor}}',
                        'torch==2.8.0+cu128', 'torchaudio==2.8.0+cu128')
                    DeadlineSeconds = 1800
                    LogName         = 'pip-shared-cu128'
                    ErrorMessage    = 'shared CUDA torch package resolution failed'
                    Message         = 'resolving shared CUDA torch packages into {{ScratchVendor}}'
                    TailLines       = 5
                }
            )
            DedupeDistInfos              = $true
            PackageCopy                  = @{
                ExcludeDirs     = @('__pycache__')
                RemoveAfterCopy = @()
            }
        }

        # CUDA-only TTS provider. torch and torchaudio come from the shared cu128 package tree;
        # the whole remaining closure is pinned in build/pip-omnivoice-requirements.txt and
        # installed --no-deps --no-index from the download cache, so it never shares the
        # analysis runtime's CPU torch. The provider ships upstream bytes, so it declares no
        # Patch.
        @{
            Name                         = 'omnivoice'
            VendorDir                    = '{{CacheVendor}}/omnivoice'
            Constraints                  = 'build/pip-omnivoice-requirements.txt'
            WorkerSource                 = 'workers/omnivoice'
            WorkerData                   = @('catalog.jsonl')
            SharedProtocol               = 'workers/shared/protocol.py'
            EmbedZip                     = '{{Downloads}}/python-3.12.10-embed-amd64.zip'
            PthLines                     = @('python312.zip', '.', 'packages', '../shared-cu128/packages', '../../workers/omnivoice')
            NativeDllSearchDirs          = @('{{SharedCu128}}')
            Resolve                      = @(
                @{
                    Arguments       = @('-m', 'pip', 'install', '--no-index', '--no-deps', '--find-links',
                        '{{Downloads}}', '--target', '{{ScratchVendor}}', '-r',
                        '{{Repo}}/build/pip-omnivoice-requirements.txt')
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
            NativeDlls                   = @('vcruntime140.dll', 'vcruntime140_1.dll')
            OptionalNativeDll            = 'msvcp140.dll'
            MissingNativeDllErrorMessage = 'omnivoice embeddable runtime is missing'
            Manifest                     = @{
                SectionName  = 'omnivoice'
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
            }
        }

        # CUDA-first speech-to-text: faster-whisper on ctranslate2 with float16 on the visible
        # device and int8 on CPU as the fallback, then pyannote speaker-diarization-3.1 on the
        # shared torch package tree. The remaining closure is pinned in
        # build/pip-stt-requirements.txt and installed --no-deps --no-index from the download
        # cache. It ships upstream bytes, so it declares no Patch.
        #
        # CTranslate2 loads cuBLAS lazily, so its own wheel cannot start a CUDA run on Windows
        # without the runtime DLLs beside it. They come from the vendored torch's lib folder,
        # the same wheel the diarizer runs on, so no version drifts between them.
        @{
            Name                         = 'stt'
            VendorDir                    = '{{CacheVendor}}/stt'
            Constraints                  = 'build/pip-stt-requirements.txt'
            WorkerSource                 = 'workers/stt'
            WorkerData                   = @('fixture.wav', 'fixture.m4a')
            SharedProtocol               = 'workers/shared/protocol.py'
            EmbedZip                     = '{{Downloads}}/python-3.12.10-embed-amd64.zip'
            PthLines                     = @('python312.zip', '.', 'packages', '../shared-cu128/packages', '../../workers/stt')
            NativeDllSearchDirs          = @('{{SharedCu128}}')
            Resolve                      = @(
                @{
                    # docopt ships as an sdist, and pip never forwards --find-links into its
                    # isolated build env, so it builds with the invoking interpreter, whose
                    # setuptools the build unit seeds from the same cache. Wheels are unaffected.
                    Arguments       = @('-m', 'pip', 'install', '--no-index', '--no-deps', '--no-build-isolation',
                        '--find-links', '{{Downloads}}',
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
                SourceDir   = '{{SharedCu128}}/torch/lib'
                Destination = '.'
                Names       = @('cublas64_12.dll', 'cublasLt64_12.dll', 'cudart64_12.dll')
            }
            NativeDlls                   = @('vcruntime140.dll', 'vcruntime140_1.dll',
                'cublas64_12.dll', 'cublasLt64_12.dll', 'cudart64_12.dll')
            OptionalNativeDll            = 'msvcp140.dll'
            MissingNativeDllErrorMessage = 'stt embeddable runtime is missing'
            Manifest                     = @{
                SectionName  = 'stt'
                StaticFields = [ordered]@{
                    provider            = 'stt'
                    distribution        = 'faster-whisper==1.2.1'
                    engine              = 'ctranslate2'
                    defaultModel        = 'large-v3-turbo'
                    model               = 'mobiuslabsgmbh/faster-whisper-large-v3-turbo'
                    modelRevision       = '0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf'
                    diarizationModel    = 'pyannote/speaker-diarization-3.1'
                    diarizationRevision = '84fd25912480287da0247647c3d2b4853cb3ee5d'
                    device              = 'cuda'
                    computeType         = 'float16'
                    fallbackDevice      = 'cpu'
                    fallbackCompute     = 'int8'
                    launchArguments     = '-B -I -X utf8 worker.py'
                }
            }
        }
    )
}
