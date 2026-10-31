<#
.SYNOPSIS
    Returns the pinned worker artifacts keyed by pin name, in declared order.

.DESCRIPTION
    The one pin table. It answers by pin name, downloads nothing and writes nothing to the host,
    so a caller that only needs the hashes (the manifest stage) never touches the network.

.OUTPUT
    An ordered table of pin records keyed by name, in declared order.
#>
function Get-WorkerPins {
    $table = [ordered]@{}
    foreach ($pin in @(
            # --- Pinned artifacts: name, URL, SHA-256. A mismatch is a hard failure. ---
            @{ name = 'python-3.12.10-embed-amd64.zip'; url = 'https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip'; sha256 = '4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3' }
            @{ name = 'get-pip.py'; url = 'https://bootstrap.pypa.io/pip/get-pip.py'; sha256 = 'f4448a01e3ab2914c65f4ca59d4cacba6b2dbde19a483fbac46587f8bbaff424' }
            @{ name = 'pip-26.2.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/3f/06/3e4420302363fbb71be3c7f35ce042f54bfca330e3e66b3a2e3c4cca579f/pip-26.2.2-py3-none-any.whl'; sha256 = 'fd7f4dfa8190e014013b9f08f3e973f4e4c26ffd179a204895533a7254813a70' }
            @{ name = 'en_core_web_sm-3.8.0-py3-none-any.whl'; url = 'https://github.com/explosion/spacy-models/releases/download/en_core_web_sm-3.8.0/en_core_web_sm-3.8.0-py3-none-any.whl'; sha256 = '1932429db727d4bff3deed6b34cfc05df17794f4a52eeb26cf8928f7c1a0fb85' }
            @{ name = 'entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model'; url = 'http://people.ischool.berkeley.edu/~dbamman/booknlp_models/entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model'; sha256 = 'c67654ac10b3b49371544ccaf8ed76d224f0d274d23f7f7ea09e74f173ddbe06' }
            @{ name = 'coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model'; url = 'http://people.ischool.berkeley.edu/~dbamman/booknlp_models/coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model'; sha256 = '9b301a05eff4573d34ad2672f310110b716801759470044b07d1979a0dbb50d8' }
            @{ name = 'speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model'; url = 'http://people.ischool.berkeley.edu/~dbamman/booknlp_models/speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model'; sha256 = '5f3cdf9880f4f70b3aa0a88a5f4fea78aafaeff52b8f1a4a8712a47939bb1d0d' }
            @{ name = 'hf_L6_config.json'; url = 'https://huggingface.co/google/bert_uncased_L-6_H-768_A-12/resolve/main/config.json'; sha256 = '701910395dc211b902e685089657ccb437ad4f8a7a6b3cae708f7030fc12ba73' }
            @{ name = 'hf_L6_vocab.txt'; url = 'https://huggingface.co/google/bert_uncased_L-6_H-768_A-12/resolve/main/vocab.txt'; sha256 = '07eced375cec144d27c900241f3e339478dec958f92fddbc551f295c992038a3' }
            @{ name = 'hf_L6_pytorch_model.bin'; url = 'https://huggingface.co/google/bert_uncased_L-6_H-768_A-12/resolve/main/pytorch_model.bin'; sha256 = '58058a678878a286bab61eb65b4df352a7a542358143f3518bb82d84e495d2d3' }
            @{ name = 'hf_L12_config.json'; url = 'https://huggingface.co/google/bert_uncased_L-12_H-768_A-12/resolve/main/config.json'; sha256 = '887ee20f3594eacdd08318d1c096014389dca4672e3041892916abd17a80c90c' }
            @{ name = 'hf_L12_vocab.txt'; url = 'https://huggingface.co/google/bert_uncased_L-12_H-768_A-12/resolve/main/vocab.txt'; sha256 = '07eced375cec144d27c900241f3e339478dec958f92fddbc551f295c992038a3' }
            @{ name = 'hf_L12_pytorch_model.bin'; url = 'https://huggingface.co/google/bert_uncased_L-12_H-768_A-12/resolve/main/pytorch_model.bin'; sha256 = '874977abfe5eb5c3c1ce5156314da7ee75b00661556b94fc7167201860dd489a' }
            # --- Edge worker bundle: pinned edge-tts and its full dependency closure (wheels only). ---
            @{ name = 'edge_tts-7.3.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/35/86/3b97d755992777d5a9ca0e45a8ec96cc9858b2d6dd8f65f3f688d60e8709/edge_tts-7.3.1-py3-none-any.whl'; ; sha256 = '2a3c79d6235a7a736d681233823ce5492e829b43eb47beae49aa181237a8f9a4' }
            @{ name = 'aiohttp-3.14.5-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/ae/ce/1f08114679d49655b30a6e0a29858375c94b82c1de1a0bd0a20c2fee8b02/aiohttp-3.14.5-cp312-cp312-win_amd64.whl'; ; sha256 = '2cc38a4f2b516bef1714e690df87a0e043faf1a7693c82d860091684453d5111' }
            @{ name = 'aiohappyeyeballs-2.7.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/71/43/1947f06babed6b3f1d7f38b0c767f52df66bfb2bc10b468c4a7de9eceff2/aiohappyeyeballs-2.7.1-py3-none-any.whl'; ; sha256 = '9243213661e29250eb41368e5daa826fc017156c3b8a11440826b2e3ed376472' }
            @{ name = 'aiosignal-1.4.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/fb/76/641ae371508676492379f16e2fa48f4e2c11741bd63c48be4b12a6b09cba/aiosignal-1.4.0-py3-none-any.whl'; ; sha256 = '053243f8b92b990551949e63930a839ff0cf0b0ebbe0597b0f3fb19e1a0fe82e' }
            @{ name = 'attrs-26.1.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/64/b4/17d4b0b2a2dc85a6df63d1157e028ed19f90d4cd97c36717afef2bc2f395/attrs-26.1.0-py3-none-any.whl'; ; sha256 = 'c647aa4a12dfbad9333ca4e71fe62ddc36f4e63b2d260a37a8b83d2f043ac309' }
            @{ name = 'certifi-2026.10.19-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/c4/51/29046e48f693c54e5b7412216d447a1d8362c9653148d98c02cdf65fa733/certifi-2026.10.19-py3-none-any.whl'; ; sha256 = '42d35340cc5b9ba78e818ddbff0c5b1c2b779de448a340fd1b989f5fa8670e1b' }
            @{ name = 'frozenlist-1.8.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/b8/af/38e51a553dd66eb064cdf193841f16f077585d4d28394c2fa6235cb41765/frozenlist-1.8.0-cp312-cp312-win_amd64.whl'; ; sha256 = '34187385b08f866104f0c0617404c8eb08165ab1272e884abc89c112e9c00746' }
            @{ name = 'idna-3.20-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/58/a2/bb081bab032533a855d44de1d56f8e8426114ff1ba5d1f07a438a0a654f8/idna-3.20-py3-none-any.whl'; ; sha256 = 'ab7ae7122974553370f0bdb919e1a960b2cd1bc1ef0276416d896db81c14582c' }
            @{ name = 'multidict-7.1.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/61/0a/11240e5e7d2e986e288f4a6090f569ad00225b7c2c513d4096b36643f9ab/multidict-7.1.0-cp312-cp312-win_amd64.whl'; ; sha256 = '10202ba98cfb3f7eb60da7ca87a2c458a69b7d0d6e4d4388cd6773ebbce89085' }
            @{ name = 'propcache-0.5.4-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/58/7b/6e8ef26f6d510a7916064fec68d55fcbfbdf7eb01e377480d66a122152d8/propcache-0.5.4-cp312-cp312-win_amd64.whl'; ; sha256 = '98914de2c4d7f0f9f4a8c6ea4bf05841f4175796941e3ef7d47eb718f22311fb' }
            @{ name = 'tabulate-0.10.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/99/55/db07de81b5c630da5cbf5c7df646580ca26dfaefa593667fc6f2fe016d2e/tabulate-0.10.0-py3-none-any.whl'; ; sha256 = 'f0b0622e567335c8fabaaa659f1b33bcb6ddfe2e496071b743aa113f8774f2d3' }
            @{ name = 'typing_extensions-4.16.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/49/d3/b8441a820a491ddfc024b0b0cf0393375b75ea13866d9c66727e54c2fc80/typing_extensions-4.16.0-py3-none-any.whl'; ; sha256 = '481caa481374e813c1b176ada14e97f1f67a4539ce9cfeb3f350d78d6370c2e8' }
            @{ name = 'yarl-1.25.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/bb/cc/51a7b4abf4ac593b8e7eb3794b28e5a35ae26eed8bc04787628d215af82f/yarl-1.25.1-cp312-cp312-win_amd64.whl'; ; sha256 = '7d575b54cb3863ef9bc290ea4b009999d55dc237326131e4853cf33e888fee03' }
            # --- OmniVoice CUDA runtime: the pinned CUDA torch wheels and the full closure
            # (wheels only, Windows win_amd64, Python 3.12). torch and torchaudio come from the
            # pinned cu128 index; that index mirrors the pure-Python wheels it resolved, so every
            # entry here is the single downloader's source. idna and typing_extensions already
            # appear above at the same version and hash, so they are not repeated.
            @{ name = 'torch-2.8.0+cu128-cp312-cp312-win_amd64.whl'; url = 'https://download-r2.pytorch.org/whl/cu128/torch-2.8.0%2Bcu128-cp312-cp312-win_amd64.whl'; sha256 = '0ad925202387f4e7314302a1b4f8860fa824357f9b1466d7992bf276370ebcff' }
            @{ name = 'torchaudio-2.8.0+cu128-cp312-cp312-win_amd64.whl'; url = 'https://download-r2.pytorch.org/whl/cu128/torchaudio-2.8.0%2Bcu128-cp312-cp312-win_amd64.whl'; sha256 = 'cce3a60cd9a97f7360c8f95504ac349311fb7d6b9b826135936764f4de5f782d' }
            @{ name = 'omnivoice-0.2.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/63/68/862ac66ab83a28e43400c8bf608ac5f1d6d16a0b583540d8bd9d4297b663/omnivoice-0.2.1-py3-none-any.whl'; sha256 = '23f113ef51116a16308b55c4c2ac9c08efca7dfb594802f5c8adfb7523313ccc' }
            # --- OmniVoice model snapshot: every file the worker loads, pinned to one immutable
            # commit. The hashes are the LFS object hashes for the two weight files and the
            # downloaded content hashes for the small files.
            @{ name = 'omni_config.json'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/config.json'; sha256 = '5e359117e13b420c5e0c925d4aba650d624767131f1d1746928f8b850d5dc372' }
            @{ name = 'omni_model.safetensors'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/model.safetensors'; sha256 = '730839316de585f4c8298ec0e1712efc10fb19c6fa4e36eb741cb8d51ebcf6aa' }
            @{ name = 'omni_tokenizer.json'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/tokenizer.json'; sha256 = '408f669b7e2b045fdf54201d815bd364e6667dbd845115da81239c40bc6dcfd1' }
            @{ name = 'omni_tokenizer_config.json'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/tokenizer_config.json'; sha256 = '49f78845596a82bf15c83673794bdf9f76f812b11f60ab6a2239d9be65b00676' }
            @{ name = 'omni_chat_template.jinja'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/chat_template.jinja'; sha256 = 'a55ee1b1660128b7098723e0abcd92caa0788061051c62d51cbe87d9cf1974d8' }
            @{ name = 'omni_audio_tokenizer_config.json'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/audio_tokenizer/config.json'; sha256 = 'eefb20806f7104e77c9a5277c9df0f9bb8826b08eb1d4e8ab2b9829b6ef9fac1' }
            @{ name = 'omni_audio_tokenizer_model.safetensors'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/audio_tokenizer/model.safetensors'; sha256 = 'fe7c5e8785e0a05833e1bfc3e002ec7f55af21e306b2e7154a448c1f54ccfb0d' }
            @{ name = 'omni_audio_tokenizer_preprocessor_config.json'; url = 'https://huggingface.co/k2-fsa/OmniVoice/resolve/c5fdb5ccb189668d56333f77ba2629f4cd7535f4/audio_tokenizer/preprocessor_config.json'; sha256 = 'ae61eea88558608ee2fa86d2aec9fce8d99a5ff75d09cb7651ccce21ae1d9084' }
            @{ name = 'sympy-1.14.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/a2/09/77d55d46fd61b4a135c444fc97158ef34a095e5681d0a6c10b75bf356191/sympy-1.14.0-py3-none-any.whl'; sha256 = 'e091cc3e99d2141a0ba2847328f5479b05d94a6635cb96148ccb3f34671bd8f5' }
            @{ name = 'mpmath-1.3.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/43/e3/7d92a15f894aa0c9c4b49b8ee9ac9850d6e63b03c9c32c0367a13ae62209/mpmath-1.3.0-py3-none-any.whl'; sha256 = 'a0b2b9fe80bbcd81a6647ff13108738cfb482d481d826cc0e02f5b35e5c88d2c' }
            @{ name = 'transformers-5.22.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/75/75/47ebe0e2f1b04a180000e3a49ebdf4669dbab0c63489bcecf7855c26e4f4/transformers-5.22.1-py3-none-any.whl'; sha256 = 'c940b4bf98de4f568723895f330ba1460a398bd83061b93b70238c3fe32e4389' }
            @{ name = 'huggingface_hub-2.4.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/d4/55/ff47f1b082ecf5f43f4bc1e3b932d68eead171dabbbd1a92666c686301d7/huggingface_hub-2.4.0-py3-none-any.whl'; sha256 = '42ecfd93ede47bdd333daebbf66a32d7bfe2e18752754fe4d2d4f98a0179d801' }
            @{ name = 'click-8.5.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/58/50/6c0d534c5f134586a8e1ba4e330569e32f057e33372ae556463212fb4cd3/click-8.5.0-py3-none-any.whl'; sha256 = '255bc9599cf7748b4b1a446ccc735421bd08a2ae529a8b88597d3de5664ee360' }
            @{ name = 'hf_xet-1.8.0-cp38-abi3-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/97/4d/2c76a992b370ff77d0b5219275779f8c9a7dabb8ee649deb265dfed84d0f/hf_xet-1.8.0-cp38-abi3-win_amd64.whl'; sha256 = '92188598dedc1e1f5609bd718d4db8687a6c89915553912571e2f587892eecec' }
            @{ name = 'httpx2-2.16.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/7b/3d/2e4bc4fd1ef9770871669adb348d612a6e4786b303a23f9935b81c48dd60/httpx2-2.16.0-py3-none-any.whl'; sha256 = 'fd2c5d7909e8d86fe92d53020c310ca0e4e431b838c207c5754b9bbf0308d49a' }
            @{ name = 'httpcore2-2.16.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/af/c2/ce417c397afa5181f0e3c6ff01a4d01639414e1adef08730d97571297151/httpcore2-2.16.0-py3-none-any.whl'; sha256 = '5c4358319f2602d984ad93182c9fee5160f22e9da7babdda870a5e7c4e2dc34f' }
            @{ name = 'tokenizers-0.23.3-cp310-abi3-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/d1/6c/24f074c9a0efb98e61b20aafe6b2641922d5db24e447d5d6daffd9e17555/tokenizers-0.23.3-cp310-abi3-win_amd64.whl'; sha256 = '1f0823bb00c5fdc98e487354d54dd55a03848d61a1a0bf29a68c77f24f3b26c3' }
            @{ name = 'anyio-4.15.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/12/b8/4bd346e22b28902df4d651910f5242c28d84e4a5c2435ca5c3f797ed7e2e/anyio-4.15.1-py3-none-any.whl'; sha256 = '6152fdbbf9a77fdec97731721bebf7c4c44f7c29b424b0065826173efc7ed101' }
            @{ name = 'filelock-4.2.6-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b7/8d/3f849fcb79359259737bc2d8ddcaee6149ffb773239a260c9ff20179736f/filelock-4.2.6-py3-none-any.whl'; sha256 = 'fd7d4fca497bf3e3d0945a13261f8e684f2aef12ce7cf76aef26e13bf7388b88' }
            @{ name = 'fsspec-2026.9.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/6c/c0/a98505f18594f1bce828bb159cec0fcf9860562f1a2c85913409fc8f3d9e/fsspec-2026.9.0-py3-none-any.whl'; sha256 = '8dd6e646e99ea382bd85f97a45e6b526a442d79423a7dc673f1e2756d05fcb5f' }
            @{ name = 'h11-0.16.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/04/4b/29cac41a4d98d144bf5f6d33995617b185d14b22401f75ca86f384e87ff1/h11-0.16.0-py3-none-any.whl'; sha256 = '63cf8bbe7522de3bf65932fda1d9c2772064ffb3dae62d55932da54b31cb6c86' }
            @{ name = 'numpy-2.5.4-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/12/33/fefe62073dc8acfd0f2b9ed7c003af2f50aa61555e113e6db02b8f79f145/numpy-2.5.4-cp312-cp312-win_amd64.whl'; sha256 = 'a7b1b6353e36a7e50de2973a38d705c88ee93adcf120673cee7f45a4a3fa223a' }
            @{ name = 'packaging-26.3-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/63/34/ba1c580383c9eada3711951fef0795c80b829a078d72188184bcab9dd527/packaging-26.3-py3-none-any.whl'; sha256 = 'd7193f7c8e4e93f444fde0262bf90af30e16fa0ad0ad44cb553c87339b23cd1c' }
            @{ name = 'pyyaml-6.0.3-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/86/bf/899e81e4cce32febab4fb42bb97dcdf66bc135272882d1987881a4b519e9/pyyaml-6.0.3-cp312-cp312-win_amd64.whl'; sha256 = '5fcd34e47f6e0b794d17de1b4ff496c00986e1c83f7ab2fb8fcfe9616ff7477b' }
            @{ name = 'regex-2026.9.29-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/93/19/489bc8db91196381c935752df01ba3f607140daece33b78d88573f028e64/regex-2026.9.29-cp312-cp312-win_amd64.whl'; sha256 = 'fdd88ed5e20b1bcdd234421e454962c971aa44b653bdb7f1ea9ef683e90fb649' }
            @{ name = 'safetensors-0.8.0-cp310-abi3-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/1b/6d/3fba214c1e5e0f69991677ec3bc17023f0421776975e1de0c682dca475e2/safetensors-0.8.0-cp310-abi3-win_amd64.whl'; sha256 = '096ec1a98435df7beb08853bb5aa9081a84f23d0adc67ed1a0a10550f608373f' }
            @{ name = 'tqdm-4.70.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/a7/03/921a3d3c75785aca9ebfbfcabfbc3a1be12e2ab5265deb026d55a5a3f83e/tqdm-4.70.1-py3-none-any.whl'; sha256 = 'c293e525e6fef9c20e8728fd4612df02a0aa31bb5fe91ecd93e123b1b7bffa73' }
            @{ name = 'truststore-0.10.5-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/51/e9/3a7820be2bb0fe53b6bc9c3be26d3d1158004e4c3ab953aa6840b955b1e9/truststore-0.10.5-py3-none-any.whl'; sha256 = '9aaaedaefaf06d8b206278cf8b5012bc897f485a874503501e12d776df78951c' }
            @{ name = 'accelerate-1.15.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/8a/4c/34f0450479d01195027260da68d8a3880683f1640c3ca5adf64acb3185f1/accelerate-1.15.0-py3-none-any.whl'; sha256 = '97eacca0b73e45cb867dbf8c5d5d4dc32219544300e0c8992c7334dc2ef33cec' }
            @{ name = 'colorama-0.4.6-py2.py3-none-any.whl'; url = 'https://download.pytorch.org/whl/colorama-0.4.6-py2.py3-none-any.whl'; sha256 = '4f1d9991f5acc0ca119f9d443620b77f9d6b33703e51011c16baf57afb285fc6' }
            @{ name = 'gradio-6.31.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/17/03/c1fdcfe84d1dce2a75921654e7b2075b251f7d48904d2b6006a2556a16b5/gradio-6.31.0-py3-none-any.whl'; sha256 = '7b50b9b6a2d23cd02851ad4c8b1c8312c88d8b911d1f29c93f9761c98348a64a' }
            @{ name = 'gradio_client-2.7.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b5/56/ce1104ac287709af37628c4bd3b24f0e78c925facda3dc8915d10b787846/gradio_client-2.7.2-py3-none-any.whl'; sha256 = '12c9d2d940df28eb8dce58eef61f5e808265ad87bbbca53704d1330aa701e5e2' }
            @{ name = 'fastapi-0.162.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b4/4f/3f2c25c9b43970b5e9a08beb5e04776247edea684ddc0930f4f02f0bb6cb/fastapi-0.162.0-py3-none-any.whl'; sha256 = '3785963de305dd09912426cb81f2d230fce98ab3521cdfe97265c8d14983128c' }
            @{ name = 'groovy-0.1.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/28/27/3d6dcadc8a3214d8522c1e7f6a19554e33659be44546d44a2f7572ac7d2a/groovy-0.1.2-py3-none-any.whl'; sha256 = '7f7975bab18c729a257a8b1ae9dcd70b7cafb1720481beae47719af57c35fa64' }
            @{ name = 'hf_gradio-0.4.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/30/2d/afff2ee87e75d8eb85c92bb8cf0e15b05c23c2ebd8fd8dec781d8601ed7f/hf_gradio-0.4.1-py3-none-any.whl'; sha256 = '76b8cb8be6abe62d74c1ad2d35b42f0629db89aa9e1a8d033cecfe7c856eeab3' }
            @{ name = 'httpx-0.28.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/2a/39/e50c7c3a983047577ee07d2a9e53faf5a69493943ec3f6a384bdc792deb2/httpx-0.28.1-py3-none-any.whl'; sha256 = 'd909fcccc110f8c7faf814ca82a9a4d816bc5a6dbfea25d6591d6985b8ba59ad' }
            @{ name = 'httpcore-1.0.9-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/7e/f5/f66802a942d491edb555dd61e3a9961140fd64c90bce1eafd741609d334d/httpcore-1.0.9-py3-none-any.whl'; sha256 = '2d400746a40668fc9dec9810239072b40b4484b640a8c38fd654a024c7a1bf55' }
            @{ name = 'jinja2-3.1.6-py3-none-any.whl'; url = 'https://download.pytorch.org/whl/jinja2-3.1.6-py3-none-any.whl'; sha256 = '85ece4451f492d0c13c5dd7c13a64681a86afae63a5f347908daf103ce6d2f67' }
            @{ name = 'markupsafe-3.0.4-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/3f/bf/62495e180b7000aaf30000fff849e933f74264638057176cf46852500adc/markupsafe-3.0.4-cp312-cp312-win_amd64.whl'; sha256 = '11935df9bf455ed0c04eb87bcd720f02b1fe5e02128a9430f23aed6f93336fc7' }
            @{ name = 'orjson-3.13.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/58/9d/a1ca7321eeafd7d72e174cdc388cc96301f41516d863e7b1f64f0a1735be/orjson-3.13.0-cp312-cp312-win_amd64.whl'; sha256 = 'b571236d8393edcd3236e07423f762bfcf571f852aad667a3bce9e7b755e0790' }
            @{ name = 'pandas-3.1.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/10/72/06aefff8fe5efc5e1ca8bfb2695b648a435358f6dc224d4e40159314181a/pandas-3.1.0-cp312-cp312-win_amd64.whl'; sha256 = 'b8c75dbb27c7d170b25c13dd35515da4bb92d40fe8bb3bd2c69a95de2218889b' }
            @{ name = 'pillow-12.3.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/45/89/da2f7971a317f83d807fdd4065c0af40208e59e692cc43d315a71a0e96d1/pillow-12.3.0-cp312-cp312-win_amd64.whl'; sha256 = 'a2b55dd6b2a4c4b7d87ffa56bdb33fdc5fdb9a462173861a7bc097f17d91cb09' }
            @{ name = 'pydantic-2.14.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/97/01/c71a71258b58659c72504e5fd65b451f6e36e34dc931d0b237ded213c814/pydantic-2.14.2-py3-none-any.whl'; sha256 = '7efbf7507b937931cd32a5755acb00ea1cf5ccb1d4e8067a5850d5069e382118' }
            @{ name = 'pydantic_core-2.50.2-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/b4/fb/679144362d7e5162519d9f6631ec982521417de3196351c6c56485f5b29f/pydantic_core-2.50.2-cp312-cp312-win_amd64.whl'; sha256 = 'b381574614245f18fdb2d6d1aa8f149e225869c47b5ee7f81812de8977817314' }
            @{ name = 'pydub-0.25.1-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/a6/53/d78dc063216e62fc55f6b2eebb447f6a4b0a59f55c8406376f76bf959b08/pydub-0.25.1-py2.py3-none-any.whl'; sha256 = '65617e33033874b59d87db603aa1ed450633288aefead953b30bded59cb599a6' }
            @{ name = 'python_multipart-0.0.33-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/dd/1b/6b1b4164ec734cac911460ab599bfbe46afedd42c5c9627fe4235942c314/python_multipart-0.0.33-py3-none-any.whl'; sha256 = '8f16c07b36add9da6b2ee87d3efcaf0a45a6de9c3d0a5dd94e9ccf7675a7bc45' }
            @{ name = 'safehttpx-0.1.7-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/2e/a3/0f0b7d78e2f1eb9e8e1afbff1d2bff8d60144aee17aca51c065b516743dd/safehttpx-0.1.7-py3-none-any.whl'; sha256 = 'c4f4a162db6993464d7ca3d7cc4af0ffc6515a606dfd220b9f82c6945d869cde' }
            @{ name = 'semantic_version-2.10.0-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/6a/23/8146aad7d88f4fcb3a6218f41a60f6c2d4e3a72de72da1825dc7c8f7877c/semantic_version-2.10.0-py2.py3-none-any.whl'; sha256 = 'de78a3b8e0feda74cabc54aab2da702113e33ac9d9eb9d2389bcf1f58b7d9177' }
            @{ name = 'starlette-1.10.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/88/2e/947cfe02def9371c07cd5bf5b6b61c829e9aecb9904db02a66cfafbc1eec/starlette-1.10.0-py3-none-any.whl'; sha256 = '478c0ab3b4ced6e82719849c118fa406f0278a3499c1a898cd15cd31bdc38ce4' }
            @{ name = 'tomlkit-0.14.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b5/11/87d6d29fb5d237229d67973a6c9e06e048f01cf4994dee194ab0ea841814/tomlkit-0.14.0-py3-none-any.whl'; sha256 = '592064ed85b40fa213469f81ac584f67a4f2992509a7c3ea2d632208623a3680' }
            @{ name = 'typer-0.27.3-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/07/ea/2e31b67051e91a133189e9c000c222502ddc6969856416de0d095de4c0b0/typer-0.27.3-py3-none-any.whl'; sha256 = 'e50022f28b82a86313e54501317a1db64bf8f8d036ff8cfe5ca7e47675454aff' }
            @{ name = 'annotated_doc-0.0.5-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/3e/30/e900b21425a860e195f32e37657aa1f7c7f2b1bfb26f03ca209b90933c06/annotated_doc-0.0.5-py3-none-any.whl'; sha256 = '117bac03a25ede5df5440e855b32d556049ca169ead221505badf432fed4b101' }
            @{ name = 'annotated_types-0.8.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/99/91/8acff4f5e50511b911bbccb72b8628a49c68ce14148cd9f6431094859a90/annotated_types-0.8.0-py3-none-any.whl'; sha256 = 'f072f4d804ea359e4eaf198b1af7a8b0943881a87f31bb764f8bf219bb9419e0' }
            @{ name = 'brotli-1.2.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/3e/82/b7f6c56393f2224ff4108cf1cc255921be1c0ae5962163edbe367c8a55bc/brotli-1.2.1-cp312-cp312-win_amd64.whl'; sha256 = 'f5342b8256476554b4045db8b7bf4dc4044d0405485f220f0cd80764bc0d7faf' }
            @{ name = 'opentelemetry_api-1.45.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/a9/2d/610db864d7513158cebb8f36cc88e67e73bd6c7aa1905ef18d89e1281c81/opentelemetry_api-1.45.2-py3-none-any.whl'; sha256 = '2cbd737377e710ee740d261c94e93fa0f08e6d037c18f17513cc0a2d94479a34' }
            @{ name = 'python_dateutil-3.0.0-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/5a/17/cebee01d1c0c1441174cf0456ddc91b280d79acb65340c05e41d77866ee8/python_dateutil-3.0.0-py2.py3-none-any.whl'; sha256 = '3c79630202e4152c6add678446984236efe4f57e84d8e892aab0637bab82e9fd' }
            @{ name = 'pytz-2026.6-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b6/25/564f3fc5b70c1398d706c51f2b1470d0ea0b1b2f96fee67877b6f5bdf3b6/pytz-2026.6-py2.py3-none-any.whl'; sha256 = '7fed3fee8fd6bd4a2b7b75a8d56021d0624127bf69bd5691f115db929ac570b3' }
            @{ name = 'rich-15.0.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/82/3b/64d4899d73f91ba49a8c18a8ff3f0ea8f1c1d75481760df8c68ef5235bf5/rich-15.0.0-py3-none-any.whl'; sha256 = '33bd4ef74232fb73fe9279a257718407f169c09b78a87ad3d296f548e27de0bb' }
            @{ name = 'pygments-2.21.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/71/46/17f022dd3e953bf20a04a028a21ec746d942f8d2af30fa0f124fa0e6a684/pygments-2.21.0-py3-none-any.whl'; sha256 = '2363c69b61c4a97c838da3b130dcd6468f4848992b21a82f2a63ec34377137d9' }
            @{ name = 'markdown_it_py-4.2.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b3/81/4da04ced5a082363ecfa159c010d200ecbd959ae410c10c0264a38cac0f5/markdown_it_py-4.2.0-py3-none-any.whl'; sha256 = '9f7ebbcd14fe59494226453aed97c1070d83f8d24b6fc3a3bcf9a38092641c4a' }
            @{ name = 'mdurl-0.1.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b3/38/89ba8ad64ae25be8de66a6d463314cf1eb366222074cfda9ee839c56a4b4/mdurl-0.1.2-py3-none-any.whl'; sha256 = '84008a41e51615a49fc9966191ff91509e3c40b939176e643fd50a5c2196b8f8' }
            @{ name = 'shellingham-1.5.4-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/e0/f9/0595336914c5619e5f28a1fb793285925a8cd4b432c9da0a987836c7f822/shellingham-1.5.4-py2.py3-none-any.whl'; sha256 = '7ecfff8f2fd72616f7481040475a65b2bf8af90a56c89140852d1120324e8686' }
            @{ name = 'six-1.17.0-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b7/ce/149a00dd41f10bc29e5921b496af8b574d8413afcd5e30dfa0ed46c2cc5e/six-1.17.0-py2.py3-none-any.whl'; sha256 = '4721f391ed90541fddacab5acf947aa0d3dc7d27b2e1e8eda2be8970586c3274' }
            @{ name = 'typing_inspection-0.4.4-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/67/81/4add07e5172b7ac40d8ed5ff580409a7801a4fe26d529bdd915401dabfbe/typing_inspection-0.4.4-py3-none-any.whl'; sha256 = '65b8397ba37ccbce054456aaccddfc91e6e3083c92824df348d96ca832f3f147' }
            @{ name = 'uvicorn-0.54.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/38/0c/b54a4fdd7f90a3af8b02ebc9ce6712c2c208b7926a2f7bad95c33ebbe943/uvicorn-0.54.0-py3-none-any.whl'; sha256 = '505bdb0f318731d45f1f712071fc781a8981f6847a31c902c9f5e652d4f67faf' }
            @{ name = 'certifi-2026.10.23-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/32/d1/a3652fe2c19134d0d15922177821d863cbd7e842d53a21bbe7e8e3a1b5ac/certifi-2026.10.23-py3-none-any.whl'; sha256 = 'e9b54de76e530bb6cf0ccd036787103acb58fd42ba930ea8bf948ddbaa2f61d1' }
            @{ name = 'librosa-1.0.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/96/14/0b2e4cc8017796dc8f69de740708601832c1e8d5377166eedb4db0a92264/librosa-1.0.0-py3-none-any.whl'; sha256 = '5910a6c0e1b2e494b92758c1615a7acbd0515a2315e138927ba2982f2af88857' }
            @{ name = 'decorator-5.3.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/05/7f/798705f5296a58ca505d600456748d1be48078eac8a7050d8a98bc9edb89/decorator-5.3.1-py3-none-any.whl'; sha256 = 'f47fe6fdbd2edd623ecfe36875d37aba411624e2670dd395dddae1358689bb3c' }
            @{ name = 'joblib-1.6.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/18/53/84099323c2ec4be98d935f63c033ac4151ee83836ca1050ede3b3aadf155/joblib-1.6.0-py3-none-any.whl'; sha256 = '3dbbf9f6e4b592a2357b854608e980fe6390d131d7a82f011a377ef2ebef7aba' }
            @{ name = 'cloudpickle-3.1.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/88/39/799be3f2f0f38cc727ee3b4f1445fe6d5e4133064ec2e4115069418a5bb6/cloudpickle-3.1.2-py3-none-any.whl'; sha256 = '9acb47f6afd73f60dc1df93bb801b472f05ff42fa6c84167d25cb206be1fbf4a' }
            @{ name = 'lazy_loader-0.6-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/23/93/4e45e37f26c820216704b36b8e67cc55c490a7abd287a78a26a2c0e21386/lazy_loader-0.6-py3-none-any.whl'; sha256 = '77253be3391b06124a0e16105bd663b6c54470af1a9ca8e1cf026f38d58ed056' }
            @{ name = 'msgpack-1.2.4-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/81/c5/dd0e78eb04f9a0773a810d25ef2cd8f16bb941487567d0c63f814881133c/msgpack-1.2.4-cp312-cp312-win_amd64.whl'; sha256 = '6e38b123681df22373d545520f54bbeddc4706d9235a1161061f12bd6648497d' }
            @{ name = 'numba-0.68.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/e9/bb/c9b0129a57e82b97befeca60a53289359653eef33dd3bffd840898fa33aa/numba-0.68.1-cp312-cp312-win_amd64.whl'; sha256 = '6d115039768cc2eb3cc99b32355ca507e1bbc653eca5492c83ab6399f218df27' }
            @{ name = 'llvmlite-0.50.0-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/64/70/f395702c20b514363061055b5bdebe3513e544139e6d412a5c86e8ea0b30/llvmlite-0.50.0-cp312-cp312-win_amd64.whl'; sha256 = 'c20595cc3a76e3c85140fdafbf9246c732ddf8e0e646ba2f4e4881f87567300d' }
            @{ name = 'pooch-1.9.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/2a/2d/d4bf65e47cea8ff2c794a600c4fd1273a7902f268757c531e0ee9f18aa58/pooch-1.9.0-py3-none-any.whl'; sha256 = 'f265597baa9f760d25ceb29d0beb8186c243d6607b0f60b83ecf14078dbc703b' }
            @{ name = 'platformdirs-4.14.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/0b/2d/98af31fdcd7c95c7114e2eb7c2eb0fa55d2a012c37ba4eb3722b7272abcb/platformdirs-4.14.2-py3-none-any.whl'; sha256 = 'dc1f93390f2a9265e44e5afc8667ec7faf737739604e39bc538fec889720c36b' }
            @{ name = 'requests-2.34.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/a0/f4/c67b0b3f1b9245e8d266f0f112c500d50e5b4e83cb6f3b71b6528104182a/requests-2.34.2-py3-none-any.whl'; sha256 = '2a0d60c172f83ac6ab31e4554906c0f3b3588d37b5cb939b1c061f4907e278e0' }
            @{ name = 'charset_normalizer-3.5.2-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/eb/e6/e6e083884cbcfd49c64865af05027fe7011be7b2d9179524f099a1b611f3/charset_normalizer-3.5.2-cp312-cp312-win_amd64.whl'; sha256 = '780fbe7cab297b81dad9fb8dc5eb003c0468ffb0d9e5f65068c53a34661a96bc' }
            @{ name = 'urllib3-2.8.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/92/9d/c4e665119135114480843e7ab388fa94d8480650450e6f8e26b70d323a4c/urllib3-2.8.0-py3-none-any.whl'; sha256 = '0cf3cae568d36aa9576b28dfb35f11328f1cb974ca7647d9475ebb86c75ac6e3' }
            @{ name = 'scikit_learn-1.9.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/72/8d/27c054166bac671770d1ea0ef7716134fe8119c0df224a58c89fd735a61c/scikit_learn-1.9.1-cp312-cp312-win_amd64.whl'; sha256 = '4b59abb30618121cc46b45972d6bf53a7128b4df4cd346c6ca6f4d5f9031e49c' }
            @{ name = 'narwhals-2.28.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/cf/82/8ef9c7e0f50493307a49c09cfa7f00c5a778b6d1921f7b2dabe1d3a5809e/narwhals-2.28.0-py3-none-any.whl'; sha256 = '1f69d6385ec30e2fa6e1fdeb37c562ecabd0f713f6f3e3b58a668c5c9df9567f' }
            @{ name = 'scipy-1.18.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/39/e7/979fd14e75008623df31ba70d6bb144700f68feadcea042021c06a05bf82/scipy-1.18.1-cp312-cp312-win_amd64.whl'; sha256 = '5e4d44984abc0020154ea81b247adeddcc3ac5527b975ff798bd1ba0adc513c2' }
            @{ name = 'soundfile-0.14.0-py2.py3-none-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/ed/97/b39c18ac1df45e755ca22b8b00e872929da5d107998a207a5e4ac831bfda/soundfile-0.14.0-py2.py3-none-win_amd64.whl'; sha256 = '299491d3499460fb1b74bb4bd78b57ffc2d243a5fafa7b6ec1b264875c78453e' }
            @{ name = 'cffi-2.1.1-cp312-cp312-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/d9/79/615cc094e2fb508cade7de88d3b4f6c4ec2bab695c97bce9153dc65aadf5/cffi-2.1.1-cp312-cp312-win_amd64.whl'; sha256 = 'f53e442b08449d42821fa4a4fba000095af9f62742a500f978a9f557ec44339a' }
            @{ name = 'soxr-1.1.0-cp312-abi3-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/b0/4d/621e4150e4815246ad552d215a8a294a90143fedd19ee442cf82d3b3abc8/soxr-1.1.0-cp312-abi3-win_amd64.whl'; sha256 = '6ae2a174bffea94e8ead857dad85999d3f49f091774dbad5b046c0417d7092f4' }
            @{ name = 'threadpoolctl-3.7.0-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/43/3f/f88a53f60a472b46f4023f56d204dd7de33d34c5d2acbfa0d70a674e639e/threadpoolctl-3.7.0-py3-none-any.whl'; sha256 = 'cd8b60b5641b45c67bbf73c64c843235fc2d8a480c87389f52f5dbee893b86be' }
            @{ name = 'networkx-3.7-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/7e/cd/fe58041e9011f307c490e3e17dd48cc516448f7c698a3f2d9d9d65d7e6a8/networkx-3.7-py3-none-any.whl'; sha256 = 'e3fd2c13a7814cee3746340d8d7f8598a67f16a58bf47fb7f8793fab6efca1b0' }
            @{ name = 'psutil-7.2.2-cp37-abi3-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/b4/90/e2159492b5426be0c1fef7acba807a03511f97c5f86b3caeda6ad92351a7/psutil-7.2.2-cp37-abi3-win_amd64.whl'; sha256 = 'eb7e81434c8d223ec4a219b5fc1c47d0417b12be7ea866e24fb5ad6e84b3d988' }
            @{ name = 'pycparser-3.12-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/b6/ae/315bbeee126a769cbde43cf4908acb4b40408d8bf8bbf334dd7368d8dadf/pycparser-3.12-py3-none-any.whl'; sha256 = 'a076f3f489b39b43ed13563a1dafe42447445bec2e294154ec5c57fcdda4c85e' }
            @{ name = 'setuptools-84.2.1-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/ef/55/6dc6d6bb953bdfc52519a0059592c52b6e3b8ad51cf8256dffceb55b0610/setuptools-84.2.1-py3-none-any.whl'; sha256 = 'ca140b45d5325a9478f880e351484f62fef15f336462e449ca0c03c873d589c2' }
            @{ name = 'tensorboardx-2.6.5-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/87/0f/69fbab4c30b2f3a76e6de67585ea72a8eccf381751f5c0046b966fde9658/tensorboardx-2.6.5-py3-none-any.whl'; sha256 = 'c10b891d00af306537cb8b58a039b2ba41571f0da06f433a41c4ca8d6abe1373' }
            @{ name = 'protobuf-7.36.2-cp310-abi3-win_amd64.whl'; url = 'https://files.pythonhosted.org/packages/8a/55/b77bda4e5e5f5971fb51b07663694690e9afdb9402136c16a522bd621cad/protobuf-7.36.2-cp310-abi3-win_amd64.whl'; sha256 = 'a300819d441e078a5608c0d3c709796bb548136058fda017ae51d425b44fd353' }
            @{ name = 'tzdata-2026.6-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/0a/66/9a06c2227fedfd4919f0eaaa8b94377d9730882a7e4f95823c9a331ab5e1/tzdata-2026.6-py2.py3-none-any.whl'; sha256 = '0a10eec6e13ef16b627fabed9a5f2ba61a62b1c67f327305f4e7e412a70b4aec' }
            @{ name = 'webdataset-1.0.2-py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/d9/00/aca6beb3658dab4ed3dbb41a78e6e7f31342e0b41d28088f205525751601/webdataset-1.0.2-py3-none-any.whl'; sha256 = '3dbfced32b25c0d199c6b9787937b6f85742bc3c84f652c846893075c1c082d9' }
            @{ name = 'braceexpand-0.1.7-py2.py3-none-any.whl'; url = 'https://files.pythonhosted.org/packages/fa/93/e8c04e80e82391a6e51f218ca49720f64236bc824e92152a2633b74cf7ab/braceexpand-0.1.7-py2.py3-none-any.whl'; sha256 = '91332d53de7828103dcae5773fb43bc34950b0c8160e35e0f44c4427a3b85014' }
        )) {
        $table[$pin.name] = $pin
    }
    return $table
}

<#
.SYNOPSIS
    Downloads every pin the worker bundle needs into .work/cache/downloads and returns the table keyed by pin name.

.DESCRIPTION
    Split from Install-WorkerBundle so a caller that only needs the pinned artifacts (the
    deterministic process tests read the interpreter zip straight out of the cache) downloads
    them without assembling the 3 GB bundle. Every file lands through build/core/Download.ps1,
    the one downloader, so the cache heals a truncated entry instead of failing the next run.

.PARAMETER Paths
    The initialized harness record from Initialize-BuildHarness.

.OUTPUT
    The pin table keyed by pin name, in declared order.
#>
function Get-WorkerPinnedDownloads {
    param([Parameter(Mandatory)] $Paths)

    $downloads = $Paths.CacheDownloads
    $pins = Get-WorkerPins
    foreach ($pin in $pins.Values) {
        Get-PinnedDownload -Uri $pin.url -Path (Join-Path $downloads $pin.name) `
            -Label $pin.name -Sha256 $pin.sha256 | Out-Null
    }
    return $pins
}

<#
.SYNOPSIS
    Reports whether the worker bundle is already staged and its committed manifest still names it.

.DESCRIPTION
    Assembly stages 3 GB and resolves packages; a run that only needs the staged runtimes (the
    deterministic process tests, a repeat Publish) must not pay that again. The test is the same
    one the publish stage trusts: the committed manifest exists and every runtime it names has
    its interpreter on disk. A changed spec therefore needs -ForceResolve, exactly as before.

.PARAMETER BundleRoot
    .work/scratch/worker-bundle.

.PARAMETER ManifestPath
    build/worker-manifest.json.
#>
function Test-WorkerBundleStaged {
    param(
        [Parameter(Mandatory)] [string]$BundleRoot,
        [Parameter(Mandatory)] [string]$ManifestPath
    )

    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) { return $false }
    $manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    foreach ($spec in @(Get-WorkerRuntimeSpecs)) {
        $section = $manifest.($spec.Manifest.SectionName)
        if (-not $section -or -not $section.pythonExePath) { return $false }
        $exe = Join-Path $BundleRoot ($section.pythonExePath -replace '/', '\')
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { return $false }
        # A bundle staged before the launcher strip carries RECORD hashes that name this machine,
        # so it cannot be trusted against the committed manifest: it is re-staged, not reused.
        $packages = Join-Path $BundleRoot ("runtime/$($spec.Name)/packages")
        if (-not (Test-VendoredConsoleScriptsAbsent -PackagesRoot $packages)) {
            Write-Host "worker bundle is stale: $packages still holds pip console-script launchers"
            return $false
        }
    }
    return $true
}

<#
.SYNOPSIS
    Assembles the pinned worker bundles under .work/scratch/worker-bundle and emits build/worker-manifest.json.

.DESCRIPTION
    Loaded by build/Invoke-Build.ps1 and, for Get-WorkerPins, by build/Invoke-Checks.ps1.
    It never emits anything at load.

    Build-time acquisition only: every download lands in .work/cache/downloads and is
    hash-checked against the pins below; every wheel resolves from PyPI into a fresh scratch
    tree, which then replaces the runtime's cache vendor tree in one move, with caches
    redirected into the two work roots. The released application performs zero downloads at
    runtime.

    build/BuildHarness.ps1 sets the tool environment before any child runs and loads the one
    bounded process runner: every child runs through build/core/ProcessRunner.ps1 with a finite
    wall-clock deadline and kill-on-close job ownership, so deadline expiry terminates the
    whole process tree and is a named failure.

    Worker runtimes are assembled by build/bundle/WorkerRuntimeRail.ps1 from the spec records in
    build/bundle/WorkerRuntimes.ps1. This file owns the product-wide assets (models, HF snapshots,
    spaCy pipeline) and the manifest, and never repeats per-runtime assembly.

    Output layout mirrors the portable <APP> folder:
      .work/scratch/worker-bundle/runtime/<name>/     embeddable CPython + vendored packages (+ ._pth)
      .work/scratch/worker-bundle/workers/<name>/     worker source
      .work/scratch/worker-bundle/models/booknlp/big/ three big checkpoints
      .work/scratch/worker-bundle/models/huggingface/ pinned offline HF snapshots
      .work/scratch/worker-bundle/models/spacy/       en_core_web_sm pipeline extracted from its wheel

    The runtime packages directory links every file from the runtime's cache vendor tree, so a
    staged bundle shares those bytes and holds no copy. A resolve builds that tree from an empty
    scratch tree and invalidates the staged runtime before the swap, so a stale bundle runtime
    is never reused after the vendor tree changes.

    The manifest pins every shipped asset at its exact production-relative path with bytes and
    SHA-256 (interpreter, ._pth, package RECORDs, patched files, checkpoints, HF snapshot files,
    the spaCy pipeline tree). "Anywhere hash-match" is never accepted: a pin is satisfied only
    by the pinned content at the pinned path.

    Clear the bundle with build/Clear-Work.ps1, which keeps .work/cache and so
    rebuilds from the cached downloads.

.PARAMETER Repo
    The repository root.

.PARAMETER Paths
    The initialized harness record from Initialize-BuildHarness.

.PARAMETER ForceResolve
    Re-resolves the package sets even when the vendor trees already satisfy their pins.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Build.ps1 -WorkerManifest
#>
function Install-WorkerBundle {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] $Paths,
        [switch]$ForceResolve
    )

    $work = $Paths.Work
    $downloads = $Paths.CacheDownloads
    $vendor = $Paths.CacheVendor
    $bundle = $Paths.ScratchWorkerBundle
    $temp = $Paths.Temp
    $buildPython = Join-Path $Paths.CachePython 'build/python.exe'
    if (-not $ForceResolve -and
        (Test-WorkerBundleStaged -BundleRoot $bundle -ManifestPath (Join-Path $Repo 'build/worker-manifest.json'))) {
        Write-Host "worker bundle already staged: $bundle"
        return
    }

    # --- Pinned artifacts: one table, one downloader. ---
    $pinsByName = Get-WorkerPinnedDownloads -Paths $Paths

    # --- Build-time interpreter: embeddable + pip, kept inside the cache root, never shipped. ---
    $buildPythonDir = Join-Path $Paths.CachePython 'build'
    if (-not (Test-Path $buildPython)) {
        New-Item -ItemType Directory -Force -Path $buildPythonDir | Out-Null
        Expand-Archive -Force (Join-Path $downloads 'python-3.12.10-embed-amd64.zip') $buildPythonDir
        # The build interpreter needs pip; the shipped runtimes keep the locked-down ._pth.
        Set-Content -Path (Join-Path $buildPythonDir 'python312._pth') -Value "python312.zip`n.`nLib\site-packages`nimport site" -Encoding ASCII
        # get-pip bootstraps pip, and --no-index --find-links makes it install the pinned wheel
        # instead of whatever PyPI serves today: pip writes every package RECORD, so an unpinned
        # pip makes the committed manifest disagree with a rebuild on the next machine.
        $bootstrap = Invoke-TreeProcess -FilePath $buildPython -ArgumentList @(
            (Join-Path $downloads 'get-pip.py'),
            '--no-index', '--find-links', $downloads, 'pip==26.2.2') `
            -WorkingDirectory $buildPythonDir -DeadlineSeconds 1800 `
            -StdoutFile (Join-Path $temp 'get-pip.out') -StderrFile (Join-Path $temp 'get-pip.err')
        if ($bootstrap.ExitCode -ne 0) { throw "pip bootstrap failed (exit $($bootstrap.ExitCode)): $($bootstrap.StdErr)" }
        Get-Content (Join-Path $temp 'get-pip.out') -Tail 1 | Write-Host
    }

    # --- Worker runtimes: one generic rail, one spec record per runtime. ---
    $specs = @(Get-WorkerRuntimeSpecs)
    $runtimeRecords = [System.Collections.Generic.List[object]]::new()
    foreach ($spec in $specs) {
        $context = @{
            Repo          = $repo
            Work          = $work
            Downloads     = $downloads
            Temp          = $temp
            CacheVendor   = $vendor
            ScratchVendor = Join-Path $temp 'vendor'
            Bundle        = $bundle
            Runtime       = Join-Path $bundle ("runtime/" + $spec.Name)
            Workers       = Join-Path $bundle ("workers/" + $spec.Name)
            ProbeRoot     = Join-Path $paths.ScratchProbe 'isolation-probe'
            BuildPython   = $buildPython
        }
        [void]$runtimeRecords.Add((Invoke-WorkerRuntimeAssembly -Spec $spec -Context $context -Pins $pinsByName -ForceResolve:$ForceResolve))
    }

    # --- Models: three big checkpoints, offline HF snapshots, spaCy pipeline. ---
    $models = Join-Path $bundle 'models'
    Remove-Item $models -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path (Join-Path $models 'booknlp/big') | Out-Null
    foreach ($name in @('entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model', 'coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model', 'speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model')) {
        New-BuildHardLink -Source (Join-Path $downloads $name) -Destination (Join-Path $models "booknlp/big/$name")
    }

    # HF cache layout: refs/main names the pinned commit; the snapshot carries the pinned files.
    $hfSnapshotSpecs = @(
        @{ repo = 'google/bert_uncased_L-6_H-768_A-12'; commit = 'c132ecc85d3d73b460b741cc50aa9ed18446c335'; files = @{ 'config.json' = 'hf_L6_config.json'; 'vocab.txt' = 'hf_L6_vocab.txt'; 'pytorch_model.bin' = 'hf_L6_pytorch_model.bin' } }
        @{ repo = 'google/bert_uncased_L-12_H-768_A-12'; commit = 'cc478efa3482fefe275eb2733363db9713d499ef'; files = @{ 'config.json' = 'hf_L12_config.json'; 'vocab.txt' = 'hf_L12_vocab.txt'; 'pytorch_model.bin' = 'hf_L12_pytorch_model.bin' } }
        @{ repo = 'k2-fsa/OmniVoice'; commit = 'c5fdb5ccb189668d56333f77ba2629f4cd7535f4'; files = @{
                'config.json'                              = 'omni_config.json'
                'model.safetensors'                        = 'omni_model.safetensors'
                'tokenizer.json'                           = 'omni_tokenizer.json'
                'tokenizer_config.json'                    = 'omni_tokenizer_config.json'
                'chat_template.jinja'                      = 'omni_chat_template.jinja'
                'audio_tokenizer/config.json'              = 'omni_audio_tokenizer_config.json'
                'audio_tokenizer/model.safetensors'        = 'omni_audio_tokenizer_model.safetensors'
                'audio_tokenizer/preprocessor_config.json' = 'omni_audio_tokenizer_preprocessor_config.json'
            } 
        }
    )
    foreach ($spec in $hfSnapshotSpecs) {
        $repoDir = Join-Path $models ("huggingface/hub/models--" + ($spec.repo -replace '/', '--'))
        New-Item -ItemType Directory -Force -Path (Join-Path $repoDir 'refs') | Out-Null
        Set-Content -Path (Join-Path $repoDir 'refs/main') -Value $spec.commit -NoNewline -Encoding ASCII
        $snapshot = Join-Path $repoDir ("snapshots/" + $spec.commit)
        New-Item -ItemType Directory -Force -Path $snapshot | Out-Null
        foreach ($fileName in @($spec.files.Keys | Sort-Object)) {
            New-BuildHardLink -Source (Join-Path $downloads $spec.files[$fileName]) -Destination (Join-Path $snapshot $fileName)
        }
    }

    # Fresh extraction state: a stale spacy-model staging tree from an earlier run mixes old files
    # into the wheel layout and breaks the flatten step.
    $spacyStaging = Join-Path $temp 'spacy-model'
    Remove-Item $spacyStaging -Recurse -Force -ErrorAction SilentlyContinue
    Expand-Archive -Force (Join-Path $downloads 'en_core_web_sm-3.8.0-py3-none-any.whl') $spacyStaging
    New-Item -ItemType Directory -Force -Path (Join-Path $models 'spacy') | Out-Null
    Remove-Item (Join-Path $models 'spacy/en_core_web_sm') -Recurse -Force -ErrorAction SilentlyContinue
    Move-Item (Join-Path $spacyStaging 'en_core_web_sm') (Join-Path $models 'spacy/en_core_web_sm')
    # The wheel's package dir nests a duplicate loadable pipeline in a versioned subfolder; the app
    # and worker load the model by explicit path (spacy.load), which requires config.cfg at the root.
    $stagedModel = Join-Path $models 'spacy/en_core_web_sm'
    if (-not (Test-Path (Join-Path $stagedModel 'config.cfg'))) {
        $versioned = @(Get-ChildItem $stagedModel -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'config.cfg') })
        if ($versioned.Count -ne 1) { throw 'spaCy wheel layout unexpected: no single versioned model folder with config.cfg.' }
        foreach ($nested in @(Get-ChildItem (Join-Path $versioned[0].FullName '*') -Force)) {
            Move-Item $nested.FullName $stagedModel -Force
        }
        Remove-Item $versioned[0].FullName -Recurse -Force
    }
    if (-not (Test-Path (Join-Path $stagedModel 'config.cfg'))) { throw 'staged spaCy model lacks config.cfg.' }

    # --- Manifest: exact interpreter/package/model pins and hashes (worker portion of the build). ---
    # Every shipped asset is pinned at its exact production-relative path (bytes + SHA-256) in the
    # top-level "pins" array; the published app and the C# runtime verify exactly those paths.
    $manifestPins = [System.Collections.Generic.List[object]]::new()
    # Keyed by runtime name: a runtime that owns no patch (the CUDA provider ships upstream
    # bytes unchanged) contributes no entry, so worker-manifest.json never carries an empty patch.
    $patchEntries = [ordered]@{}
    foreach ($spec in $specs) {
        if (-not ($spec.ContainsKey('Patch') -and $spec.Patch)) { continue }
        $patchEntries[$spec.Name] = [ordered]@{
            source  = $spec.Patch.Source
            targets = @()
        }
    }
    $manifest = [ordered]@{
        # No timestamp: every field here must be a function of the pins alone, or the committed
        # file would differ on each machine and every rebuild would leave the tree dirty. Git
        # answers "when" for the record.
        # The fixed key order is the published manifest layout. Each runtime section and package
        # map is filled from its spec record below; a further spec appends its own keys at the end.
        interpreter  = [ordered]@{}
        packages     = [ordered]@{}
        edgePackages = [ordered]@{}
        edge         = [ordered]@{}
        patches      = @($patchEntries.Values)
        models       = [ordered]@{}
        spacyModel   = [ordered]@{
            name      = 'en_core_web_sm-3.8.0'
            wheel     = 'en_core_web_sm-3.8.0-py3-none-any.whl'
            sha256    = $pinsByName['en_core_web_sm-3.8.0-py3-none-any.whl'].sha256
            loadedVia = 'explicit model location models/spacy/en_core_web_sm'
            path      = 'models/spacy/en_core_web_sm'
        }
        layout       = [ordered]@{
            runtime     = 'runtime/booknlp (embeddable CPython, packages, native DLLs)'
            workers     = 'workers/booknlp (worker.py, protocol.py, analysis.py, booknlp_result.py)'
            checkpoints = 'models/booknlp/big'
            huggingface = 'models/huggingface (offline refs/snapshots cache)'
            spacy       = 'models/spacy/en_core_web_sm'
            edge        = 'runtime/edge (embeddable CPython, vendored edge-tts) + workers/edge'
            omnivoice   = 'runtime/omnivoice (embeddable CPython, vendored CUDA torch) + workers/omnivoice'
        }
    }
    foreach ($spec in $specs) {
        foreach ($key in @($spec.Manifest.SectionName, $spec.Manifest.PackagesKey)) {
            if (-not $manifest.Contains($key)) { $manifest[$key] = [ordered]@{} }
        }
    }
    for ($index = 0; $index -lt $specs.Count; $index++) {
        Add-WorkerRuntimeManifestPins -Spec $specs[$index] -Runtime $runtimeRecords[$index] `
            -Manifest $manifest -PatchEntry $patchEntries[$specs[$index].Name] -ManifestPins $manifestPins -Pins $pinsByName
    }

    # Model pins: exact production paths, including the HF snapshot layout.
    foreach ($name in @('entities_google_bert_uncased_L-6_H-768_A-12-v1.0.model', 'coref_google_bert_uncased_L-12_H-768_A-12-v1.0.model', 'speaker_google_bert_uncased_L-12_H-768_A-12-v1.0.1.model')) {
        $manifest.models[$name] = [ordered]@{
            path   = "models/booknlp/big/$name"
            sha256 = $pinsByName[$name].sha256
            bytes  = (Get-Item (Join-Path $downloads $name)).Length
        }
        Add-WorkerManifestPin -ManifestPins $manifestPins -Path "models/booknlp/big/$name" -File (Join-Path $models "booknlp/big/$name") -What "BookNLP checkpoint $name"
    }
    foreach ($spec in $hfSnapshotSpecs) {
        $repoDirName = "models--" + ($spec.repo -replace '/', '--')
        foreach ($fileName in @($spec.files.Keys | Sort-Object)) {
            $downloadName = $spec.files[$fileName]
            $productionPath = "models/huggingface/hub/$repoDirName/snapshots/$($spec.commit)/$fileName"
            $productionFile = Join-Path (Join-Path (Join-Path (Join-Path $models 'huggingface/hub') $repoDirName) "snapshots/$($spec.commit)") $fileName
            $manifest.models[$downloadName] = [ordered]@{
                path   = $productionPath
                sha256 = $pinsByName[$downloadName].sha256
                bytes  = (Get-Item (Join-Path $downloads $downloadName)).Length
            }
            Add-WorkerManifestPin -ManifestPins $manifestPins -Path $productionPath -File $productionFile -What "HF snapshot $downloadName"
        }
    }

    # spaCy pipeline pins: every shipped file of the staged model at its exact production path.
    foreach ($modelFile in @(Get-ChildItem $stagedModel -Recurse -File | Sort-Object FullName)) {
        $relative = $modelFile.FullName.Substring($stagedModel.Length).TrimStart('\').Replace('\', '/')
        Add-WorkerManifestPin -ManifestPins $manifestPins -Path "models/spacy/en_core_web_sm/$relative" -File $modelFile.FullName -What "spaCy pipeline file $relative"
    }

    $manifest.pins = $manifestPins
    # The manifest is a committed record, so it is written with LF like every other tracked file:
    # Set-Content would emit CRLF on this platform and leave the working copy at odds with the index.
    $manifestText = ($manifest | ConvertTo-Json -Depth 6) -replace "`r`n", "`n"
    [System.IO.File]::WriteAllText((Join-Path $repo 'build/worker-manifest.json'), $manifestText + "`n", [System.Text.UTF8Encoding]::new($false))

    Write-Host "Worker bundle ready: $bundle ($($manifestPins.Count) pinned production assets)"
    Write-Host 'Manifest: build/worker-manifest.json'
}
