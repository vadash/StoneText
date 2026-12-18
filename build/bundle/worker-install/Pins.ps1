<#
.SYNOPSIS
    Returns the pinned worker artifacts keyed by pin name, in declared order.

.DESCRIPTION
    The one pin table. It answers by pin name, downloads nothing and writes nothing to the host.
    A pin carries the artifact name and its URL only: the build never hashes or sizes a download,
    so a mirror that rewrites an artifact cannot break a run.

.OUTPUT
    An ordered table of pin records keyed by name, in declared order.
#>
function Get-WorkerPins {
    $table = [ordered]@{}
    foreach ($pin in @(
            # --- Pinned artifacts: name and URL. ---
            @{ name = 'python-3.12.10-embed-amd64.zip'; url = 'https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip' }
            # get-pip.py is pinned by URL only: bootstrap.pypa.io rewrites it whenever pip
            # releases. It bootstraps only, and the pip it installs comes from the pinned wheel
            # below via --no-index --find-links, so its bytes never reach the bundle.
            @{ name = 'get-pip.py'; url = 'https://bootstrap.pypa.io/pip/get-pip.py' }
            @{ name = 'pip-26.2.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/3f/06/3e4420302363fbb71be3c7f35ce042f54bfca330e3e66b3a2e3c4cca579f/pip-26.2.2-py3-none-any.whl' }
            @{ name = 'en_core_web_sm-3.8.0-py3-none-any.whl'; url = 'https://github.com/explosion/spacy-models/releases/download/en_core_web_sm-3.8.0/en_core_web_sm-3.8.0-py3-none-any.whl' }
            @{ name = 'entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model'; url = 'http://people.ischool.berkeley.edu/~dbamman/booknlp_models/entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model' }
            @{ name = 'coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model'; url = 'http://people.ischool.berkeley.edu/~dbamman/booknlp_models/coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model' }
            @{ name = 'speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model'; url = 'http://people.ischool.berkeley.edu/~dbamman/booknlp_models/speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model' }
            @{ name = 'hf_L6_config.json'; url = 'https://huggingface.co/google/bert_uncased_L-6_H-768_A-12/resolve/main/config.json' }
            @{ name = 'hf_L6_vocab.txt'; url = 'https://huggingface.co/google/bert_uncased_L-6_H-768_A-12/resolve/main/vocab.txt' }
            @{ name = 'hf_L6_pytorch_model.bin'; url = 'https://huggingface.co/google/bert_uncased_L-6_H-768_A-12/resolve/main/pytorch_model.bin' }
            @{ name = 'hf_L12_config.json'; url = 'https://huggingface.co/google/bert_uncased_L-12_H-768_A-12/resolve/main/config.json' }
            @{ name = 'hf_L12_vocab.txt'; url = 'https://huggingface.co/google/bert_uncased_L-12_H-768_A-12/resolve/main/vocab.txt' }
            @{ name = 'hf_L12_pytorch_model.bin'; url = 'https://huggingface.co/google/bert_uncased_L-12_H-768_A-12/resolve/main/pytorch_model.bin' }
            # --- Edge worker bundle: pinned edge-tts and its full dependency closure (wheels only). ---
            @{ name = 'edge_tts-7.3.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/35/86/3b97d755992777d5a9ca0e45a8ec96cc9858b2d6dd8f65f3f688d60e8709/edge_tts-7.3.1-py3-none-any.whl' }
            @{ name = 'aiohttp-3.14.5-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/ae/ce/1f08114679d49655b30a6e0a29858375c94b82c1de1a0bd0a20c2fee8b02/aiohttp-3.14.5-cp312-cp312-win_amd64.whl' }
            @{ name = 'aiohappyeyeballs-2.7.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/71/43/1947f06babed6b3f1d7f38b0c767f52df66bfb2bc10b468c4a7de9eceff2/aiohappyeyeballs-2.7.1-py3-none-any.whl' }
            @{ name = 'aiosignal-1.4.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/fb/76/641ae371508676492379f16e2fa48f4e2c11741bd63c48be4b12a6b09cba/aiosignal-1.4.0-py3-none-any.whl' }
            @{ name = 'attrs-26.1.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/64/b4/17d4b0b2a2dc85a6df63d1157e028ed19f90d4cd97c36717afef2bc2f395/attrs-26.1.0-py3-none-any.whl' }
            @{ name = 'certifi-2026.10.19-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/c4/51/29046e48f693c54e5b7412216d447a1d8362c9653148d98c02cdf65fa733/certifi-2026.10.19-py3-none-any.whl' }
            @{ name = 'frozenlist-1.8.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/b8/af/38e51a553dd66eb064cdf193841f16f077585d4d28394c2fa6235cb41765/frozenlist-1.8.0-cp312-cp312-win_amd64.whl' }
            @{ name = 'idna-3.20-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/58/a2/bb081bab032533a855d44de1d56f8e8426114ff1ba5d1f07a438a0a654f8/idna-3.20-py3-none-any.whl' }
            @{ name = 'multidict-7.1.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/61/0a/11240e5e7d2e986e288f4a6090f569ad00225b7c2c513d4096b36643f9ab/multidict-7.1.0-cp312-cp312-win_amd64.whl' }
            @{ name = 'propcache-0.5.4-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/58/7b/6e8ef26f6d510a7916064fec68d55fcbfbdf7eb01e377480d66a122152d8/propcache-0.5.4-cp312-cp312-win_amd64.whl' }
            @{ name = 'tabulate-0.10.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/99/55/db07de81b5c630da5cbf5c7df646580ca26dfaefa593667fc6f2fe016d2e/tabulate-0.10.0-py3-none-any.whl' }
            @{ name = 'typing_extensions-4.16.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/49/d3/b8441a820a491ddfc024b0b0cf0393375b75ea13866d9c66727e54c2fc80/typing_extensions-4.16.0-py3-none-any.whl' }
            @{ name = 'yarl-1.25.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/bb/cc/51a7b4abf4ac593b8e7eb3794b28e5a35ae26eed8bc04787628d215af82f/yarl-1.25.1-cp312-cp312-win_amd64.whl' }
            # --- OmniVoice CUDA runtime: the pinned CUDA torch wheels and the full closure
            # (wheels only, Windows win_amd64, Python 3.12). torch and torchaudio come from the
            # pinned cu128 index; that index mirrors the pure-Python wheels it resolved, so every
            # entry here is the single downloader's source. idna and typing_extensions already
            # appear above at the same version, so they are not repeated.
            @{ name = 'torch-2.8.0+cu128-cp312-cp312-win_amd64.whl'; url = 'https://download-r2.pytorch.org/whl/cu128/torch-2.8.0%2Bcu128-cp312-cp312-win_amd64.whl' }
            @{ name = 'torchaudio-2.8.0+cu128-cp312-cp312-win_amd64.whl'; url = 'https://download-r2.pytorch.org/whl/cu128/torchaudio-2.8.0%2Bcu128-cp312-cp312-win_amd64.whl' }
            @{ name = 'omnivoice-0.2.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/63/68/862ac66ab83a28e43400c8bf608ac5f1d6d16a0b583540d8bd9d4297b663/omnivoice-0.2.1-py3-none-any.whl' }
            # --- OmniVoice model snapshot: every file the worker loads, pinned to one immutable
            # commit.
            @{ name = 'omni_config.json'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/config.json' }
            @{ name = 'omni_model.safetensors'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/model.safetensors' }
            @{ name = 'omni_tokenizer.json'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/tokenizer.json' }
            @{ name = 'omni_tokenizer_config.json'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/tokenizer_config.json' }
            @{ name = 'omni_chat_template.jinja'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/chat_template.jinja' }
            @{ name = 'omni_audio_tokenizer_config.json'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/audio_tokenizer/config.json' }
            @{ name = 'omni_audio_tokenizer_model.safetensors'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/audio_tokenizer/model.safetensors' }
            @{ name = 'omni_audio_tokenizer_preprocessor_config.json'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/audio_tokenizer/preprocessor_config.json' }
            # --- STT CPU runtime: faster-whisper and its exact dependency closure. ctranslate2
            # is the inference engine (no torch); every wheel is win_amd64 cp312 or pure Python.
            # Versions pinned to the current release of each package as of November 2026. idna,
            # typing_extensions, numpy, packaging, pyyaml, sympy, mpmath, tokenizers, anyio,
            # filelock, fsspec, h11, httpx2, httpcore2, click, hf_xet, tqdm, truststore, colorama
            # and protobuf already appear above at the same version, so they are not
            # repeated.
            @{ name = 'faster_whisper-1.2.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/05/99/49ee85903dee060d9f08297b4a342e5e0bcfca2f027a07b4ee0a38ab13f9/faster_whisper-1.2.1-py3-none-any.whl' }
            @{ name = 'ctranslate2-4.8.5-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/cb/84/6a2f815ca1f6f29c3f176902e4b9ddaf7a105e07a822d7740858f331e417/ctranslate2-4.8.5-cp312-cp312-win_amd64.whl' }
            @{ name = 'onnxruntime-1.31.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/45/b2/793b4051d8dc6acb379ead9b72050f0ffa283ca49a6904add2e218b83e2e/onnxruntime-1.31.1-cp312-cp312-win_amd64.whl' }
            # av 19 removed the metadata_errors argument faster-whisper's decode_audio passes;
            # 18.1.0 is the newest release that still carries it.
            @{ name = 'av-18.1.0-cp311-abi3-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/33/b4/76ba21e46704f632004276b85289a1582e95f5eff760436d6149875a1881/av-18.1.0-cp311-abi3-win_amd64.whl' }
            @{ name = 'flatbuffers-25.12.19-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/e8/2d/d2a548598be01649e2d46231d151a6c56d10b964d94043a335ae56ea2d92/flatbuffers-25.12.19-py2.py3-none-any.whl' }
            # --- STT diarization closure: pyannote.audio and everything its metadata resolves
            # into the stt runtime. wheel-only, so a bare resolver never needs an index.
            # huggingface_hub is pinned back to 0.25.2 for this runtime alone: pyannote.audio 3.x
            # still passes the removed use_auth_token keyword, and 0.25.2 is the last line whose
            # validator shim translates it into token. docopt has no wheel anywhere upstream, so
            # its sdist is pinned and pip builds it from the same --no-index find-links tree.
            @{ name = 'pyannote_audio-3.4.0-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/79/13/620c6f711b723653092fd063bfee82a6af5ea3a4d3c42efc53ce623a7f4d/pyannote_audio-3.4.0-py2.py3-none-any.whl' }
            @{ name = 'pyannote.core-5.0.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/84/c4/370bc8ba66815a5832ece753a1009388bb07ea353d21c83f2d5a1a436f2c/pyannote.core-5.0.0-py3-none-any.whl' }
            @{ name = 'pyannote.database-5.1.3-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/a1/64/92d51a3a05615ba58be8ba62a43f9f9f952d9f3646f7e4fb7826e5a3a24e/pyannote.database-5.1.3-py3-none-any.whl' }
            @{ name = 'pyannote.metrics-3.2.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/6c/7d/035b370ab834b30e849fe9cd092b7bd7f321fcc4a2c56b84e96476b7ede5/pyannote.metrics-3.2.1-py3-none-any.whl' }
            @{ name = 'pyannote.pipeline-3.0.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/83/42/1bf7cbf061ed05c580bfb63bffdd3f3474cbd5c02bee4fac518eea9e9d9e/pyannote.pipeline-3.0.1-py3-none-any.whl' }
            @{ name = 'asteroid_filterbanks-0.4.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/c5/7c/83ff6046176a675e6a1e8aeefed8892cd97fe7c46af93cc540d1b24b8323/asteroid_filterbanks-0.4.0-py3-none-any.whl' }
            @{ name = 'einops-0.8.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/87/62/9773de14fe6c45c23649e98b83231fffd7b9892b6cf863251dc2afa73643/einops-0.8.1-py3-none-any.whl' }
            @{ name = 'lightning-2.6.6-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/12/43/7da7fe42f254ce57777d1a86eece3f86d1b3329fc568d48e2bc16c8b7ebc/lightning-2.6.6-py3-none-any.whl' }
            @{ name = 'pytorch_lightning-2.6.6-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/4f/cf/ba8e4cc1b982ff6dc6f9fdef0e4074605438b82640f6270888a10e7e42c3/pytorch_lightning-2.6.6-py3-none-any.whl' }
            @{ name = 'lightning_utilities-0.15.3-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/25/f4/ead6e0e37209b07c9baa3e984ccdb0348ca370b77cea3aaea8ddbb097e00/lightning_utilities-0.15.3-py3-none-any.whl' }
            @{ name = 'omegaconf-2.4.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/4f/bd/0d9f8247b0819385213d09564eda5c52d3673313c2414d51f72883ec24cd/omegaconf-2.4.0-py3-none-any.whl' }
            @{ name = 'pytorch_metric_learning-2.9.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/46/7d/73ef5052f57b7720cad00e16598db3592a5ef4826745ffca67a2f085d4dc/pytorch_metric_learning-2.9.0-py3-none-any.whl' }
            @{ name = 'torch_audiomentations-0.12.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/21/9d/1ee04f49c15d2d632f6f7102061d7c07652858e6d91b58a091531034e84f/torch_audiomentations-0.12.0-py3-none-any.whl' }
            @{ name = 'torch_pitch_shift-1.2.5-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/27/4c/96ac2a09efb56cc3c41fb3ce9b6f4d8c0604499f7481d4a13a7b03e21382/torch_pitch_shift-1.2.5-py3-none-any.whl' }
            @{ name = 'torchmetrics-1.9.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/c3/a2/c7f6ebf546f8f644edf0f999aa98ece106986a77a7b922316bf6414ff825/torchmetrics-1.9.0-py3-none-any.whl' }
            @{ name = 'speechbrain-1.1.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/38/c7/e66ed19df444c56a9c6176c153b4b373803384651b455d38ee9fef97db62/speechbrain-1.1.2-py3-none-any.whl' }
            @{ name = 'hyperpyyaml-1.2.3-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/7d/a5/98e20cc4365e293dfc1382e2f8dbf44b1cb14d75658ab5147cb0d6d8718e/hyperpyyaml-1.2.3-py3-none-any.whl' }
            @{ name = 'ruamel_yaml-0.18.17-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/af/fe/b6045c782f1fd1ae317d2a6ca1884857ce5c20f59befe6ab25a8603c43a7/ruamel_yaml-0.18.17-py3-none-any.whl' }
            @{ name = 'ruamel_yaml_clib-0.2.15-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/b3/e5/8925a4208f131b218f9a7e459c0d6fcac8324ae35da269cb437894576366/ruamel_yaml_clib-0.2.15-cp312-cp312-win_amd64.whl' }
            @{ name = 'semver-3.1.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/ab/60/27e29790ff15ea0a485b8dc200d514328294f956e4abc3d43d88c0b5338d/semver-3.1.2-py3-none-any.whl' }
            @{ name = 'sentencepiece-0.2.3-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/b5/78/47be22c27976afed9f88cb9bcdb225abb37991c1ff442a9234e64e7a3d23/sentencepiece-0.2.3-cp312-cp312-win_amd64.whl' }
            @{ name = 'julius-0.2.8-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/86/43/efdb0bcb07c47826fa55857cec0deb743f74cd83b6ba5ec9e413505a72e6/julius-0.2.8-py3-none-any.whl' }
            @{ name = 'primePy-1.3-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/74/c1/bb7e334135859c3a92ec399bc89293ea73f28e815e35b43929c8db6af030/primePy-1.3-py3-none-any.whl' }
            @{ name = 'sortedcontainers-2.4.0-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/32/46/9cb0e58b2deb7f82b84065f37f3bffeb12413f947f9388e4cac22c4621ce/sortedcontainers-2.4.0-py2.py3-none-any.whl' }
            @{ name = 'optuna-3.6.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/15/da/68883911855d8b4d521f9a370e4e6aab8232b91c1d8d5a8348c4680c6642/optuna-3.6.1-py3-none-any.whl' }
            @{ name = 'alembic-1.16.5-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/39/4a/4c61d4c84cfd9befb6fa08a702535b27b21fff08c946bc2f6139decbf7f7/alembic-1.16.5-py3-none-any.whl' }
            @{ name = 'mako-1.4.3-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/6d/a0/053d6af3e8f871e0073b4a36732d9e65be77a72e5434c31b94f6af78a6bb/mako-1.4.3-py3-none-any.whl' }
            @{ name = 'sqlalchemy-2.1.9-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/56/cf/5aeba3a21cd38c3395b1f1b5a8d09f4facffc0e039d599a12d191950f693/sqlalchemy-2.1.9-cp312-cp312-win_amd64.whl' }
            @{ name = 'colorlog-6.9.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/e3/51/9b208e85196941db2f0654ad0357ca6388ab3ed67efdbfc799f35d1f83aa/colorlog-6.9.0-py3-none-any.whl' }
            @{ name = 'docopt-0.6.2.tar.gz'; url = 'https://files.pythonhosted.org/packages/a2/55/8f8cab2afd404cf578136ef2cc5dfb50baa1761b68c9da1fb1e4eed343c9/docopt-0.6.2.tar.gz' }
            @{ name = 'matplotlib-3.11.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/e5/2f/a58a4443a4d052a4ea77557478336aefc26c7981f6408d37adba763aa758/matplotlib-3.11.0-cp312-cp312-win_amd64.whl' }
            @{ name = 'contourpy-1.3.3-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/19/e8/6026ed58a64563186a9ee3f29f41261fd1828f527dd93d33b60feca63352/contourpy-1.3.3-cp312-cp312-win_amd64.whl' }
            @{ name = 'cycler-0.12.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/e7/05/c19819d5e3d95294a6f5947fb9b9629efb316b96de511b418c53d245aae6/cycler-0.12.1-py3-none-any.whl' }
            @{ name = 'fonttools-4.60.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/88/8f/a55b5550cd33cd1028601df41acd057d4be20efa5c958f417b0c0613924d/fonttools-4.60.1-cp312-cp312-win_amd64.whl' }
            @{ name = 'kiwisolver-1.4.9-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/a0/41/85d82b0291db7504da3c2defe35c9a8a5c9803a730f297bd823d11d5fb77/kiwisolver-1.4.9-cp312-cp312-win_amd64.whl' }
            @{ name = 'pyparsing-3.2.5-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/10/5e/1aa9a93198c6b64513c9d7752de7422c06402de6600a8767da1524f9570b/pyparsing-3.2.5-py3-none-any.whl' }
            @{ name = 'huggingface_hub-0.25.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/64/09/a535946bf2dc88e61341f39dc507530411bb3ea4eac493e5ec833e8f35bd/huggingface_hub-0.25.2-py3-none-any.whl' }
            # --- STT model snapshots: the faster-whisper large-v3-turbo snapshot the worker
            # loads by its bundled alias, and pyannote speaker-diarization-3.1 with the
            # segmentation and embedding snapshots its config names. Each is pinned to one
            # immutable commit; model.bin and pytorch_model.bin are the LFS object content.
            # The turbo repo was renamed to dropbox-dash on the Hub; the old mobiuslabsgmbh path
            # redirects to it, which keeps the URL on the alias faster-whisper resolves offline.
            @{ name = 'stt_turbo_config.json'; url = 'https://huggingface.co/mobiuslabsgmbh/faster-whisper-large-v3-turbo/resolve/0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf/config.json' }
            @{ name = 'stt_turbo_model.bin'; url = 'https://huggingface.co/mobiuslabsgmbh/faster-whisper-large-v3-turbo/resolve/0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf/model.bin' }
            @{ name = 'stt_turbo_preprocessor_config.json'; url = 'https://huggingface.co/mobiuslabsgmbh/faster-whisper-large-v3-turbo/resolve/0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf/preprocessor_config.json' }
            @{ name = 'stt_turbo_tokenizer.json'; url = 'https://huggingface.co/mobiuslabsgmbh/faster-whisper-large-v3-turbo/resolve/0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf/tokenizer.json' }
            @{ name = 'stt_turbo_vocabulary.json'; url = 'https://huggingface.co/mobiuslabsgmbh/faster-whisper-large-v3-turbo/resolve/0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf/vocabulary.json' }
            # The two pyannote repos are gated: auth = 'huggingface' makes the downloader send
            # the user's build-time HF_TOKEN, which is never written to the cache or a log. The
            # user must have accepted the pyannote terms for the token to resolve them.
            @{ name = 'stt_diarization_config.yaml'; url = 'https://huggingface.co/pyannote/speaker-diarization-3.1/resolve/84fd25912480287da0247647c3d2b4853cb3ee5d/config.yaml'; auth = 'huggingface' }
            @{ name = 'stt_segmentation_config.yaml'; url = 'https://huggingface.co/pyannote/segmentation-3.0/resolve/e66f3d3b9eb0873085418a7b813d3b369bf160bb/config.yaml'; auth = 'huggingface' }
            @{ name = 'stt_segmentation_model.bin'; url = 'https://huggingface.co/pyannote/segmentation-3.0/resolve/e66f3d3b9eb0873085418a7b813d3b369bf160bb/pytorch_model.bin'; auth = 'huggingface' }
            @{ name = 'stt_embedding_config.yaml'; url = 'https://huggingface.co/pyannote/wespeaker-voxceleb-resnet34-LM/resolve/837717ddb9ff5507820346191109dc79c958d614/config.yaml' }
            @{ name = 'stt_embedding_model.bin'; url = 'https://huggingface.co/pyannote/wespeaker-voxceleb-resnet34-LM/resolve/837717ddb9ff5507820346191109dc79c958d614/pytorch_model.bin' }
            @{ name = 'sympy-1.14.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/a2/09/77d55d46fd61b4a135c444fc97158ef34a095e5681d0a6c10b75bf356191/sympy-1.14.0-py3-none-any.whl' }
            @{ name = 'mpmath-1.3.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/43/e3/7d92a15f894aa0c9c4b49b8ee9ac9850d6e63b03c9c32c0367a13ae62209/mpmath-1.3.0-py3-none-any.whl' }
            @{ name = 'transformers-5.22.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/75/75/47ebe0e2f1b04a180000e3a49ebdf4669dbab0c63489bcecf7855c26e4f4/transformers-5.22.1-py3-none-any.whl' }
            @{ name = 'huggingface_hub-2.4.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/d4/55/ff47f1b082ecf5f43f4bc1e3b932d68eead171dabbbd1a92666c686301d7/huggingface_hub-2.4.0-py3-none-any.whl' }
            @{ name = 'click-8.5.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/58/50/6c0d534c5f134586a8e1ba4e330569e32f057e33372ae556463212fb4cd3/click-8.5.0-py3-none-any.whl' }
            @{ name = 'hf_xet-1.8.0-cp38-abi3-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/97/4d/2c76a992b370ff77d0b5219275779f8c9a7dabb8ee649deb265dfed84d0f/hf_xet-1.8.0-cp38-abi3-win_amd64.whl' }
            @{ name = 'httpx2-2.16.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/7b/3d/2e4bc4fd1ef9770871669adb348d612a6e4786b303a23f9935b81c48dd60/httpx2-2.16.0-py3-none-any.whl' }
            @{ name = 'httpcore2-2.16.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/af/c2/ce417c397afa5181f0e3c6ff01a4d01639414e1adef08730d97571297151/httpcore2-2.16.0-py3-none-any.whl' }
            @{ name = 'tokenizers-0.23.3-cp310-abi3-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/d1/6c/24f074c9a0efb98e61b20aafe6b2641922d5db24e447d5d6daffd9e17555/tokenizers-0.23.3-cp310-abi3-win_amd64.whl' }
            @{ name = 'anyio-4.15.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/12/b8/4bd346e22b28902df4d651910f5242c28d84e4a5c2435ca5c3f797ed7e2e/anyio-4.15.1-py3-none-any.whl' }
            @{ name = 'filelock-4.2.6-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b7/8d/3f849fcb79359259737bc2d8ddcaee6149ffb773239a260c9ff20179736f/filelock-4.2.6-py3-none-any.whl' }
            @{ name = 'fsspec-2026.9.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/6c/c0/a98505f18594f1bce828bb159cec0fcf9860562f1a2c85913409fc8f3d9e/fsspec-2026.9.0-py3-none-any.whl' }
            @{ name = 'h11-0.16.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/04/4b/29cac41a4d98d144bf5f6d33995617b185d14b22401f75ca86f384e87ff1/h11-0.16.0-py3-none-any.whl' }
            @{ name = 'numpy-2.5.4-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/12/33/fefe62073dc8acfd0f2b9ed7c003af2f50aa61555e113e6db02b8f79f145/numpy-2.5.4-cp312-cp312-win_amd64.whl' }
            @{ name = 'packaging-26.3-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/63/34/ba1c580383c9eada3711951fef0795c80b829a078d72188184bcab9dd527/packaging-26.3-py3-none-any.whl' }
            @{ name = 'pyyaml-6.0.3-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/86/bf/899e81e4cce32febab4fb42bb97dcdf66bc135272882d1987881a4b519e9/pyyaml-6.0.3-cp312-cp312-win_amd64.whl' }
            @{ name = 'regex-2026.9.29-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/93/19/489bc8db91196381c935752df01ba3f607140daece33b78d88573f028e64/regex-2026.9.29-cp312-cp312-win_amd64.whl' }
            @{ name = 'safetensors-0.8.0-cp310-abi3-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/1b/6d/3fba214c1e5e0f69991677ec3bc17023f0421776975e1de0c682dca475e2/safetensors-0.8.0-cp310-abi3-win_amd64.whl' }
            @{ name = 'tqdm-4.70.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/a7/03/921a3d3c75785aca9ebfbfcabfbc3a1be12e2ab5265deb026d55a5a3f83e/tqdm-4.70.1-py3-none-any.whl' }
            @{ name = 'truststore-0.10.5-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/51/e9/3a7820be2bb0fe53b6bc9c3be26d3d1158004e4c3ab953aa6840b955b1e9/truststore-0.10.5-py3-none-any.whl' }
            @{ name = 'accelerate-1.15.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/8a/4c/34f0450479d01195027260da68d8a3880683f1640c3ca5adf64acb3185f1/accelerate-1.15.0-py3-none-any.whl' }
            @{ name = 'colorama-0.4.6-py2.py3-none-any.whl'; url = 'https://download.pytorch.org/whl/colorama-0.4.6-py2.py3-none-any.whl' }
            @{ name = 'gradio-6.31.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/17/03/c1fdcfe84d1dce2a75921654e7b2075b251f7d48904d2b6006a2556a16b5/gradio-6.31.0-py3-none-any.whl' }
            @{ name = 'gradio_client-2.7.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b5/56/ce1104ac287709af37628c4bd3b24f0e78c925facda3dc8915d10b787846/gradio_client-2.7.2-py3-none-any.whl' }
            @{ name = 'fastapi-0.162.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b4/4f/3f2c25c9b43970b5e9a08beb5e04776247edea684ddc0930f4f02f0bb6cb/fastapi-0.162.0-py3-none-any.whl' }
            @{ name = 'groovy-0.1.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/28/27/3d6dcadc8a3214d8522c1e7f6a19554e33659be44546d44a2f7572ac7d2a/groovy-0.1.2-py3-none-any.whl' }
            @{ name = 'hf_gradio-0.4.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/30/2d/afff2ee87e75d8eb85c92bb8cf0e15b05c23c2ebd8fd8dec781d8601ed7f/hf_gradio-0.4.1-py3-none-any.whl' }
            @{ name = 'httpx-0.28.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/2a/39/e50c7c3a983047577ee07d2a9e53faf5a69493943ec3f6a384bdc792deb2/httpx-0.28.1-py3-none-any.whl' }
            @{ name = 'httpcore-1.0.9-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/7e/f5/f66802a942d491edb555dd61e3a9961140fd64c90bce1eafd741609d334d/httpcore-1.0.9-py3-none-any.whl' }
            @{ name = 'jinja2-3.1.6-py3-none-any.whl'; url = 'https://download.pytorch.org/whl/jinja2-3.1.6-py3-none-any.whl' }
            @{ name = 'markupsafe-3.0.4-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/3f/bf/62495e180b7000aaf30000fff849e933f74264638057176cf46852500adc/markupsafe-3.0.4-cp312-cp312-win_amd64.whl' }
            @{ name = 'orjson-3.13.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/58/9d/a1ca7321eeafd7d72e174cdc388cc96301f41516d863e7b1f64f0a1735be/orjson-3.13.0-cp312-cp312-win_amd64.whl' }
            @{ name = 'pandas-3.1.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/10/72/06aefff8fe5efc5e1ca8bfb2695b648a435358f6dc224d4e40159314181a/pandas-3.1.0-cp312-cp312-win_amd64.whl' }
            @{ name = 'pillow-12.3.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/45/89/da2f7971a317f83d807fdd4065c0af40208e59e692cc43d315a71a0e96d1/pillow-12.3.0-cp312-cp312-win_amd64.whl' }
            @{ name = 'pydantic-2.14.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/97/01/c71a71258b58659c72504e5fd65b451f6e36e34dc931d0b237ded213c814/pydantic-2.14.2-py3-none-any.whl' }
            @{ name = 'pydantic_core-2.50.2-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/b4/fb/679144362d7e5162519d9f6631ec982521417de3196351c6c56485f5b29f/pydantic_core-2.50.2-cp312-cp312-win_amd64.whl' }
            @{ name = 'pydub-0.25.1-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/a6/53/d78dc063216e62fc55f6b2eebb447f6a4b0a59f55c8406376f76bf959b08/pydub-0.25.1-py2.py3-none-any.whl' }
            @{ name = 'python_multipart-0.0.33-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/dd/1b/6b1b4164ec734cac911460ab599bfbe46afedd42c5c9627fe4235942c314/python_multipart-0.0.33-py3-none-any.whl' }
            @{ name = 'safehttpx-0.1.7-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/2e/a3/0f0b7d78e2f1eb9e8e1afbff1d2bff8d60144aee17aca51c065b516743dd/safehttpx-0.1.7-py3-none-any.whl' }
            @{ name = 'semantic_version-2.10.0-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/6a/23/8146aad7d88f4fcb3a6218f41a60f6c2d4e3a72de72da1825dc7c8f7877c/semantic_version-2.10.0-py2.py3-none-any.whl' }
            @{ name = 'starlette-1.10.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/88/2e/947cfe02def9371c07cd5bf5b6b61c829e9aecb9904db02a66cfafbc1eec/starlette-1.10.0-py3-none-any.whl' }
            @{ name = 'tomlkit-0.14.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b5/11/87d6d29fb5d237229d67973a6c9e06e048f01cf4994dee194ab0ea841814/tomlkit-0.14.0-py3-none-any.whl' }
            @{ name = 'typer-0.27.3-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/07/ea/2e31b67051e91a133189e9c000c222502ddc6969856416de0d095de4c0b0/typer-0.27.3-py3-none-any.whl' }
            @{ name = 'annotated_doc-0.0.5-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/3e/30/e900b21425a860e195f32e37657aa1f7c7f2b1bfb26f03ca209b90933c06/annotated_doc-0.0.5-py3-none-any.whl' }
            @{ name = 'annotated_types-0.8.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/99/91/8acff4f5e50511b911bbccb72b8628a49c68ce14148cd9f6431094859a90/annotated_types-0.8.0-py3-none-any.whl' }
            @{ name = 'brotli-1.2.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/3e/82/b7f6c56393f2224ff4108cf1cc255921be1c0ae5962163edbe367c8a55bc/brotli-1.2.1-cp312-cp312-win_amd64.whl' }
            @{ name = 'opentelemetry_api-1.45.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/a9/2d/610db864d7513158cebb8f36cc88e67e73bd6c7aa1905ef18d89e1281c81/opentelemetry_api-1.45.2-py3-none-any.whl' }
            @{ name = 'python_dateutil-3.0.0-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/5a/17/cebee01d1c0c1441174cf0456ddc91b280d79acb65340c05e41d77866ee8/python_dateutil-3.0.0-py2.py3-none-any.whl' }
            @{ name = 'pytz-2026.6-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b6/25/564f3fc5b70c1398d706c51f2b1470d0ea0b1b2f96fee67877b6f5bdf3b6/pytz-2026.6-py2.py3-none-any.whl' }
            @{ name = 'rich-15.0.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/82/3b/64d4899d73f91ba49a8c18a8ff3f0ea8f1c1d75481760df8c68ef5235bf5/rich-15.0.0-py3-none-any.whl' }
            @{ name = 'pygments-2.21.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/71/46/17f022dd3e953bf20a04a028a21ec746d942f8d2af30fa0f124fa0e6a684/pygments-2.21.0-py3-none-any.whl' }
            @{ name = 'markdown_it_py-4.2.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b3/81/4da04ced5a082363ecfa159c010d200ecbd959ae410c10c0264a38cac0f5/markdown_it_py-4.2.0-py3-none-any.whl' }
            @{ name = 'mdurl-0.1.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b3/38/89ba8ad64ae25be8de66a6d463314cf1eb366222074cfda9ee839c56a4b4/mdurl-0.1.2-py3-none-any.whl' }
            @{ name = 'shellingham-1.5.4-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/e0/f9/0595336914c5619e5f28a1fb793285925a8cd4b432c9da0a987836c7f822/shellingham-1.5.4-py2.py3-none-any.whl' }
            @{ name = 'six-1.17.0-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b7/ce/149a00dd41f10bc29e5921b496af8b574d8413afcd5e30dfa0ed46c2cc5e/six-1.17.0-py2.py3-none-any.whl' }
            @{ name = 'typing_inspection-0.4.4-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/67/81/4add07e5172b7ac40d8ed5ff580409a7801a4fe26d529bdd915401dabfbe/typing_inspection-0.4.4-py3-none-any.whl' }
            @{ name = 'uvicorn-0.54.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/38/0c/b54a4fdd7f90a3af8b02ebc9ce6712c2c208b7926a2f7bad95c33ebbe943/uvicorn-0.54.0-py3-none-any.whl' }
            @{ name = 'certifi-2026.10.23-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/32/d1/a3652fe2c19134d0d15922177821d863cbd7e842d53a21bbe7e8e3a1b5ac/certifi-2026.10.23-py3-none-any.whl' }
            @{ name = 'librosa-1.0.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/96/14/0b2e4cc8017796dc8f69de740708601832c1e8d5377166eedb4db0a92264/librosa-1.0.0-py3-none-any.whl' }
            @{ name = 'decorator-5.3.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/05/7f/798705f5296a58ca505d600456748d1be48078eac8a7050d8a98bc9edb89/decorator-5.3.1-py3-none-any.whl' }
            @{ name = 'joblib-1.6.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/18/53/84099323c2ec4be98d935f63c033ac4151ee83836ca1050ede3b3aadf155/joblib-1.6.0-py3-none-any.whl' }
            @{ name = 'cloudpickle-3.1.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/88/39/799be3f2f0f38cc727ee3b4f1445fe6d5e4133064ec2e4115069418a5bb6/cloudpickle-3.1.2-py3-none-any.whl' }
            @{ name = 'lazy_loader-0.6-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/23/93/4e45e37f26c820216704b36b8e67cc55c490a7abd287a78a26a2c0e21386/lazy_loader-0.6-py3-none-any.whl' }
            @{ name = 'msgpack-1.2.4-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/81/c5/dd0e78eb04f9a0773a810d25ef2cd8f16bb941487567d0c63f814881133c/msgpack-1.2.4-cp312-cp312-win_amd64.whl' }
            @{ name = 'numba-0.68.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/e9/bb/c9b0129a57e82b97befeca60a53289359653eef33dd3bffd840898fa33aa/numba-0.68.1-cp312-cp312-win_amd64.whl' }
            @{ name = 'llvmlite-0.50.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/64/70/f395702c20b514363061055b5bdebe3513e544139e6d412a5c86e8ea0b30/llvmlite-0.50.0-cp312-cp312-win_amd64.whl' }
            @{ name = 'pooch-1.9.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/2a/2d/d4bf65e47cea8ff2c794a600c4fd1273a7902f268757c531e0ee9f18aa58/pooch-1.9.0-py3-none-any.whl' }
            @{ name = 'platformdirs-4.14.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/0b/2d/98af31fdcd7c95c7114e2eb7c2eb0fa55d2a012c37ba4eb3722b7272abcb/platformdirs-4.14.2-py3-none-any.whl' }
            @{ name = 'requests-2.34.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/a0/f4/c67b0b3f1b9245e8d266f0f112c500d50e5b4e83cb6f3b71b6528104182a/requests-2.34.2-py3-none-any.whl' }
            @{ name = 'charset_normalizer-3.5.2-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/eb/e6/e6e083884cbcfd49c64865af05027fe7011be7b2d9179524f099a1b611f3/charset_normalizer-3.5.2-cp312-cp312-win_amd64.whl' }
            @{ name = 'urllib3-2.8.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/92/9d/c4e665119135114480843e7ab388fa94d8480650450e6f8e26b70d323a4c/urllib3-2.8.0-py3-none-any.whl' }
            @{ name = 'scikit_learn-1.9.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/72/8d/27c054166bac671770d1ea0ef7716134fe8119c0df224a58c89fd735a61c/scikit_learn-1.9.1-cp312-cp312-win_amd64.whl' }
            @{ name = 'narwhals-2.28.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/cf/82/8ef9c7e0f50493307a49c09cfa7f00c5a778b6d1921f7b2dabe1d3a5809e/narwhals-2.28.0-py3-none-any.whl' }
            @{ name = 'scipy-1.18.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/39/e7/979fd14e75008623df31ba70d6bb144700f68feadcea042021c06a05bf82/scipy-1.18.1-cp312-cp312-win_amd64.whl' }
            @{ name = 'soundfile-0.14.0-py2.py3-none-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/ed/97/b39c18ac1df45e755ca22b8b00e872929da5d107998a207a5e4ac831bfda/soundfile-0.14.0-py2.py3-none-win_amd64.whl' }
            @{ name = 'cffi-2.1.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/d9/79/615cc094e2fb508cade7de88d3b4f6c4ec2bab695c97bce9153dc65aadf5/cffi-2.1.1-cp312-cp312-win_amd64.whl' }
            @{ name = 'soxr-1.1.0-cp312-abi3-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/b0/4d/621e4150e4815246ad552d215a8a294a90143fedd19ee442cf82d3b3abc8/soxr-1.1.0-cp312-abi3-win_amd64.whl' }
            @{ name = 'threadpoolctl-3.7.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/43/3f/f88a53f60a472b46f4023f56d204dd7de33d34c5d2acbfa0d70a674e639e/threadpoolctl-3.7.0-py3-none-any.whl' }
            @{ name = 'networkx-3.7-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/7e/cd/fe58041e9011f307c490e3e17dd48cc516448f7c698a3f2d9d9d65d7e6a8/networkx-3.7-py3-none-any.whl' }
            @{ name = 'psutil-7.2.2-cp37-abi3-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/b4/90/e2159492b5426be0c1fef7acba807a03511f97c5f86b3caeda6ad92351a7/psutil-7.2.2-cp37-abi3-win_amd64.whl' }
            @{ name = 'pycparser-3.12-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b6/ae/315bbeee126a769cbde43cf4908acb4b40408d8bf8bbf334dd7368d8dadf/pycparser-3.12-py3-none-any.whl' }
            @{ name = 'setuptools-84.2.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/ef/55/6dc6d6bb953bdfc52519a0059592c52b6e3b8ad51cf8256dffceb55b0610/setuptools-84.2.1-py3-none-any.whl' }
            @{ name = 'tensorboardx-2.6.5-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/87/0f/69fbab4c30b2f3a76e6de67585ea72a8eccf381751f5c0046b966fde9658/tensorboardx-2.6.5-py3-none-any.whl' }
            @{ name = 'protobuf-7.36.2-cp310-abi3-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/8a/55/b77bda4e5e5f5971fb51b07663694690e9afdb9402136c16a522bd621cad/protobuf-7.36.2-cp310-abi3-win_amd64.whl' }
            @{ name = 'tzdata-2026.6-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/0a/66/9a06c2227fedfd4919f0eaaa8b94377d9730882a7e4f95823c9a331ab5e1/tzdata-2026.6-py2.py3-none-any.whl' }
            @{ name = 'webdataset-1.0.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/d9/00/aca6beb3658dab4ed3dbb41a78e6e7f31342e0b41d28088f205525751601/webdataset-1.0.2-py3-none-any.whl' }
            @{ name = 'braceexpand-0.1.7-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/fa/93/e8c04e80e82391a6e51f218ca49720f64236bc824e92152a2633b74cf7ab/braceexpand-0.1.7-py2.py3-none-any.whl' }
        )) {
        $table[$pin.name] = $pin
    }
    return $table
}

<#
.SYNOPSIS
    The ordered fetch units: each names the pins one download step materializes.

.DESCRIPTION
    Every pin belongs to exactly one unit, so Invoke-Fetch.ps1 can record one ready marker per
    unit and skip the whole unit on the next run. The ids are stable: a marker outlives the pins
    it covers, so renaming a unit invalidates its cache entry.

.OUTPUT
    An ordered array of records with Id and Files (pin names).
#>
function Get-WorkerDownloadUnits {
    $order = @('python', 'models-booknlp', 'hf-bert', 'hf-omni', 'hf-stt', 'spacy', 'wheels')
    $files = [ordered]@{}
    foreach ($id in $order) { $files[$id] = [System.Collections.Generic.List[string]]::new() }

    foreach ($name in (Get-WorkerPins).Keys) {
        $id = if ($name -eq 'python-3.12.10-embed-amd64.zip' -or $name -eq 'get-pip.py' -or $name -like 'pip-*.whl' -or $name -like 'setuptools-*.whl') {
            'python'
        } elseif ($name -like '*.model') {
            'models-booknlp'
        } elseif ($name -like 'hf_L6_*' -or $name -like 'hf_L12_*') {
            'hf-bert'
        } elseif ($name -like 'omni_*') {
            'hf-omni'
        } elseif ($name -like 'stt_*') {
            'hf-stt'
        } elseif ($name -eq 'en_core_web_sm-3.8.0-py3-none-any.whl') {
            'spacy'
        } elseif ($name -like '*.whl' -or $name -like '*.tar.gz') {
            'wheels'
        } else {
            throw "worker pins: '$name' belongs to no download unit."
        }
        $files[$id].Add($name)
    }

    return @(foreach ($id in $order) {
            @{ Id = $id; Files = @($files[$id]) }
        })
}

<#
.SYNOPSIS
    Downloads one fetch unit's missing files into the download cache.

.DESCRIPTION
    Every file lands through Get-BuildDownload, the one downloader, which skips a file that is
    already present. A unit is all or nothing: the first failure aborts the run.

.PARAMETER Paths
    The build layout record from Initialize-BuildEnv.

.PARAMETER Unit
    One record from Get-WorkerDownloadUnits.
#>
function Install-WorkerDownloadUnit {
    param(
        [Parameter(Mandatory)] $Paths,
        [Parameter(Mandatory)] $Unit
    )

    $pins = Get-WorkerPins
    # Build-time only: a gated Hub pin is served to the user's token, read from the environment
    # and handed straight to curl. It is never written to the cache, the manifest, or a log.
    $hfToken = $env:HF_TOKEN
    if ([string]::IsNullOrWhiteSpace($hfToken)) { $hfToken = $env:HUGGING_FACE_HUB_TOKEN }
    foreach ($name in @($Unit.Files)) {
        if (-not $pins.Contains($name)) { throw "worker download unit '$($Unit.Id)' names an unknown pin '$name'." }
        $path = Join-Path $Paths.CacheDownloads $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { continue }
        $headers = @()
        if ($pins[$name].ContainsKey('auth')) {
            if ([string]::IsNullOrWhiteSpace($hfToken)) {
                throw "worker pin '$name' is gated on the Hugging Face Hub: set HF_TOKEN (or HUGGING_FACE_HUB_TOKEN) before Fetch, with the pyannote terms accepted."
            }
            $headers = @("Authorization: Bearer $hfToken")
        }
        Get-BuildDownload -Uri $pins[$name].url -Path $path -Label $name -Header $headers | Out-Null
    }
}
