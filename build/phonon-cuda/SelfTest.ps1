<#
.SYNOPSIS
    Synthetic proof that the cuda component composes, validates, and refuses each bad shape.

.DESCRIPTION
    Loaded last by build/phonon-cuda/PhononCuda.ps1, after the functions it exercises. Every byte
    is synthesized under the caller's temp directory, so the proof needs no network and no
    compiled artifact: a cpu component, a flat archive root holding ptts.exe and two DLLs, and a
    safetensors weights record stand in for what the workflow measures.

    It proves the composed component validates through Get-PhononPin once recorded in a schema 3
    pin, that the cuda component keeps the cpu catalog byte-for-byte, carries both libraries with
    the archive's own hashes, pins exactly one weights file, and clones the model repository and
    revision. It also proves a repin of a second archive replaces the cuda component in place
    instead of adding a second one, and that each refusal names its defect: a missing tool, a tool
    set that does not match the archive, a non-DLL library, a library colliding with the tool, a
    second weights file, and an empty library set.
#>

<#
.SYNOPSIS
    Writes one synthetic fixture file and returns its name, byte count, and hash.

.PARAMETER Path
    The file to write.

.PARAMETER Text
    The file content, written without a byte-order mark.
#>
function New-PhononCudaSelfTestFile {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [string]$Text
    )

    $parent = Split-Path -Parent $Path
    if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
    $bytes = [System.Text.UTF8Encoding]::new($false).GetBytes($Text)
    [System.IO.File]::WriteAllBytes($Path, $bytes)
    return [pscustomobject]@{
        name   = [System.IO.Path]::GetFileName($Path)
        bytes  = [long]$bytes.Length
        sha256 = Get-BuildSha256 -Path $Path
    }
}

<#
.SYNOPSIS
    Runs one refusal and asserts the failure names the defect.

.PARAMETER Label
    What was expected to be refused, for the message when it was accepted.

.PARAMETER Expected
    A regex the refusal message must match, so a wrong refusal cannot pass.

.PARAMETER Subject
    A value the refusal message must also name, so the proof shows the offender was identified.

.PARAMETER Action
    The call that must throw.
#>
function Assert-PhononCudaRefusal {
    param(
        [Parameter(Mandatory)] [string]$Label,
        [Parameter(Mandatory)] [string]$Expected,
        [string]$Subject,
        [Parameter(Mandatory)] [scriptblock]$Action
    )

    $message = ''
    try { & $Action } catch { $message = [string]$_.Exception.Message }
    if (-not $message) {
        throw "Phonon cuda self-test: $Label was accepted."
    }
    if ($message -notmatch $Expected) {
        throw "Phonon cuda self-test: $Label was refused for the wrong reason: $message"
    }
    if ($Subject -and -not $message.Contains($Subject)) {
        throw "Phonon cuda self-test: $Label named no '$Subject': $message"
    }
}

<#
.SYNOPSIS
    Proves the composed cuda component validates and keeps its contract.

.PARAMETER TempDir
    The build temp root; the fixture lives under $TempDir/phonon-cuda-pin-selftest.
#>
function Invoke-PhononCudaPinSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $root = Join-Path $TempDir 'phonon-cuda-pin-selftest'
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $root | Out-Null

    $revision = '0000000000000000000000000000000000000000'
    $archiveRootName = 'ptts-0.6.0-cuda-sm80-x86_64-pc-windows-msvc'
    $archive = [ordered]@{
        sha256           = ('c' * 64)
        bytes            = 987654L
        archive_root     = $archiveRootName
        url              = "https://example.invalid/$archiveRootName.zip"
        version          = '0.6.0'
        reported_version = 'ptts 0.6.0'
    }

    # The synthetic archive: one executable and the two DLLs the component stages beside it.
    $archiveDir = Join-Path $root "archive/$archiveRootName"
    New-PhononCudaSelfTestFile -Path (Join-Path $archiveDir 'ptts.exe') -Text 'fixture executable' | Out-Null
    New-PhononCudaSelfTestFile -Path (Join-Path $archiveDir 'cudart64_12.dll') -Text 'fixture runtime' | Out-Null
    New-PhononCudaSelfTestFile -Path (Join-Path $archiveDir 'cublas64_12.dll') -Text 'fixture blas' | Out-Null
    $records = Get-PhononArchiveRecords -Directory $archiveDir -ToolName 'ptts.exe'
    if (@($records.tools).Count -ne 1 -or @($records.libraries).Count -ne 2) {
        throw "Phonon cuda self-test: the archive reader returned $(@($records.tools).Count) tools and $(@($records.libraries).Count) libraries; expected 1 and 2."
    }

    $weights = New-PhononCudaSelfTestFile -Path (Join-Path $root 'model/model.safetensors') -Text 'fixture weights'
    $modelFile = [ordered]@{
        name   = $weights.name
        sha256 = $weights.sha256
        bytes  = $weights.bytes
    }

    # A cpu component with one gguf weights file, so dropping it and adding the safetensors
    # record is a real substitution rather than an append.
    $voice = New-PhononCudaSelfTestFile -Path (Join-Path $root 'catalog/voices/fixture_a.safetensors') `
        -Text 'fixture tensor'
    $sourceText = '{"voice_id":"fixture_a","filename":"voices/fixture_a.safetensors"}' + "`n"
    $source = New-PhononCudaSelfTestFile -Path (Join-Path $root 'catalog/voices.jsonl') -Text $sourceText
    $stagedBytes = [System.Text.UTF8Encoding]::new($false).GetBytes($sourceText)
    $stagedSha = [System.Convert]::ToHexString(
        [System.Security.Cryptography.SHA256]::HashData($stagedBytes)).ToLowerInvariant()
    $cpu = [ordered]@{
        id               = 'cpu'
        version          = '0.5.0'
        url              = 'https://example.invalid/cpu.zip'
        sha256           = ('a' * 64)
        bytes            = 1234L
        archive_root     = 'cpu-root'
        staged_path      = 'runtime/phonon'
        tools            = @([pscustomobject][ordered]@{ name = 'ptts.exe'; sha256 = ('b' * 64); bytes = 42L })
        libraries        = @()
        reported_version = 'ptts 0.5.0'
        model            = [ordered]@{
            repository = 'fixture/model'
            revision   = $revision
            directory  = 'model'
            files      = @(
                [pscustomobject][ordered]@{ name = 'model.q8.gguf'; sha256 = ('d' * 64); bytes = 100L }
                [pscustomobject][ordered]@{ name = 'config.json'; sha256 = ('e' * 64); bytes = 20L }
                [pscustomobject][ordered]@{
                    name   = 'default-voice.safetensors'
                    sha256 = ('f' * 64)
                    bytes  = 30L
                }
            )
        }
        catalog          = [ordered]@{
            repository    = 'fixture/voices'
            revision      = $revision
            name          = 'voices.jsonl'
            directory     = 'voices'
            source_bytes  = $source.bytes
            source_sha256 = $source.sha256
            staged_bytes  = [long]$stagedBytes.Length
            staged_sha256 = $stagedSha
            voices        = @([pscustomobject][ordered]@{
                    voice_id = 'fixture_a'
                    filename = 'voices/fixture_a.safetensors'
                    bytes    = $voice.bytes
                    sha256   = $voice.sha256
                })
        }
    }
    $pinPath = Join-Path $root 'phonon-manifest.json'
    $pinText = ([ordered]@{ schema_version = 3; components = @($cpu) } | ConvertTo-Json -Depth 20)
    [System.IO.File]::WriteAllText($pinPath, ($pinText -replace "`r`n", "`n") + "`n",
        [System.Text.UTF8Encoding]::new($false))

    $component = New-PhononCudaComponent -CpuComponent $cpu -Archive $archive -Tools $records.tools `
        -Libraries $records.libraries -ModelFile $modelFile
    Add-PhononCudaComponent -ManifestPath $pinPath -Component $component
    $pin = Get-PhononPin -ManifestPath $pinPath
    $components = @($pin.components)
    if ($components.Count -ne 2) {
        throw "Phonon cuda self-test: the appended pin carries $($components.Count) components; expected 2."
    }
    $cuda = @($components | Where-Object { $_.id -eq 'cuda' })
    $cpuPin = @($components | Where-Object { $_.id -eq 'cpu' })
    if ($cuda.Count -ne 1 -or $cpuPin.Count -ne 1) {
        throw 'Phonon cuda self-test: the appended pin does not carry exactly one cpu and one cuda component.'
    }
    $cuda = $cuda[0]
    $cpuPin = $cpuPin[0]
    if ($cuda.staged_path -ne 'runtime/phonon-cuda') {
        throw "Phonon cuda self-test: the component is staged at '$($cuda.staged_path)'."
    }
    if ($cuda.reported_version -ne 'ptts 0.6.0') {
        throw "Phonon cuda self-test: the component reports '$($cuda.reported_version)'."
    }

    # The catalog is copied verbatim, so the two components describe one voice set identically.
    $cpuCatalog = $cpuPin.catalog | ConvertTo-Json -Depth 10 -Compress
    $cudaCatalog = $cuda.catalog | ConvertTo-Json -Depth 10 -Compress
    if ($cpuCatalog -ne $cudaCatalog) {
        throw 'Phonon cuda self-test: the cuda catalog differs from the cpu catalog.'
    }
    if (@($cpuPin.libraries).Count -ne 0) {
        throw "Phonon cuda self-test: the cpu component's empty libraries did not survive the write."
    }

    $libraryNames = @($cuda.libraries | ForEach-Object { $_.name } | Sort-Object)
    if (($libraryNames -join ',') -ne 'cublas64_12.dll,cudart64_12.dll') {
        throw "Phonon cuda self-test: the cuda component pins libraries '$($libraryNames -join ', ')'."
    }
    foreach ($library in @($cuda.libraries)) {
        $sourceRecord = @($records.libraries | Where-Object { $_.name -eq $library.name })
        if ($sourceRecord.Count -ne 1 -or
            $sourceRecord[0].sha256 -ne $library.sha256 -or
            [long]$sourceRecord[0].bytes -ne [long]$library.bytes) {
            throw "Phonon cuda self-test: library '$($library.name)' does not match the archive it came from."
        }
    }

    $weightsFiles = @($cuda.model.files | Where-Object {
            $_.name -like '*.gguf' -or $_.name -eq 'model.safetensors'
        })
    if ($weightsFiles.Count -ne 1 -or $weightsFiles[0].name -ne 'model.safetensors') {
        throw "Phonon cuda self-test: the cuda model pins $(@($weightsFiles).Count) weights files; expected model.safetensors alone."
    }
    if (@($cuda.model.files | Where-Object { $_.name -like '*.gguf' }).Count -ne 0) {
        throw 'Phonon cuda self-test: the cpu gguf weights file survived into the cuda component.'
    }
    $names = @($cuda.model.files | ForEach-Object { $_.name })
    if (($names -join '|') -ne (($names | Sort-Object) -join '|')) {
        throw "Phonon cuda self-test: the cuda model files are not sorted by name: $($names -join ', ')."
    }
    if ($cuda.model.repository -ne $cpuPin.model.repository -or
        $cuda.model.revision -ne $cpuPin.model.revision -or
        $cuda.model.directory -ne $cpuPin.model.directory) {
        throw 'Phonon cuda self-test: the cuda model section did not clone the cpu repository, revision, and directory.'
    }

    Assert-PhononCudaRefusal -Label 'a tools array without ptts.exe' -Expected 'no ''ptts\.exe'' tool' `
        -Subject 'ptts.exe' -Action {
        New-PhononCudaComponent -CpuComponent $cpu -Archive $archive -Tools @() `
            -Libraries $records.libraries -ModelFile $modelFile | Out-Null
    }
    $extraTool = [pscustomobject][ordered]@{ name = 'helper.exe'; sha256 = ('d' * 64); bytes = 1L }
    Assert-PhononCudaRefusal -Label 'a tools array not matching the archive' -Expected 'ships only ''ptts\.exe''' `
        -Subject 'helper.exe' -Action {
        New-PhononCudaComponent -CpuComponent $cpu -Archive $archive -Tools @(@($records.tools) + $extraTool) `
            -Libraries $records.libraries -ModelFile $modelFile | Out-Null
    }
    $notADll = [pscustomobject][ordered]@{ name = 'cudart.txt'; sha256 = ('d' * 64); bytes = 1L }
    Assert-PhononCudaRefusal -Label 'a non-DLL library' -Expected 'does not end in ''\.dll''' `
        -Subject 'cudart.txt' -Action {
        New-PhononCudaComponent -CpuComponent $cpu -Archive $archive -Tools $records.tools `
            -Libraries @(@($records.libraries) + $notADll) -ModelFile $modelFile | Out-Null
    }
    $colliding = [pscustomobject][ordered]@{ name = 'ptts.exe'; sha256 = ('d' * 64); bytes = 1L }
    Assert-PhononCudaRefusal -Label 'a library named like the tool' -Expected 'collides with the pinned tool' `
        -Subject 'ptts.exe' -Action {
        New-PhononCudaComponent -CpuComponent $cpu -Archive $archive -Tools $records.tools `
            -Libraries @($colliding) -ModelFile $modelFile | Out-Null
    }
    # A cpu component that already carries the shipped weights form would leave two weights
    # files after the safetensors record is added.
    $secondWeights = $cpu | ConvertTo-Json -Depth 20 | ConvertFrom-Json
    $secondWeights.model.files = @($secondWeights.model.files) + @([pscustomobject][ordered]@{
            name   = 'model.safetensors'
            sha256 = $weights.sha256
            bytes  = $weights.bytes
        })
    Assert-PhononCudaRefusal -Label 'a second weights file' -Expected 'pins 2 weights files' `
        -Subject 'model.safetensors' -Action {
        New-PhononCudaComponent -CpuComponent $secondWeights -Archive $archive -Tools $records.tools `
            -Libraries $records.libraries -ModelFile $modelFile | Out-Null
    }
    Assert-PhononCudaRefusal -Label 'an empty library array' -Expected 'pins no libraries' `
        -Subject 'libraries' -Action {
        New-PhononCudaComponent -CpuComponent $cpu -Archive $archive -Tools $records.tools `
            -Libraries @() -ModelFile $modelFile | Out-Null
    }
    # A repin follows a new immutable release tag, so it replaces the component the pin already
    # carries instead of adding a second archive. The cpu component keeps its position and bytes.
    $cpuBefore = $cpuPin | ConvertTo-Json -Depth 20 -Compress
    $repinArchive = [ordered]@{
        sha256           = ('9' * 64)
        bytes            = 1234567L
        archive_root     = $archiveRootName
        url              = "https://example.invalid/$archiveRootName-r2.zip"
        version          = '0.6.0'
        reported_version = 'ptts 0.6.0'
    }
    $repinned = New-PhononCudaComponent -CpuComponent $cpu -Archive $repinArchive -Tools $records.tools `
        -Libraries $records.libraries -ModelFile $modelFile
    Add-PhononCudaComponent -ManifestPath $pinPath -Component $repinned
    $pin = Get-PhononPin -ManifestPath $pinPath
    $components = @($pin.components)
    if ($components.Count -ne 2) {
        throw "Phonon cuda self-test: the repinned pin carries $($components.Count) components; expected 2."
    }
    if ([string]$components[0].id -ne 'cpu' -or [string]$components[1].id -ne 'cuda') {
        throw "Phonon cuda self-test: the repin reordered the pin as '$(@($components | ForEach-Object { $_.id }) -join ', ')'."
    }
    $cuda = $components[1]
    if ($cuda.url -ne $repinArchive.url -or [long]$cuda.bytes -ne $repinArchive.bytes -or
        $cuda.sha256 -ne $repinArchive.sha256) {
        throw "Phonon cuda self-test: the repin left the cuda component at '$($cuda.url)'; the second archive was not recorded."
    }
    if (($components[0] | ConvertTo-Json -Depth 20 -Compress) -ne $cpuBefore) {
        throw 'Phonon cuda self-test: the repin changed the cpu component.'
    }

    Write-Host ("phonon cuda pin self-test passed: component 'cuda' staged at runtime/phonon-cuda; " +
        "libraries cublas64_12.dll, cudart64_12.dll; weights model.safetensors; " +
        'six refusals named their defect and a repin replaced the component in place.')
}
