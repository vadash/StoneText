<#
.SYNOPSIS
    Synthetic proof of the component bundle: Invoke-PhononBundleSelfTest.

.DESCRIPTION
    Loaded last by build/bundle/PhononBundle.ps1, after every function it exercises. The fixture
    is built entirely under the caller's temp directory and touches no network: the archive
    downloads, the catalog sources, and every vendor cache entry a real install would fetch are
    all pre-seeded with bytes that match a synthesized pin.

    It proves a two-component pin (cpu and cuda, two tools, two libraries each, two model sets,
    two catalogs with distinct voices) installs into one vendor root per component, publishes
    into one staged folder per component, records every component with its libraries in the
    returned record, and that the installer keeps the second component's tool in its own vendor
    root. It then plants a file nobody pinned inside the second component's staged folder and
    proves Assert-PhononStage refuses it by name, drops a staged library and proves the missing
    file is refused by name, and names a library like a pinned tool to prove the pin refuses the
    collision. Finally a second pin stages the same components at runtime/phonon and
    runtime/phonon/cuda and proves the nested layout installs, publishes and verifies green
    without the parent accusing the nested component's files.

    The tool bytes are the system curl.exe copied twice, so each tool is a real executable whose
    `--version` first line is the pinned reported_version; a missing curl.exe is a named
    prerequisite failure rather than a silent skip.
#>

<#
.SYNOPSIS
    Writes a UTF-8 file and returns its pinned byte count and hash.

.PARAMETER Path
    The file to write.

.PARAMETER Text
    The file content, written without a byte-order mark.
#>
function New-PhononSelfTestPinFile {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)][AllowEmptyString()] [string]$Text
    )

    $bytes = [System.Text.UTF8Encoding]::new($false).GetBytes($Text)
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
    [System.IO.File]::WriteAllBytes($Path, $bytes)
    return [pscustomobject]@{ bytes = [long]$bytes.Length; sha256 = (Get-BuildSha256 -Path $Path) }
}

<#
.SYNOPSIS
    Builds one component fixture: its vendor cache, its archive and catalog source, and its pin.

.PARAMETER Spec
    The component parameters: id, staged path, tool name, library names, model file, archive
    identity, catalog file, pinned voice ids, and one unpinned catalog voice.

.PARAMETER Root
    The fixture root.

.PARAMETER Curl
    The system curl.exe every tool is copied from.

.PARAMETER ReportedVersion
    The pinned reported_version, taken from curl --version.

.PARAMETER Revision
    The pinned 40-character revision used for both fixture repositories.
#>
function New-PhononSelfTestComponent {
    param(
        [Parameter(Mandatory)] $Spec,
        [Parameter(Mandatory)] [string]$Root,
        [Parameter(Mandatory)] [string]$Curl,
        [Parameter(Mandatory)] [string]$ReportedVersion,
        [Parameter(Mandatory)] [string]$Revision
    )

    $id = [string]$Spec.id
    $downloads = Join-Path $Root 'downloads'
    $vendor = Join-Path $Root 'vendor'
    $cacheRoot = Join-Path $vendor $id
    New-Item -ItemType Directory -Force -Path $cacheRoot | Out-Null

    $toolPath = Join-Path $cacheRoot ([string]$Spec.tool)
    Copy-Item -LiteralPath $Curl -Destination $toolPath -Force
    $tool = [ordered]@{
        name   = [string]$Spec.tool
        sha256 = Get-BuildSha256 -Path $toolPath
        bytes  = [long](Get-Item -LiteralPath $toolPath).Length
    }

    # Libraries sit beside the tool in the vendor root; they are text bytes, never executed.
    $libraries = @()
    foreach ($libraryName in @($Spec.libraries)) {
        $libraryPath = Join-Path $cacheRoot ([string]$libraryName)
        $library = New-PhononSelfTestPinFile -Path $libraryPath `
            -Text "fixture library payload for component $id`: $libraryName"
        $libraries += [ordered]@{
            name   = [string]$libraryName
            sha256 = $library.sha256
            bytes  = $library.bytes
        }
    }

    $archive = New-PhononSelfTestPinFile -Path (Join-Path $downloads ([string]$Spec.archive)) `
        -Text "fixture archive payload for component $id"

    $model = New-PhononSelfTestPinFile -Path (Join-Path $cacheRoot "model/$($Spec.modelFile)") `
        -Text "fixture model payload for component $id"
    $modelFile = [ordered]@{ name = [string]$Spec.modelFile; sha256 = $model.sha256; bytes = $model.bytes }

    $voices = @()
    $stagedLines = @()
    foreach ($voiceId in @($Spec.voices)) {
        $file = "voices/$voiceId.safetensors"
        $voice = New-PhononSelfTestPinFile -Path (Join-Path $cacheRoot $file) `
            -Text "fixture tensor payload for $voiceId"
        $voices += [ordered]@{ voice_id = [string]$voiceId; filename = $file; bytes = $voice.bytes; sha256 = $voice.sha256 }
        $stagedLines += [ordered]@{ voice_id = [string]$voiceId; filename = $file } | ConvertTo-Json -Compress
    }
    # The source catalog carries one voice the pin does not ship, so the staged catalog is a real
    # transformation with its own pinned bytes and hash rather than a copy of the source.
    $unpinned = [ordered]@{ voice_id = [string]$Spec.unpinned; filename = "voices/$($Spec.unpinned).safetensors" } |
        ConvertTo-Json -Compress
    $sourceText = ((@($stagedLines) + $unpinned) -join "`n") + "`n"
    $source = New-PhononSelfTestPinFile -Path (Join-Path $downloads ([string]$Spec.catalogName)) -Text $sourceText
    $stagedText = (@($stagedLines) -join "`n") + "`n"
    $stagedBytes = [System.Text.UTF8Encoding]::new($false).GetBytes($stagedText)
    $stagedSha = [System.Convert]::ToHexString(
        [System.Security.Cryptography.SHA256]::HashData($stagedBytes)).ToLowerInvariant()

    return [ordered]@{
        id               = $id
        version          = '0.0.0-fixture'
        url              = "https://example.invalid/phonon/$($Spec.archive)"
        sha256           = $archive.sha256
        bytes            = $archive.bytes
        archive_root     = [string]$Spec.archiveRoot
        staged_path      = [string]$Spec.stagedPath
        tools            = @($tool)
        libraries        = @($libraries)
        reported_version = $ReportedVersion
        model            = [ordered]@{
            repository = "fixture/model-$id"
            revision   = $Revision
            directory  = 'model'
            files      = @($modelFile)
        }
        catalog          = [ordered]@{
            repository    = "fixture/voices-$id"
            revision      = $Revision
            name          = [string]$Spec.catalogName
            directory     = 'voices'
            source_bytes  = $source.bytes
            source_sha256 = $source.sha256
            staged_bytes  = [long]$stagedBytes.Length
            staged_sha256 = $stagedSha
            voices        = @($voices)
        }
    }
}

<#
.SYNOPSIS
    Synthetic proof of the component bundle: a two-component fixture installs, publishes and
    records with its libraries, an unpinned file and a missing staged library in one component's
    staged folder are refused by name, a library named like a tool is refused, and a pin staging
    one component inside the other's folder verifies green.

.PARAMETER TempDir
    The build temp root; the fixture lives under $TempDir/phonon-bundle-selftest.
#>
function Invoke-PhononBundleSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $root = Join-Path $TempDir 'phonon-bundle-selftest'
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
    $downloads = Join-Path $root 'downloads'
    $vendor = Join-Path $root 'vendor'
    $release = Join-Path $root 'release'
    $scratch = Join-Path $root 'temp'
    New-Item -ItemType Directory -Force -Path $downloads, $vendor, $release, $scratch | Out-Null

    $curl = Join-Path (Join-Path $env:SystemRoot 'System32') 'curl.exe'
    if (-not (Test-Path -LiteralPath $curl -PathType Leaf)) {
        throw "Phonon bundle self-test prerequisite is missing: $curl."
    }
    $probe = Invoke-TreeProcess -FilePath $curl -ArgumentList @('--version') -WorkingDirectory $scratch `
        -DeadlineSeconds 60 -StdoutFile (Join-Path $scratch 'curl-version.out') `
        -StderrFile (Join-Path $scratch 'curl-version.err')
    if ($probe.ExitCode -ne 0) {
        throw "Phonon bundle self-test prerequisite failed: '$curl --version' exited $($probe.ExitCode)."
    }
    $reported = [string](@($probe.StdOut -split "`r?`n") |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($reported)) {
        throw "Phonon bundle self-test prerequisite failed: '$curl --version' printed no version line."
    }

    $revision = '0000000000000000000000000000000000000000'
    $specs = @(
        @{ id = 'cpu'; stagedPath = 'runtime/phonon'; tool = 'ptts.exe'; modelFile = 'model.q8.gguf'
            libraries = @('ptts_cpu.dll', 'ptts_common.dll')
            archive = 'cpu-fixture.zip'; archiveRoot = 'cpu-root'; catalogName = 'voices-cpu.jsonl'
            voices = @('fixture_a', 'fixture_b'); unpinned = 'fixture_z'
        }
        @{ id = 'cuda'; stagedPath = 'runtime/phonon-cuda'; tool = 'ptts-cuda.exe'; modelFile = 'model.safetensors'
            libraries = @('ptts_cuda.dll', 'ptts_common.dll')
            archive = 'cuda-fixture.zip'; archiveRoot = 'cuda-root'; catalogName = 'voices-cuda.jsonl'
            voices = @('fixture_c', 'fixture_d'); unpinned = 'fixture_y'
        }
    )
    $components = @()
    foreach ($spec in $specs) {
        $components += New-PhononSelfTestComponent -Spec $spec -Root $root -Curl $curl `
            -ReportedVersion $reported -Revision $revision
    }
    $manifest = [ordered]@{ schema_version = 3; components = @($components) }
    $manifestPath = Join-Path $root 'phonon-manifest.json'
    $manifest | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM

    $installed = @(Install-PhononBundle -ManifestPath $manifestPath -Downloads $downloads -Vendor $vendor)
    if ($installed.Count -ne 2) {
        throw "Phonon bundle self-test: the installer returned $($installed.Count) component records; expected 2."
    }
    foreach ($spec in $specs) {
        $tool = Join-Path (Join-Path $vendor ([string]$spec.id)) ([string]$spec.tool)
        if (-not (Test-Path -LiteralPath $tool -PathType Leaf)) {
            throw "Phonon bundle self-test: the installed vendor root for '$($spec.id)' is missing $tool."
        }
        foreach ($libraryName in @($spec.libraries)) {
            $library = Join-Path (Join-Path $vendor ([string]$spec.id)) ([string]$libraryName)
            if (-not (Test-Path -LiteralPath $library -PathType Leaf)) {
                throw "Phonon bundle self-test: the installed vendor root for '$($spec.id)' is missing $library."
            }
        }
    }

    $record = Publish-PhononStage -ManifestPath $manifestPath -Downloads $downloads -Vendor $vendor `
        -Release $release -TempDir $scratch
    $records = @($record.components)
    if ($records.Count -ne 2) {
        throw "Phonon bundle self-test: the publish record carries $($records.Count) components; expected 2."
    }
    $specById = @{}
    foreach ($spec in $specs) { $specById[[string]$spec.id] = $spec }
    foreach ($componentRecord in $records) {
        $spec = $specById[[string]$componentRecord.id]
        foreach ($toolRecord in @($componentRecord.tools)) {
            $tool = Join-PhononRelativePath -Directory $release -Name ([string]$toolRecord.path)
            if (-not (Test-Path -LiteralPath $tool -PathType Leaf)) {
                throw "Phonon bundle self-test: component '$($componentRecord.id)' did not stage tool '$($toolRecord.name)'."
            }
        }
        $libraryRecords = @($componentRecord.libraries)
        if ($libraryRecords.Count -ne @($spec.libraries).Count) {
            throw ("Phonon bundle self-test: component '$($componentRecord.id)' recorded " +
                "$($libraryRecords.Count) libraries; expected $(@($spec.libraries).Count).")
        }
        # The record is sorted by path, and every path is the staged path plus the library name.
        $recordedPaths = @($libraryRecords | ForEach-Object { [string]$_.path })
        if (($recordedPaths -join "`n") -ne ((@($recordedPaths | Sort-Object)) -join "`n")) {
            throw "Phonon bundle self-test: component '$($componentRecord.id)' did not sort its libraries by path."
        }
        foreach ($libraryName in @($spec.libraries)) {
            $expectedPath = [string]$componentRecord.directory + '/' + [string]$libraryName
            $match = @($libraryRecords | Where-Object { [string]$_.name -eq [string]$libraryName })
            if ($match.Count -ne 1) {
                throw "Phonon bundle self-test: component '$($componentRecord.id)' did not record library '$libraryName'."
            }
            if ([string]$match[0].path -ne $expectedPath) {
                throw "Phonon bundle self-test: component '$($componentRecord.id)' recorded library '$libraryName' at '$($match[0].path)'; expected '$expectedPath'."
            }
            if ([long]$match[0].bytes -le 0 -or [string]$match[0].sha256 -notmatch '^[0-9a-f]{64}$') {
                throw "Phonon bundle self-test: component '$($componentRecord.id)' recorded an unverifiable library '$libraryName'."
            }
            $stagedLibrary = Join-PhononRelativePath -Directory $release -Name $expectedPath
            if (-not (Test-Path -LiteralPath $stagedLibrary -PathType Leaf)) {
                throw "Phonon bundle self-test: component '$($componentRecord.id)' did not stage library '$libraryName'."
            }
        }
        foreach ($relative in @($componentRecord.model.files)) {
            if (-not (Test-Path -LiteralPath (Join-PhononRelativePath -Directory $release -Name ([string]$relative)) -PathType Leaf)) {
                throw "Phonon bundle self-test: component '$($componentRecord.id)' did not stage model file '$relative'."
            }
        }
        if (-not (Test-Path -LiteralPath (Join-PhononRelativePath -Directory $release -Name ([string]$componentRecord.catalog.path)) -PathType Leaf)) {
            throw "Phonon bundle self-test: component '$($componentRecord.id)' did not stage its catalog."
        }
        if ($componentRecord.catalog.voices -ne 2) {
            throw "Phonon bundle self-test: component '$($componentRecord.id)' recorded $($componentRecord.catalog.voices) voices; expected 2."
        }
    }
    # The second component's tool must live in its own vendor root; the first component's cache
    # is a different folder, which is the rule that keeps one runtime's DLLs out of another's.
    $cudaTool = Join-Path (Join-Path $vendor 'cuda') 'ptts-cuda.exe'
    if (-not (Test-Path -LiteralPath $cudaTool -PathType Leaf)) {
        throw "Phonon bundle self-test: the 'cuda' vendor root does not hold ptts-cuda.exe."
    }

    $stagedDirs = @(Assert-PhononStage -ManifestPath $manifestPath -Release $release)
    if ($stagedDirs.Count -ne 2) {
        throw "Phonon bundle self-test: the stage verifier returned $($stagedDirs.Count) staged directories; expected 2."
    }
    foreach ($expected in @('runtime/phonon', 'runtime/phonon-cuda')) {
        $match = @($stagedDirs | Where-Object { $_.EndsWith(($expected -replace '/', '\'), [System.StringComparison]::OrdinalIgnoreCase) })
        if ($match.Count -ne 1) {
            throw "Phonon bundle self-test: the stage verifier did not return '$expected'."
        }
    }

    # Rejection proof: a file nobody pinned inside the second component's staged folder. The
    # verifier must name it, not fail somewhere else first.
    $stray = Join-Path (Join-PhononRelativePath -Directory $release -Name 'runtime/phonon-cuda') 'stray-fixture.bin'
    [System.IO.File]::WriteAllText($stray, 'unlisted fixture file', [System.Text.UTF8Encoding]::new($false))
    $message = ''
    try { Assert-PhononStage -ManifestPath $manifestPath -Release $release | Out-Null } catch { $message = [string]$_.Exception.Message }
    Remove-Item -LiteralPath $stray -Force
    if (-not $message) {
        throw "Phonon bundle self-test: an unpinned file in a staged component was accepted."
    }
    if (($message -replace '\\', '/') -notmatch 'stray-fixture\.bin') {
        throw "Phonon bundle self-test: the unpinned file was refused for the wrong reason: $message"
    }
    Assert-PhononStage -ManifestPath $manifestPath -Release $release | Out-Null

    # A staged library the pin names must be present too. Removing one must be refused with that
    # library's name, and restoring it from the verified vendor root must go green again.
    $cpuRecord = @($records | Where-Object { [string]$_.id -eq 'cpu' })[0]
    $victimRecord = @($cpuRecord.libraries)[0]
    $victimName = [string]$victimRecord.name
    $victim = Join-PhononRelativePath -Directory $release -Name ([string]$victimRecord.path)
    Remove-Item -LiteralPath $victim -Force
    $message = ''
    try { Assert-PhononStage -ManifestPath $manifestPath -Release $release | Out-Null } catch { $message = [string]$_.Exception.Message }
    if (-not $message) {
        throw "Phonon bundle self-test: a missing staged library was accepted."
    }
    if (($message -replace '\\', '/') -notmatch [regex]::Escape($victimName)) {
        throw "Phonon bundle self-test: the missing library was refused for the wrong reason: $message"
    }
    Copy-Item -LiteralPath (Join-Path (Join-Path $vendor 'cpu') $victimName) -Destination $victim -Force
    Assert-PhononStage -ManifestPath $manifestPath -Release $release | Out-Null

    # A library and a tool share the component's staged folder, so a pin that names one file as
    # both must be refused with that name rather than installing two assets to one path.
    $collision = $manifest | ConvertTo-Json -Depth 10 | ConvertFrom-Json
    $cpuPin = @($collision.components | Where-Object { [string]$_.id -eq 'cpu' })[0]
    $collisionName = [string]$specs[0].tool
    $cpuPin.libraries[0].name = $collisionName
    $collisionPath = Join-Path $root 'phonon-manifest-collision.json'
    $collision | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $collisionPath -Encoding utf8NoBOM
    $message = ''
    try { Get-PhononPin -ManifestPath $collisionPath | Out-Null } catch { $message = [string]$_.Exception.Message }
    if (-not $message) {
        throw "Phonon bundle self-test: a library named like a pinned tool was accepted."
    }
    if ($message -notmatch [regex]::Escape($collisionName) -or $message -notmatch 'both a tool and a library') {
        throw "Phonon bundle self-test: the library/tool collision was refused for the wrong reason: $message"
    }

    # A staged path may nest inside another's. The same two components staged at
    # runtime/phonon and runtime/phonon/cuda must install, publish and verify green, which only
    # holds if the parent's tree walk skips the nested component's files.
    $nestedSpecs = @()
    foreach ($spec in $specs) {
        $nested = @{}
        foreach ($key in $spec.Keys) { $nested[$key] = $spec[$key] }
        if ([string]$spec.id -eq 'cuda') {
            $nested['stagedPath'] = 'runtime/phonon/cuda'
        } else {
            $nested['stagedPath'] = 'runtime/phonon'
        }
        $nestedSpecs += $nested
    }
    $nestedComponents = @()
    foreach ($spec in $nestedSpecs) {
        $nestedComponents += New-PhononSelfTestComponent -Spec $spec -Root $root -Curl $curl `
            -ReportedVersion $reported -Revision $revision
    }
    $nestedManifest = [ordered]@{ schema_version = 3; components = @($nestedComponents) }
    $nestedManifestPath = Join-Path $root 'phonon-manifest-nested.json'
    $nestedManifest | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $nestedManifestPath -Encoding utf8NoBOM
    $releaseNested = Join-Path $root 'release-nested'
    New-Item -ItemType Directory -Force -Path $releaseNested | Out-Null
    $nestedRecord = Publish-PhononStage -ManifestPath $nestedManifestPath -Downloads $downloads `
        -Vendor $vendor -Release $releaseNested -TempDir $scratch
    if (@($nestedRecord.components).Count -ne 2) {
        throw "Phonon bundle self-test: the nested publish record carries $(@($nestedRecord.components).Count) components; expected 2."
    }
    $nestedStaged = Join-PhononRelativePath -Directory $releaseNested -Name 'runtime/phonon/cuda'
    if (-not (Test-Path -LiteralPath $nestedStaged -PathType Container)) {
        throw "Phonon bundle self-test: the nested component did not stage under runtime/phonon/cuda."
    }
    $nestedDirs = @(Assert-PhononStage -ManifestPath $nestedManifestPath -Release $releaseNested)
    if ($nestedDirs.Count -ne 2) {
        throw "Phonon bundle self-test: the nested stage verifier returned $($nestedDirs.Count) staged directories; expected 2."
    }

    # Rejection proof for the archive host rule: a release asset in this repository's private
    # GitHub repository is reached with the caller's token through the REST asset endpoint, a
    # public host gets no token, and a URL that is not a release asset is left untouched.
    $savedGh = [string]$env:GH_TOKEN
    $savedGithub = [string]$env:GITHUB_TOKEN
    try {
        $env:GH_TOKEN = 'fixture-token'
        $env:GITHUB_TOKEN = ''
        $releaseUri = 'https://github.com/owner/repo/releases/download/tag/archive.zip'
        if ((Get-PhononAssetToken -Uri $releaseUri) -ne 'fixture-token') {
            throw 'Phonon bundle self-test: a GitHub release asset did not take GH_TOKEN.'
        }
        if ((Get-PhononAssetToken -Uri 'https://huggingface.co/x/y/resolve/z/f.safetensors') -ne '') {
            throw 'Phonon bundle self-test: a public asset was handed a token.'
        }
        $query = Get-PhononReleaseQuery -Uri $releaseUri
        if ($null -eq $query -or $query.repository -ne 'owner/repo' -or $query.tag -ne 'tag' -or $query.name -ne 'archive.zip') {
            throw "Phonon bundle self-test: a release URL parsed as '$($query.repository)/$($query.tag)/$($query.name)'."
        }
        if ($null -ne (Get-PhononReleaseQuery -Uri 'https://example.invalid/archive.zip')) {
            throw 'Phonon bundle self-test: a URL that is not a release asset was parsed as one.'
        }
        $untokened = Resolve-PhononArchiveSource -Uri $releaseUri
        if ($untokened.uri -ne $releaseUri -or @($untokened.header).Count -ne 0) {
            throw 'Phonon bundle self-test: a release URL without a token was rewritten.'
        }
        $env:GH_TOKEN = ''
        $env:GITHUB_TOKEN = 'fallback-token'
        if ((Get-PhononAssetToken -Uri $releaseUri) -ne 'fallback-token') {
            throw 'Phonon bundle self-test: GITHUB_TOKEN was not used when GH_TOKEN was empty.'
        }
    } finally {
        $env:GH_TOKEN = $savedGh
        $env:GITHUB_TOKEN = $savedGithub
    }

    Write-Host ("phonon bundle self-test passed: components cpu, cuda; tools ptts.exe, ptts-cuda.exe; " +
        "libraries staged and recorded; unlisted file 'stray-fixture.bin' and missing library " +
        "'$victimName' rejected by name; library/tool collision refused; nested staging verified; " +
        "release assets carry the caller token and public assets do not; an untokened release URL is left alone.")
}
