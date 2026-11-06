<#
.SYNOPSIS
    The synthetic proof of the whole manifest: Invoke-BundleManifestSelfTest. The worker manifest's
    spaCy pin is proven beside it by Invoke-WorkerManifestSpacyPinSelfTest, against the committed
    record rather than a synthetic release.

.DESCRIPTION
    Loaded last by build/bundle/BundleManifest.ps1, after every function it exercises. It writes the smallest
    release the layout table, the purity scan and every section accept, records it, re-verifies it, and
    then proves one named rejection per defect class: a flipped byte, a deleted pin, a wrong layout
    kind, a deleted Phonon voice tensor, a deleted second-component tool, a deleted Phonon library,
    a library file no pin records, an unpinned publish output, an unpinned embed file, an unpinned
    worker source file and a drifted Phonon component byte total. The RECORD rule adds
    four more: a wrong recorded size, a wrong recorded hash, an entry that escapes the packages root
    and an unsupported hash prefix. Those four are proven against Test-PackageRecordTree directly,
    because a mutated RECORD fails the manifest's own RECORD digest rule first. The bytecode-free
    rule's one proof is the staging scan, proven against Assert-WorkerBundleBytecodeFree directly
    for the same reason.
    The fast path is proven beside the defect classes: a no-change verify performs one
    enumeration and zero hashes, while size-changed, mtime-changed and new files are hashed
    and a same-length swap with a preserved mtime passes silently.
#>
# Writes a RECORD line for one file, the way pip does for a --target install.
function New-BundleSelfTestRecordLine {
    param([Parameter(Mandatory)] [string]$Root, [Parameter(Mandatory)] [string]$Relative)
    $full = Join-Path $Root ($Relative -replace '/', '\')
    $hash = [System.Security.Cryptography.SHA256]::Create().ComputeHash([System.IO.File]::ReadAllBytes($full))
    $url = [System.Convert]::ToBase64String($hash).Replace('+', '-').Replace('/', '_').TrimEnd('=')
    return ('{0},sha256={1},{2}' -f $Relative, $url, [long](Get-Item -LiteralPath $full).Length)
}

<#
.SYNOPSIS
    Synthetic proof of the manifest, the RECORD rule and the staging bytecode scan: acceptance of a
    two-component Phonon stage, then one named rejection per defect class, namely a flipped byte, a
    deleted pin, a wrong layout kind, a deleted Phonon voice tensor, a deleted second-component tool,
    a deleted Phonon library, a library file no pin records and a drifted Phonon component byte
    total, a wrong RECORD size, a wrong RECORD hash, a RECORD entry that escapes the packages
    root, an unsupported RECORD hash and a planted __pycache__/x.pyc, plus the fast-path proofs:
    one enumeration and zero hashes on a no-change verify, named refusals for a size-changed
    and a new file, one hash for an mtime-touched file, and a silent pass for a same-length
    swap with the mtime restored.
#>
function Invoke-BundleManifestSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $root = Join-Path $TempDir 'bundle-manifest-selftest'
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
    $release = Join-Path $root 'release'
    $utf8 = New-Object System.Text.UTF8Encoding -ArgumentList $false
    function New-FixtureFile {
        param([string]$Relative, [string]$Content = 'fixture')
        $full = Join-Path $release ($Relative -replace '/', '\')
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $full) | Out-Null
        [System.IO.File]::WriteAllText($full, $Content, $utf8)
    }
    # Proves every mutation is refused by name. Each one is applied, verified and reverted, so the
    # fixture is intact for the next mutation and for the final acceptance run.
    function Assert-FixtureRefusals {
        param([object[]]$Mutations, [scriptblock]$Verify, [string]$Label)
        foreach ($mutation in $Mutations) {
            & $mutation.apply
            $message = ''
            try { & $Verify }
            catch { $message = [string]$_.Exception.Message }
            & $mutation.revert
            if (-not $message) { throw "${Label}: '$($mutation.name)' was accepted; the verifier does not catch it." }
            # Offender paths come back with the platform separator, while needles stay manifest-relative.
            $normalized = $message -replace '\\', '/'
            if (@($mutation.needles | Where-Object { $normalized -notmatch [regex]::Escape($_) }).Count -gt 0) {
                throw "${Label}: '$($mutation.name)' failed for the wrong reason: $message"
            }
        }
    }
    # The smallest release the layout table, the purity scan and every section accept.
    $checkpoint = 'models/booknlp/big/fixture_checkpoint.model'
    $dist = 'fixturepkg-1.0.0.dist-info'
    foreach ($path in @('StoneText.exe', 'StoneText.dll', 'hostfxr.dll', 'worker-manifest.json',
            'workers/shared/protocol.py', 'workers/booknlp/analysis.py', 'runtime/ffmpeg/ffmpeg.exe', 'runtime/ffmpeg/ffprobe.exe',
            'runtime/booknlp/packages/fixturepkg/patched.py', 'models/spacy/en_core_web_sm/config.cfg', $checkpoint,
            'models/huggingface/hub/models--fixture--bert/snapshots/abc123/config.json',
            'runtime/booknlp/python312.zip', 'runtime/edge/python312.zip',
            'System.Text.Json.dll', 'cs/System.Text.Json.resources.dll')) {
        New-FixtureFile $path
    }
    New-FixtureFile 'StoneText.deps.json' '{"targets":{".NETCoreApp,Version=v10.0":{"Fixture/1.0.0":{"runtime":{"System.Text.Json.dll":{},"cs/System.Text.Json.resources.dll":{}}}}}}'
    New-FixtureFile 'StoneText.runtimeconfig.json' ('{"runtimeOptions":{"includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.13"}]}}')
    New-FixtureFile 'config.json' '{ "schema_version": 2, "data_root": "" }'
    New-FixtureFile 'models/huggingface/hub/models--fixture--bert/refs/main' 'abc123'
    # The staged Phonon runtime: two components, each with its own tool, native library, model
    # file and a catalog naming its two tensors, so dropping any one of them is a visible failure.
    foreach ($path in @('runtime/phonon/ptts.exe', 'runtime/phonon/ptts-common.dll',
            'runtime/phonon/model/model.q8.gguf',
            'runtime/phonon/voices/fixture_a.safetensors', 'runtime/phonon/voices/fixture_b.safetensors',
            'runtime/phonon-cuda/ptts-cuda.exe', 'runtime/phonon-cuda/ptts-cuda-common.dll',
            'runtime/phonon-cuda/model/model.safetensors',
            'runtime/phonon-cuda/voices/fixture_c.safetensors', 'runtime/phonon-cuda/voices/fixture_d.safetensors')) {
        New-FixtureFile $path
    }
    New-FixtureFile 'runtime/phonon/voices.jsonl' (@(
            '{"voice_id":"fixture_a","filename":"voices/fixture_a.safetensors"}'
            '{"voice_id":"fixture_b","filename":"voices/fixture_b.safetensors"}'
        ) -join "`n")
    New-FixtureFile 'runtime/phonon-cuda/voices.jsonl' (@(
            '{"voice_id":"fixture_c","filename":"voices/fixture_c.safetensors"}'
            '{"voice_id":"fixture_d","filename":"voices/fixture_d.safetensors"}'
        ) -join "`n")
    $packageMaps = @{}
    foreach ($name in @('booknlp', 'edge', 'omnivoice', 'stt')) {
        $packages = "runtime/$name/packages"
        foreach ($path in @("workers/$name/worker.py", "workers/$name/protocol.py",
                "runtime/$name/python.exe", "$packages/fixturepkg/__init__.py", "$packages/$dist/METADATA")) {
            New-FixtureFile $path
        }
        New-FixtureFile "runtime/$name/python312._pth" `
        ((@('python312.zip', '.', 'packages', "../../workers/$name") -join "`n") + "`n")
        # The RECORD is written after the files it describes, exactly as pip does.
        $lines = (New-BundleSelfTestRecordLine -Root "$release/$packages" -Relative 'fixturepkg/__init__.py'),
        (New-BundleSelfTestRecordLine -Root "$release/$packages" -Relative "$dist/METADATA"), "$dist/RECORD,,"
        New-FixtureFile "$packages/$dist/RECORD" (($lines -join "`n") + "`n")
        $packageMaps[$name] = @{ $dist = @{ distribution = 'fixturepkg'; version = '1.0.0'; path = "$packages/$dist" } }
    }
    # The three manifests the writer consumes, written beside the fixture release.
    $documents = @{
        'publish.json'         = @{ sdkMinVersion = '10.0.303'; runtimeVersion = '10.0.13'; runtimeIdentifier = 'win-x64'; configuration = 'Release' }
        'ffmpeg-manifest.json' = @{ version = 'fixture'; staged_path = 'runtime/ffmpeg'; required_encoder = 'libopus'
            tools = @(@{ name = 'ffmpeg.exe' }, @{ name = 'ffprobe.exe' })
        }
        'phonon-manifest.json' = @{ schema_version = 3
            components                             = @(
                @{ id = 'cpu'; version = 'fixture-0.0.0'; reported_version = 'ptts 0.0.0'; staged_path = 'runtime/phonon'
                    tools     = @(@{ name = 'ptts.exe' })
                    libraries = @(@{ name = 'ptts-common.dll' })
                    model     = @{ directory = 'model'; files = @(@{ name = 'model.q8.gguf' }) }
                    catalog   = @{ name = 'voices.jsonl'; directory = 'voices'
                        voices = @(
                            @{ voice_id = 'fixture_a'; filename = 'voices/fixture_a.safetensors' }
                            @{ voice_id = 'fixture_b'; filename = 'voices/fixture_b.safetensors' }
                        )
                    }
                }
                @{ id = 'cuda'; version = 'fixture-0.0.0'; reported_version = 'ptts-cuda 0.0.0'; staged_path = 'runtime/phonon-cuda'
                    tools     = @(@{ name = 'ptts-cuda.exe' })
                    libraries = @(@{ name = 'ptts-cuda-common.dll' })
                    model     = @{ directory = 'model'; files = @(@{ name = 'model.safetensors' }) }
                    catalog   = @{ name = 'voices.jsonl'; directory = 'voices'
                        voices = @(
                            @{ voice_id = 'fixture_c'; filename = 'voices/fixture_c.safetensors' }
                            @{ voice_id = 'fixture_d'; filename = 'voices/fixture_d.safetensors' }
                        )
                    }
                }
            )
        }
        'worker-manifest.json' = [ordered]@{
            interpreter = @{ pythonExePath = 'runtime/booknlp/python.exe'; pthPath = 'runtime/booknlp/python312._pth' }
            edge        = @{ pythonExePath = 'runtime/edge/python.exe'; pthPath = 'runtime/edge/python312._pth' }
            omnivoice   = @{ pythonExePath = 'runtime/omnivoice/python.exe'; pthPath = 'runtime/omnivoice/python312._pth' }
            stt         = @{ pythonExePath = 'runtime/stt/python.exe'; pthPath = 'runtime/stt/python312._pth' }
            packages    = $packageMaps['booknlp']; edgePackages = $packageMaps['edge']
            omnivoicePackages = $packageMaps['omnivoice']; sttPackages = $packageMaps['stt']
            patches     = @(@{ source = 'build/patches/fixture.py'
                    targets           = @(@{ path = 'runtime/booknlp/packages/fixturepkg/patched.py' }) 
                })
            models      = @{ fixture_checkpoint = @{ path = $checkpoint } }
            spacyModel  = @{ name = 'fixture'; path = 'models/spacy/en_core_web_sm' }
            pins        = @(@{ path = 'runtime/booknlp/python.exe' })
        }
    }
    $documents.Keys | ForEach-Object { $documents[$_] | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $root $_) -Encoding UTF8 }
    # The one SDK rule, proven at the seam both the gate and the manifest verifier call.
    $sdkCases = @(
        @{ version = '10.0.303'; accepted = $true }
        @{ version = '10.0.400'; accepted = $true }
        @{ version = '10.1.0'; accepted = $true }
        @{ version = '10.0.100'; accepted = $false }
        @{ version = '9.0.100'; accepted = $false }
        @{ version = '11.0.100'; accepted = $false }
    )
    foreach ($case in $sdkCases) {
        $accepted = Test-BuildSdkVersion -Version ([string]$case.version) -Minimum '10.0.303'
        if ($accepted -ne [bool]$case.accepted) {
            throw "SDK policy self-test: Test-BuildSdkVersion judged $($case.version) against 10.0.303 as $accepted, expected $($case.accepted)."
        }
    }
    $manifestPath = Join-Path $release 'bundle-manifest.json'
    $null = Write-BundleManifest -Release $release -PublishManifestPath (Join-Path $root 'publish.json') `
        -WorkerManifestPath (Join-Path $root 'worker-manifest.json') -FfmpegManifestPath (Join-Path $root 'ffmpeg-manifest.json') `
        -PhononManifestPath (Join-Path $root 'phonon-manifest.json') `
        -OutputPath $manifestPath -SdkVersion '10.0.303'
    Assert-BundleManifest -Release $release -ManifestPath $manifestPath | Out-Null

    # Fast-path proof (a): one enumeration and zero hashes on a no-change verify. Both wrappers
    # observe the seams the verifier must go through, so the counts are what it actually did.
    $hashCount = @{ count = 0 }
    $innerHash = (Get-Command Get-BuildSha256 -CommandType Function).ScriptBlock
    function Get-BuildSha256 {
        param([Parameter(Mandatory)] [string]$Path)
        $hashCount.count++
        & $innerHash $Path
    }
    $indexCount = @{ count = 0; files = 0 }
    $innerIndex = (Get-Command Get-BundleDiskIndex -CommandType Function).ScriptBlock
    function Get-BundleDiskIndex {
        param([Parameter(Mandatory)] [string]$Release)
        $indexCount.count++
        $listing = @(& $innerIndex $Release)
        $indexCount.files = $listing.Count
        $listing
    }
    Assert-BundleManifest -Release $release -ManifestPath $manifestPath | Out-Null
    if ($indexCount.count -ne 1) {
        throw "bundle manifest self-test: no-change verify enumerated the release $($indexCount.count) times, expected once."
    }
    if ($hashCount.count -ne 0) {
        throw "bundle manifest self-test: no-change verify hashed $($hashCount.count) files, expected zero."
    }
    Write-Host ("bundle manifest fast verify: one enumeration of {0} files, zero Get-BuildSha256 calls on a no-change verify." -f $indexCount.files)

    # A newer SDK inside the accepted range must verify, and the manifest must record it.
    $newerSdkManifestPath = Join-Path $root 'bundle-manifest-10.0.400.json'
    $null = Write-BundleManifest -Release $release -PublishManifestPath (Join-Path $root 'publish.json') `
        -WorkerManifestPath (Join-Path $root 'worker-manifest.json') -FfmpegManifestPath (Join-Path $root 'ffmpeg-manifest.json') `
        -PhononManifestPath (Join-Path $root 'phonon-manifest.json') `
        -OutputPath $newerSdkManifestPath -SdkVersion '10.0.400'
    Assert-BundleManifest -Release $release -ManifestPath $newerSdkManifestPath | Out-Null

    $manifestBytes = [System.IO.File]::ReadAllBytes($manifestPath)

    $checkpointFull = Join-Path $release ($checkpoint -replace '/', '\')
    $checkpointBytes = [System.IO.File]::ReadAllBytes($checkpointFull)
    $pycache = Join-Path $release 'runtime/edge/packages/fixturepkg/__pycache__'
    $pycacheFile = Join-Path $pycache 'x.pyc'
    $depsFull = Join-Path $release 'StoneText.deps.json'
    $depsBytes = [System.IO.File]::ReadAllBytes($depsFull)
    $voiceFull = Join-Path $release 'runtime/phonon/voices/fixture_a.safetensors'
    $voiceBytes = [System.IO.File]::ReadAllBytes($voiceFull)
    $cudaToolFull = Join-Path $release 'runtime/phonon-cuda/ptts-cuda.exe'
    $cudaToolBytes = [System.IO.File]::ReadAllBytes($cudaToolFull)
    $libraryFull = Join-Path $release 'runtime/phonon/ptts-common.dll'
    $libraryBytes = [System.IO.File]::ReadAllBytes($libraryFull)
    $unpinnedFull = Join-Path $release 'runtime/phonon/unpinned.dll'
    $mutations = @(
        @{ name = 'flipped byte in a pinned file'; needles = @('sha256', $checkpoint)
            apply  = { $copy = [byte[]]$checkpointBytes.Clone(); $copy[0] = $copy[0] -bxor 0xFF; [System.IO.File]::WriteAllBytes($checkpointFull, $copy) }
            revert = { [System.IO.File]::WriteAllBytes($checkpointFull, $checkpointBytes) } 
        }
        @{ name = 'deleted pinned file'; needles = @('missing', $checkpoint)
            apply  = { Remove-Item -LiteralPath $checkpointFull -Force }
            revert = { [System.IO.File]::WriteAllBytes($checkpointFull, $checkpointBytes) } 
        }
        @{ name = 'wrong layout kind'; needles = @('holds a directory there', 'StoneText.deps.json')
            apply  = { Remove-Item -LiteralPath $depsFull -Force; New-Item -ItemType Directory -Force -Path $depsFull | Out-Null }
            revert = { Remove-Item -LiteralPath $depsFull -Recurse -Force; [System.IO.File]::WriteAllBytes($depsFull, $depsBytes) }
        }
        @{ name = 'deleted Phonon voice tensor'; needles = @('missing', 'fixture_a.safetensors')
            apply  = { Remove-Item -LiteralPath $voiceFull -Force }
            revert = { [System.IO.File]::WriteAllBytes($voiceFull, $voiceBytes) } 
        }
        @{ name = 'deleted second component tool'; needles = @('missing', 'ptts-cuda.exe')
            apply  = { Remove-Item -LiteralPath $cudaToolFull -Force }
            revert = { [System.IO.File]::WriteAllBytes($cudaToolFull, $cudaToolBytes) } 
        }
        @{ name = 'deleted Phonon library'; needles = @('missing', 'ptts-common.dll')
            apply  = { Remove-Item -LiteralPath $libraryFull -Force }
            revert = { [System.IO.File]::WriteAllBytes($libraryFull, $libraryBytes) } 
        }
        @{ name = 'unpinned Phonon library file'; needles = @('does not record', 'unpinned.dll')
            apply  = { [System.IO.File]::WriteAllText($unpinnedFull, 'fixture', $utf8) }
            revert = { Remove-Item -LiteralPath $unpinnedFull -Force } 
        }
        @{ name = 'unpinned publish output file'; needles = @('does not record', 'Evil.Publish.dll')
            apply  = { [System.IO.File]::WriteAllText((Join-Path $release 'Evil.Publish.dll'), 'fixture', $utf8) }
            revert = { Remove-Item -LiteralPath (Join-Path $release 'Evil.Publish.dll') -Force }
        }
        @{ name = 'unpinned embed file'; needles = @('embed files', 'evil-embed.pyd')
            apply  = { [System.IO.File]::WriteAllText((Join-Path $release 'runtime/booknlp/evil-embed.pyd'), 'fixture', $utf8) }
            revert = { Remove-Item -LiteralPath (Join-Path $release 'runtime/booknlp/evil-embed.pyd') -Force } 
        }
        @{ name = 'unpinned worker source file'; needles = @('does not record', 'evil-worker.py')
            apply  = { [System.IO.File]::WriteAllText((Join-Path $release 'workers/booknlp/evil-worker.py'), 'fixture', $utf8) }
            revert = { Remove-Item -LiteralPath (Join-Path $release 'workers/booknlp/evil-worker.py') -Force }
        }
        @{ name = 'drifted Phonon component byte total'; needles = @("Phonon component 'cuda'", 'sum to')
            apply  = { $document = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
                $component = @($document.phonon.components) | Where-Object { $_.id -eq 'cuda' }
                $component.bytes = [long]$component.bytes + 1
                $utf8NoBom = New-Object System.Text.UTF8Encoding -ArgumentList $false
                [System.IO.File]::WriteAllText($manifestPath, ($document | ConvertTo-Json -Depth 12), $utf8NoBom)
            }
            revert = { [System.IO.File]::WriteAllBytes($manifestPath, $manifestBytes) }
        }
        @{ name = 'SDK below the accepted floor'; needles = @('bundle manifest', '9.0.100')
            apply  = { $document = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
                $document.sdk.observed = '9.0.100'
                $utf8NoBom = New-Object System.Text.UTF8Encoding -ArgumentList $false
                [System.IO.File]::WriteAllText($manifestPath, ($document | ConvertTo-Json -Depth 12), $utf8NoBom)
            }
            revert = { [System.IO.File]::WriteAllBytes($manifestPath, $manifestBytes) }
        }
    )
    Assert-FixtureRefusals -Label 'bundle manifest self-test' -Mutations $mutations `
        -Verify { Assert-BundleManifest -Release $release -ManifestPath $manifestPath | Out-Null }

    # Fast-path proofs (b) and (c): a size-changed file and a new file fail by name, through
    # the same apply/verify/revert loop as the defect classes above.
    $dllFull = Join-Path $release 'StoneText.dll'
    $dllBytes = [System.IO.File]::ReadAllBytes($dllFull)
    $unrecordedFull = Join-Path $release 'extra-unrecorded.txt'
    $fastMutations = @(
        @{ name = 'size-changed file'; needles = @('StoneText.dll', 'bytes')
            apply  = { [System.IO.File]::WriteAllBytes($dllFull, [byte[]]($dllBytes + 0x41)) }
            revert = { [System.IO.File]::WriteAllBytes($dllFull, $dllBytes) }
        }
        @{ name = 'new file'; needles = @('does not record', 'extra-unrecorded.txt')
            apply  = { [System.IO.File]::WriteAllText($unrecordedFull, 'fixture', $utf8) }
            revert = { Remove-Item -LiteralPath $unrecordedFull -Force }
        }
    )
    Assert-FixtureRefusals -Label 'bundle manifest fast verify self-test' -Mutations $fastMutations `
        -Verify { Assert-BundleManifest -Release $release -ManifestPath $manifestPath | Out-Null }

    # The refusal loops above revert content but leave newer mtimes, so re-baseline the sidecar
    # timestamps before counting hashes: the content is intact, only the clock moved.
    Write-BundleMtimeSidecar -DiskIndex @(Get-BundleDiskIndex -Release $release) `
        -OutputPath (Join-Path (Split-Path -Parent $manifestPath) $script:BundleMtimeSidecarFileName)
    # An mtime-changed file with identical bytes still verifies, and the verifier hashes exactly
    # that one file to prove it rather than trusting the timestamp.
    $hashBefore = $hashCount.count
    $dllMtime = (Get-Item -LiteralPath $dllFull).LastWriteTimeUtc
    (Get-Item -LiteralPath $dllFull).LastWriteTimeUtc = $dllMtime.AddHours(1)
    Assert-BundleManifest -Release $release -ManifestPath $manifestPath | Out-Null
    if (($hashCount.count - $hashBefore) -ne 1) {
        throw "bundle manifest self-test: mtime-touched StoneText.dll hashed $($hashCount.count - $hashBefore) files, expected exactly one."
    }
    (Get-Item -LiteralPath $dllFull).LastWriteTimeUtc = $dllMtime

    # A same-length byte swap with the mtime restored passes silently with zero hashes: recovery
    # is nuke-and-relink, never content heuristics.
    $hashBefore = $hashCount.count
    $swapped = [byte[]]$dllBytes.Clone()
    $swapped[0] = $swapped[0] -bxor 0xFF
    [System.IO.File]::WriteAllBytes($dllFull, $swapped)
    (Get-Item -LiteralPath $dllFull).LastWriteTimeUtc = $dllMtime
    Assert-BundleManifest -Release $release -ManifestPath $manifestPath | Out-Null
    if (($hashCount.count - $hashBefore) -ne 0) {
        throw "bundle manifest self-test: same-length swap with preserved mtime hashed $($hashCount.count - $hashBefore) files, expected zero."
    }
    [System.IO.File]::WriteAllBytes($dllFull, $dllBytes)
    (Get-Item -LiteralPath $dllFull).LastWriteTimeUtc = $dllMtime

    # The bytecode-free rule's one proof is the staging scan, exercised directly against
    # Assert-WorkerBundleBytecodeFree for the same reason the RECORD refusals are direct.
    $bytecodeMutations = @(
        @{ name = 'planted __pycache__/x.pyc'; needles = @('bytecode', 'runtime/edge/packages/fixturepkg/__pycache__/x.pyc')
            apply  = { New-Item -ItemType Directory -Force -Path $pycache | Out-Null
                [System.IO.File]::WriteAllBytes($pycacheFile, [byte[]](0x42, 0x43, 0x0D, 0x0A, 0x00, 0x00, 0x00, 0x00))
            }
            revert = { Remove-Item -LiteralPath $pycache -Recurse -Force }
        }
    )
    Assert-FixtureRefusals -Label 'worker bundle staging scan self-test' -Mutations $bytecodeMutations `
        -Verify { Assert-WorkerBundleBytecodeFree -Root $release }

    # A mutated RECORD fails the manifest's own RECORD digest rule first, so the four RECORD refusals
    # are proven against the shared verifier directly. Both the staged worker bundle and the release
    # call it, so one pass proves the rule for both.
    $packagesRoot = Join-Path $release ('runtime/booknlp/packages' -replace '/', '\')
    $recordFull = Join-Path (Join-Path $packagesRoot $dist) 'RECORD'
    $recordBytes = [System.IO.File]::ReadAllBytes($recordFull)
    $recordLines = @([System.IO.File]::ReadAllLines($recordFull))
    $recordMutations = @(
        @{ name = 'wrong RECORD size'; needles = @('RECORD records 999', 'fixturepkg/__init__.py')
            apply  = { $lines = @($recordLines); $lines[0] = $lines[0] -replace ',\d+$', ',999'; [System.IO.File]::WriteAllLines($recordFull, $lines) }
            revert = { [System.IO.File]::WriteAllBytes($recordFull, $recordBytes) }
        }
        @{ name = 'wrong RECORD hash'; needles = @('fixturepkg/__init__.py', 'the shipped package tree is corrupt')
            apply  = { $lines = @($recordLines); $lines[0] = $lines[0] -replace 'sha256=[^,]+', ('sha256=' + ('A' * 43)); [System.IO.File]::WriteAllLines($recordFull, $lines) }
            revert = { [System.IO.File]::WriteAllBytes($recordFull, $recordBytes) }
        }
        @{ name = 'RECORD entry that escapes'; needles = @('RECORD entry fixturepkg/../../escape.py')
            apply  = { [System.IO.File]::WriteAllLines($recordFull, @($recordLines) + 'fixturepkg/../../escape.py,sha256=AAAA,1') }
            revert = { [System.IO.File]::WriteAllBytes($recordFull, $recordBytes) }
        }
        @{ name = 'unsupported RECORD hash'; needles = @('unsupported RECORD hash', 'sha512=AAAA')
            apply  = { $lines = @($recordLines); $lines[1] = $lines[1] -replace 'sha256=[^,]+', 'sha512=AAAA'; [System.IO.File]::WriteAllLines($recordFull, $lines) }
            revert = { [System.IO.File]::WriteAllBytes($recordFull, $recordBytes) }
        }
    )
    Assert-FixtureRefusals -Label 'RECORD self-test' -Mutations $recordMutations `
        -Verify { Test-PackageRecordTree -PackagesRoot $packagesRoot -PatchedRelative @('fixturepkg/patched.py') }

    # A verifier that only ever fails would pass the loops above.
    $accepted = Assert-BundleManifest -Release $release -ManifestPath $manifestPath
    Assert-WorkerBundleBytecodeFree -Root $release
    $acceptedComponents = @($accepted.phonon.components)
    if ($acceptedComponents.Count -ne 2) {
        throw "bundle manifest self-test: acceptance recorded $($acceptedComponents.Count) Phonon components, expected 2."
    }
    $libraryCounts = @($acceptedComponents | ForEach-Object { @($_.libraries).Count })
    if (@($libraryCounts | Where-Object { $_ -ne 1 }).Count -gt 0) {
        throw "bundle manifest self-test: acceptance recorded $($libraryCounts -join ', ') libraries per Phonon component; each fixture component carries one."
    }
    Write-Host ("Bundle manifest self-test passed: acceptance of {0} Phonon components ({1}) + {2} manifest mutations rejected by name ({3})" -f `
            $acceptedComponents.Count, (($acceptedComponents | ForEach-Object { [string]$_.id }) -join ', '),
        $mutations.Count, (($mutations | ForEach-Object { $_.name }) -join ', '))
    Write-Host ("RECORD self-test passed: {0} RECORD mutations rejected by name ({1})." -f $recordMutations.Count, (($recordMutations | ForEach-Object { $_.name }) -join ', '))
    Write-Host ("worker bundle staging scan self-test passed: {0} bytecode mutation rejected by name ({1})." -f $bytecodeMutations.Count, (($bytecodeMutations | ForEach-Object { $_.name }) -join ', '))
}

<#
.SYNOPSIS
    Proves the spaCy pin guard's refusal: a wrong spacyModel.sha256 is rejected, and the refusal
    names both the recorded and the pinned hash.

.DESCRIPTION
    The committed record's acceptance is the Verify block's own Assert-WorkerManifestSpacyPin call
    immediately before this one, so repeating it here would prove the same rule twice (ADR-0002).
#>
function Invoke-WorkerManifestSpacyPinSelfTest {
    param([Parameter(Mandatory)] $WorkerManifest, [Parameter(Mandatory)] $Pins)

    $wheel = [string]$WorkerManifest.spacyModel.wheel
    $pinned = [string]$Pins[$wheel].sha256
    # Copy, so the caller's manifest keeps its committed hash.
    $mutatedModel = $WorkerManifest.spacyModel | Select-Object -Property *
    $mutatedModel.sha256 = '0' * 64
    $mutatedManifest = $WorkerManifest | Select-Object -Property *
    $mutatedManifest.spacyModel = $mutatedModel
    $message = ''
    try { Assert-WorkerManifestSpacyPin -WorkerManifest $mutatedManifest -Pins $Pins }
    catch { $message = [string]$_.Exception.Message }
    if (-not $message) { throw "spaCy pin self-test: a worker manifest recording sha256 $($mutatedModel.sha256) for $wheel was accepted; the guard does not catch it." }
    if (@(@($mutatedModel.sha256, $pinned) | Where-Object { $message -notmatch [regex]::Escape($_) }).Count -gt 0) {
        throw "spaCy pin self-test: a mutated spaCy hash failed for the wrong reason: $message"
    }
    Write-Host "spaCy pin self-test passed: a sha256 recorded for $wheel and mutated to $($mutatedModel.sha256) is rejected by name, naming it and the pinned hash."
}
