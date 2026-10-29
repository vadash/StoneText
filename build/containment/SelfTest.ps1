<#
.SYNOPSIS
    The containment probe's self-test: synthetic captures and the comparator proof.

.DESCRIPTION
    Loaded last by build/tools/ContainmentProbe.ps1, after the comparator it exercises. Synthetic only: no
    real machine state is read beyond the pure SHA-256 helper, no child process runs, no network is
    touched, and nothing is written.
#>

# A minimal synthetic capture with one record in every area. Constructed fresh per call, so a
# mutation applied to one instance cannot be inherited by the next. No real machine state is
# read and nothing outside memory is touched: the comparator is what is under test here, and the
# capture functions are exercised by the real Before/After run instead.
function New-ContainmentSelfTestState {
    $stamp = '2026-01-01T00:00:00.0000000Z'
    return [ordered]@{
        schema_version  = $script:ContainmentSchemaVersion
        captured_utc    = $stamp
        repo            = 'C:\fixture\repo'
        path            = [ordered]@{
            user    = [ordered]@{ value = 'C:\fixture\bin'; sha256 = (Get-ContainmentTextSha256 'C:\fixture\bin') }
            machine = [ordered]@{ value = 'C:\Windows'; sha256 = (Get-ContainmentTextSha256 'C:\Windows') }
            process = [ordered]@{ value = 'C:\fixture\bin;C:\Windows'; sha256 = (Get-ContainmentTextSha256 'C:\fixture\bin;C:\Windows') }
        }
        environment     = @(
            [ordered]@{ name = 'PYTHONPATH'; scope = 'user'; present = $false; valueSha256 = $null }
            [ordered]@{ name = 'PYTHONPATH'; scope = 'machine'; present = $false; valueSha256 = $null }
            [ordered]@{ name = 'PYTHONPATH'; scope = 'process'; present = $true; valueSha256 = (Get-ContainmentTextSha256 'C:\fixture\pylib') }
            [ordered]@{ name = 'HF_HOME'; scope = 'process'; present = $true; valueSha256 = (Get-ContainmentTextSha256 'C:\fixture\hf') }
        )
        registry        = [ordered]@{
            values    = @(
                [ordered]@{ key = 'CurrentUser\Environment'; name = 'GOPATH'; valueSha256 = (Get-ContainmentTextSha256 'C:\fixture\go'); lastWriteUtc = $stamp }
                [ordered]@{ key = 'CurrentUser\Environment'; name = 'Path'; valueSha256 = (Get-ContainmentTextSha256 'C:\fixture\bin'); lastWriteUtc = $stamp }
            )
            uninstall = @(
                [ordered]@{ hive = 'CurrentUser'; key = 'Software\Microsoft\Windows\CurrentVersion\Uninstall'; lastWriteUtc = $stamp; names = @('Fixture.App', 'Fixture.Tool') }
                [ordered]@{ hive = 'LocalMachine'; key = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'; lastWriteUtc = $stamp; names = @('Fixture.MachineApp') }
            )
        }
        tools           = @(
            [ordered]@{ name = 'dotnet'; resolved = @('C:\fixture\dotnet\dotnet.exe') }
            [ordered]@{ name = 'ffmpeg'; resolved = @('C:\fixture\ffmpeg\ffmpeg.exe') }
        )
        globalRoots     = @(
            [ordered]@{ path = 'C:\fixture\AppData\Local\pip'; exists = $true; entryCount = 3; lastWriteUtc = $stamp }
            [ordered]@{ path = 'C:\fixture\.nuget\packages'; exists = $true; entryCount = 12; lastWriteUtc = $stamp }
        )
        appData         = [ordered]@{
            localAppData   = @('FixtureTool', 'Microsoft')
            roamingAppData = @('FixtureConfig')
        }
        tempExecutables = @(
            [ordered]@{ root = 'C:\fixture\Temp'; names = @('seed.exe'); scope = 'top-level *.exe/*.dll names per temp root' }
        )
    }
}

# One asserted rejection: the result must not be identical, at least one difference must be in
# the expected area, and every needle (the mutated field or name) must appear in a difference of
# that area. Every difference must also be exactly { area; detail }, the documented shape.
function Assert-ContainmentSelfTestDifference {
    param(
        [Parameter(Mandatory)] $Result,
        [Parameter(Mandatory)] [string]$Label,
        [Parameter(Mandatory)] [string]$Area,
        [Parameter(Mandatory)] [string[]]$Needles
    )

    if ([bool]$Result.identical) {
        throw "containment probe self-test: '$Label' was reported identical; the comparator does not catch it."
    }
    foreach ($difference in @($Result.differences)) {
        $keys = @($difference.Keys)
        if ($keys.Count -ne 2 -or -not ($keys -contains 'area') -or -not ($keys -contains 'detail')) {
            throw "containment probe self-test: '$Label' produced a difference with keys ($($keys -join ', ')), expected exactly area and detail."
        }
    }
    $areaDifferences = @($Result.differences | Where-Object { $_.area -eq $Area })
    if ($areaDifferences.Count -eq 0) {
        throw ("containment probe self-test: '$Label' produced no difference in area '$Area'; got areas " +
            ((@($Result.differences | ForEach-Object { $_.area }) -join ', ')) + '.')
    }
    foreach ($needle in $Needles) {
        $hit = @($areaDifferences | Where-Object { ([string]$_.detail).IndexOf($needle, [System.StringComparison]::OrdinalIgnoreCase) -ge 0 })
        if ($hit.Count -eq 0) {
            throw ("containment probe self-test: '$Label' has no '$Area' difference naming '$needle'; got " +
                ((@($areaDifferences | ForEach-Object { $_.detail }) -join ' | ')) + '.')
        }
    }
}

<#
.SYNOPSIS
    Proves the comparator against synthetic records: identity, one named rejection per area, and
    a last-write-stamp change that must NOT be a difference.

.DESCRIPTION
    Builds the minimal state twice, proves it compares identical, proves a reloaded JSON capture
    compares identical to the live one, then applies one mutation per area and proves each yields
    identical=false with a difference that names the area AND the mutated field or name:
      path            the user PATH hash
      environment     the process PYTHONPATH hash
      registry        an added LocalMachine uninstall subkey
      tools           an added ffmpeg resolution source
      globalRoots     an increased entryCount on the NuGet root
      appData         an added LOCALAPPDATA folder
      tempExecutables an added .exe in the temp root
    Finally it proves a lastWriteUtc-only change in the registry values, the uninstall inventories
    and the global roots is NOT a difference, because a directory or key stamp is context and
    never a verdict.

    Synthetic only: no real machine state is read beyond the pure SHA-256 helper, no child
    process runs, no network is touched, and nothing is written. Seconds.

.PARAMETER TempDir
    Accepted for the call convention the other self-tests use. Nothing is written there.

.OUTPUT
    Writes one 'Containment probe self-test passed: ...' line.
#>
function Invoke-ContainmentProbeSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    # Identity first: a comparator that always reports a difference would pass every rejection
    # below and prove nothing.
    $baseline = New-ContainmentSelfTestState
    $identical = Compare-ContainmentState -Before (New-ContainmentSelfTestState) -After (New-ContainmentSelfTestState) `
        -AllowedRoots @('C:\fixture\repo\.work')
    if (-not [bool]$identical.identical) {
        throw ("containment probe self-test: two identical captures were reported different: " +
            ((@($identical.differences | ForEach-Object { "$($_.area): $($_.detail)" }) -join ' | ')) + '.')
    }
    $expectedAreas = @($script:ContainmentAreas)
    $checkedAreas = @($identical.checked)
    if (($checkedAreas -join ',') -ne ($expectedAreas -join ',')) {
        throw "containment probe self-test: checked areas are ($($checkedAreas -join ', ')), expected ($($expectedAreas -join ', '))."
    }
    if (@($identical.allowed_roots).Count -ne 1) {
        throw 'containment probe self-test: AllowedRoots was not recorded in the result.'
    }

    # The two capture shapes must compare the same way: the Before/After files are reloaded JSON,
    # so a comparator that only understood ordered dictionaries would call an unchanged machine
    # different the moment a real run used its own files.
    $reloaded = (New-ContainmentSelfTestState) | ConvertTo-Json -Depth 8 | ConvertFrom-Json
    $mixed = Compare-ContainmentState -Before $reloaded -After (New-ContainmentSelfTestState)
    if (-not [bool]$mixed.identical) {
        throw ("containment probe self-test: a reloaded JSON capture differs from the equivalent live record: " +
            ((@($mixed.differences | ForEach-Object { "$($_.area): $($_.detail)" }) -join ' | ')) + '.')
    }

    $mutations = @(
        @{ name = 'user PATH hash'; area = 'path'; needles = @('path.user')
            apply = { param($state) $state.path.user.sha256 = Get-ContainmentTextSha256 'C:\fixture\bin;C:\extra' }
        }
        @{ name = 'process PYTHONPATH hash'; area = 'environment'; needles = @('PYTHONPATH', 'process')
            apply = { param($state) $state.environment[2].valueSha256 = Get-ContainmentTextSha256 'C:\fixture\pylib;C:\extra' }
        }
        @{ name = 'added LocalMachine uninstall subkey'; area = 'registry'; needles = @('LocalMachine', 'Fixture.NewTool')
            apply = { param($state) $state.registry.uninstall[1].names = @('Fixture.MachineApp', 'Fixture.NewTool') }
        }
        @{ name = 'added ffmpeg resolution source'; area = 'tools'; needles = @('ffmpeg', 'C:\fixture\new\ffmpeg.exe')
            apply = { param($state) $state.tools[1].resolved = @('C:\fixture\ffmpeg\ffmpeg.exe', 'C:\fixture\new\ffmpeg.exe') }
        }
        @{ name = 'NuGet root entryCount'; area = 'globalRoots'; needles = @('C:\fixture\.nuget\packages', '12 -> 13')
            apply = { param($state) $state.globalRoots[1].entryCount = 13 }
        }
        @{ name = 'added LOCALAPPDATA folder'; area = 'appData'; needles = @('localAppData', 'FixtureNewApp')
            apply = { param($state) $state.appData.localAppData = @('FixtureNewApp', 'FixtureTool', 'Microsoft') }
        }
        @{ name = 'added temp executable'; area = 'tempExecutables'; needles = @('C:\fixture\Temp', 'newtool.exe')
            apply = { param($state) $state.tempExecutables[0].names = @('newtool.exe', 'seed.exe') }
        }
    )
    foreach ($mutation in $mutations) {
        $after = New-ContainmentSelfTestState
        & $mutation.apply $after
        $result = Compare-ContainmentState -Before $baseline -After $after
        Assert-ContainmentSelfTestDifference -Result $result -Label $mutation.name `
            -Area $mutation.area -Needles @($mutation.needles)
    }

    # A stamp-only change must not be a difference. These three areas each carry a lastWriteUtc
    # that the record keeps as context; treating one as a verdict would fail every real run, since
    # anything else on the machine can touch a cache directory while the build is running.
    $stampOnly = New-ContainmentSelfTestState
    $stampOnly.registry.values[0].lastWriteUtc = '2026-06-15T12:00:00.0000000Z'
    $stampOnly.registry.values[1].lastWriteUtc = '2026-06-15T12:00:01.0000000Z'
    $stampOnly.registry.uninstall[0].lastWriteUtc = '2026-06-15T12:00:02.0000000Z'
    $stampOnly.registry.uninstall[1].lastWriteUtc = '2026-06-15T12:00:03.0000000Z'
    $stampOnly.globalRoots[0].lastWriteUtc = '2026-06-15T12:00:04.0000000Z'
    $stampOnly.globalRoots[1].lastWriteUtc = '2026-06-15T12:00:05.0000000Z'
    $stampResult = Compare-ContainmentState -Before $baseline -After $stampOnly
    if (-not [bool]$stampResult.identical) {
        throw ("containment probe self-test: a lastWriteUtc-only change was reported as a difference: " +
            ((@($stampResult.differences | ForEach-Object { "$($_.area): $($_.detail)" }) -join ' | ')) + '.')
    }

    # AllowedRoots is recorded but suppresses nothing: the same mutation must be caught with a
    # root list that covers the mutated name, or the probe would excuse the change it exists for.
    $suppressed = New-ContainmentSelfTestState
    $suppressed.appData.localAppData = @('FixtureNewApp', 'FixtureTool', 'Microsoft')
    $recorded = Compare-ContainmentState -Before $baseline -After $suppressed -AllowedRoots @('C:\fixture')
    if ([bool]$recorded.identical) {
        throw 'containment probe self-test: AllowedRoots suppressed a difference.'
    }

    $summary = ('Containment probe self-test passed: 2 identical captures compare identical in ' +
        '({0}) areas with AllowedRoots recorded, a reloaded JSON capture compares identical to the ' +
        'live record, {1} mutations are each rejected by area and name ({2}), and a lastWriteUtc-only ' +
        'change in the registry values, uninstall inventories and global roots is not a difference.') -f
    ($expectedAreas -join ', '), $mutations.Count, (($mutations | ForEach-Object { $_.name }) -join ', ')
    Write-Host $summary
}
