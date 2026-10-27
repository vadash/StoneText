<#
.SYNOPSIS
    Synthetic proof of the Phonon pin, catalog, and staging rules: no network, no real ptts.

.DESCRIPTION
    Loaded last by build/PhononBundle.ps1. Writes a fixture release in the staged shape with a
    fixture manifest whose hashes are the fixture's real hashes, then checks acceptance plus one
    named refusal per defect class the verifier owns.

    Acceptance alone proves nothing: every defect below is a state a broken download, a broken
    copy, or a drifted pin can produce, and each one must fail by name.
#>

<#
.SYNOPSIS
    Writes the fixture release and its manifest.

.PARAMETER Root
    Fixture root; the release is <Root>/release and the manifest is <Root>/phonon-manifest.json.

.OUTPUT
    The fixture record: the release path, the manifest path, and the pinned voice file names.
#>
function New-PhononBundleFixture {
    param([Parameter(Mandatory)] [string]$Root)

    $release = Join-Path $Root 'release'
    $staged = Join-Path $release 'runtime/phonon'
    $modelDir = Join-Path $staged 'model'
    $voiceDir = Join-Path $staged 'voices'
    New-Item -ItemType Directory -Force -Path $modelDir, $voiceDir | Out-Null

    Set-Content -LiteralPath (Join-Path $staged 'ptts.exe') -Value 'fixture ptts.exe' -Encoding ASCII -NoNewline
    Set-Content -LiteralPath (Join-Path $modelDir 'model.q8.gguf') -Value 'fixture weights' -Encoding ASCII -NoNewline
    Set-Content -LiteralPath (Join-Path $modelDir 'config.json') -Value '{"fixture": true}' -Encoding ASCII -NoNewline

    $voiceIds = @('voiceOne', 'voiceTwo')
    $lines = @(foreach ($voiceId in $voiceIds) {
            $tensor = Join-Path $voiceDir "$voiceId.safetensors"
            Set-Content -LiteralPath $tensor -Value "fixture tensor $voiceId" -Encoding ASCII -NoNewline
            '{"filename": "voices/' + $voiceId + '.safetensors", "name": "' + $voiceId + '", "voice_id": "' + $voiceId + '"}'
        })
    $catalogPath = Join-Path $staged 'voices.jsonl'
    [System.IO.File]::WriteAllText($catalogPath, (($lines -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))

    $tools = @([ordered]@{
            name   = 'ptts.exe'
            sha256 = Get-BuildSha256 (Join-Path $staged 'ptts.exe')
            bytes  = [long](Get-Item -LiteralPath (Join-Path $staged 'ptts.exe')).Length
        })
    $modelFiles = @(foreach ($name in @('model.q8.gguf', 'config.json')) {
            $path = Join-Path $modelDir $name
            [ordered]@{ name = $name; bytes = [long](Get-Item -LiteralPath $path).Length; sha256 = Get-BuildSha256 $path }
        })
    $voices = @(foreach ($voiceId in $voiceIds) {
            $path = Join-Path $voiceDir "$voiceId.safetensors"
            [ordered]@{
                voice_id = $voiceId
                filename = "voices/$voiceId.safetensors"
                bytes    = [long](Get-Item -LiteralPath $path).Length
                sha256   = Get-BuildSha256 $path
            }
        })
    $manifest = [ordered]@{
        schema_version   = 1
        version          = 'fixture-0.5.0'
        url              = 'https://example.invalid/ptts-fixture.zip'
        sha256           = ('a' * 64)
        bytes            = 1
        archive_root     = 'ptts-fixture'
        staged_path      = 'runtime/phonon'
        tools            = $tools
        reported_version = 'ptts 0.5.0'
        model            = [ordered]@{
            repository = 'example/phonon-model'
            revision   = ('b' * 40)
            directory  = 'model'
            files      = $modelFiles
        }
        catalog          = [ordered]@{
            repository    = 'example/phonon-voices'
            revision      = ('c' * 40)
            name          = 'voices.jsonl'
            directory     = 'voices'
            source_bytes  = 1
            source_sha256 = ('d' * 64)
            staged_bytes  = [long](Get-Item -LiteralPath $catalogPath).Length
            staged_sha256 = Get-BuildSha256 $catalogPath
            voices        = $voices
        }
    }
    $manifestPath = Join-Path $Root 'phonon-manifest.json'
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
    return [pscustomobject]@{
        Release      = $release
        ManifestPath = $manifestPath
        Manifest     = $manifest
        Staged       = $staged
        ModelDir     = $modelDir
        VoiceDir     = $voiceDir
        VoiceIds     = $voiceIds
    }
}

<#
.SYNOPSIS
    Proves acceptance and one named refusal per Phonon defect class.

.PARAMETER TempDir
    Scratch directory for the fixture; created when missing.
#>
function Invoke-PhononBundleSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $root = Join-Path $TempDir 'phonon-bundle-selftest'
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $root | Out-Null

    # A refusal must throw and name the reason; acceptance alone proves nothing.
    function Assert-Refused {
        param([string]$Label, [scriptblock]$Action, [string]$Needle)
        $message = try { & $Action | Out-Null; '' } catch { [string]$_.Exception.Message }
        if (-not $message.Contains($Needle)) { throw "phonon bundle self-test: $Label was not refused for '$Needle': $message" }
    }

    $fixture = New-PhononBundleFixture -Root $root
    $pin = Get-PhononPin -ManifestPath $fixture.ManifestPath
    Assert-PhononStage -ManifestPath $fixture.ManifestPath -Release $fixture.Release | Out-Null
    Assert-PhononVersionLine -Line ([string]$pin.reported_version) -Pin $pin

    Assert-Refused 'a wrong reported version' {
        Assert-PhononVersionLine -Line 'ptts 0.4.9' -Pin $pin
    } ([string]$pin.reported_version)

    $tensor = Join-Path $fixture.VoiceDir "$($fixture.VoiceIds[0]).safetensors"
    $original = [System.IO.File]::ReadAllBytes($tensor)
    $flipped = [byte[]]::new($original.Length)
    [System.Array]::Copy($original, $flipped, $original.Length)
    $flipped[$flipped.Length - 1] = [byte]([int]$flipped[$flipped.Length - 1] -bxor 1)
    [System.IO.File]::WriteAllBytes($tensor, $flipped)
    Assert-Refused 'a tensor with one flipped byte' {
        Assert-PhononStage -ManifestPath $fixture.ManifestPath -Release $fixture.Release
    } "$($fixture.VoiceIds[0]).safetensors"
    [System.IO.File]::WriteAllBytes($tensor, $original)

    [System.IO.File]::WriteAllBytes($tensor, [byte[]]$original[0..($original.Length - 2)])
    Assert-Refused 'a truncated tensor' {
        Assert-PhononStage -ManifestPath $fixture.ManifestPath -Release $fixture.Release
    } 'bytes; expected'
    [System.IO.File]::WriteAllBytes($tensor, $original)

    Remove-Item -LiteralPath $tensor -Force
    Assert-Refused 'a deleted tensor' {
        Assert-PhononStage -ManifestPath $fixture.ManifestPath -Release $fixture.Release
    } "'voices/$($fixture.VoiceIds[0]).safetensors' is missing"
    [System.IO.File]::WriteAllBytes($tensor, $original)

    $extra = Join-Path $fixture.ModelDir 'tokenizer.model'
    Set-Content -LiteralPath $extra -Value 'unpinned' -Encoding ASCII -NoNewline
    Assert-Refused 'an extra file inside the model directory' {
        Assert-PhononStage -ManifestPath $fixture.ManifestPath -Release $fixture.Release
    } 'unpinned file'
    Remove-Item -LiteralPath $extra -Force

    $withoutCatalog = [ordered]@{}
    foreach ($key in $fixture.Manifest.Keys) {
        if ($key -ne 'catalog') { $withoutCatalog[$key] = $fixture.Manifest[$key] }
    }
    $withoutCatalogPath = Join-Path $root 'missing-catalog.json'
    $withoutCatalog | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $withoutCatalogPath -Encoding utf8NoBOM
    Assert-Refused 'a pin without the catalog section' {
        Get-PhononPin -ManifestPath $withoutCatalogPath
    } "'catalog'"

    Write-Host ('Phonon bundle self-test passed: acceptance plus wrong-version, flipped-byte, truncated, deleted, unpinned and missing-catalog refusals ({0} voices).' -f @($pin.catalog.voices).Count)
}
