<#
.SYNOPSIS
    Scenario registry for the StoneText desktop smoke.

.DESCRIPTION
    Owns the closed scenario catalog: the bootstrap scenario records under
    build/smoke/scenarios and a temporary legacy metadata list for the scenarios whose flows
    still live in the harness (tickets #43/#44 move those). The harness derives -Scenario
    validation, help text, the All selection, parent/worker dispatch, and worker-job field
    validation from this file; no scenario name list is duplicated there.

    Scenario records have exactly these keys, in this order: Name, Description, OptIn,
    TimeoutSeconds, Prepare, ParentFlow, WorkerFlow, WorkerFields, Verdict. Prepare and
    ParentFlow are required scriptblocks; WorkerFlow is optional; TimeoutSeconds is a positive
    worker-job timeout when WorkerFlow is present and 0 otherwise; WorkerFields lists the
    scenario-specific job fields beyond Scenario, ProcessId, TimeoutSeconds, and ResultFile;
    Verdict defaults to Name and must be registered in build/Verdicts.ps1.

    The loader executes each listed scenarios/*.ps1 once and requires exactly one record whose
    Name equals the file base name. Every *.ps1 under scenarios must be listed explicitly.

    Loading resolves no desktop-only type: the file is safe on a headless build agent.
#>

$script:SmokeScenarioDirectory = Join-Path $PSScriptRoot 'scenarios'

# Explicit manifest, one file per line, in catalog order. A new scenario is added here.
$script:ScenarioFiles = @(
    'ConfigFailure.ps1'
    'SecondCopy.ps1'
    'CrashRelease.ps1'
    'ImportInteraction.ps1'
    'ContainerProbe.ps1'
)

function Get-SmokeRecordValue {
    param($Record, [string]$Name)
    if ($Record -is [System.Collections.IDictionary]) {
        if ($Record.Contains($Name)) { return $Record[$Name] }
        return $null
    }
    $property = $Record.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Get-SmokeRecordKeyNames {
    param($Record)
    if ($Record -is [System.Collections.IDictionary]) { return [string[]]@($Record.Keys) }
    return [string[]]@($Record.PSObject.Properties.Name)
}

<#
.SYNOPSIS
    Declares one scenario record with the fixed ordered shape.

.PARAMETER Name
    Scenario name; must equal the scenario file base name.

.PARAMETER Description
    One-line description used by -ListScenarios.

.PARAMETER OptIn
    True when -Scenario All must not select the scenario.

.PARAMETER TimeoutSeconds
    Worker-job timeout; a positive value when WorkerFlow is present, 0 when it is not.

.PARAMETER Prepare
    scriptblock(param $smoke) returning fixture state for ParentFlow.

.PARAMETER ParentFlow
    scriptblock(param $smoke, $fixture) returning @{ Steps = ...; Report = ... }.

.PARAMETER WorkerFlow
    Optional scriptblock(param $worker) adding evidence steps to $worker.Steps.
    $worker carries Name, Job, Driver, and Steps.

.PARAMETER WorkerFields
    Scenario-specific job fields beyond the reserved common fields.

.PARAMETER Verdict
    Registered verdict scenario name; defaults to Name.
#>
function New-SmokeScenario {
    param(
        [Parameter(Mandatory)] [string]$Name,
        [Parameter(Mandatory)] [string]$Description,
        [switch]$OptIn,
        [int]$TimeoutSeconds,
        [scriptblock]$Prepare,
        [scriptblock]$ParentFlow,
        [scriptblock]$WorkerFlow,
        [string[]]$WorkerFields = @(),
        [string]$Verdict
    )

    if (-not $Verdict) { $Verdict = $Name }
    # The loader validates the returned record (and its registered verdict) in the registry's
    # own scope; validating here would resolve verdict state from the scenario file's scope.
    return [ordered]@{
        Name           = $Name
        Description    = $Description
        OptIn          = [bool]$OptIn
        TimeoutSeconds = $TimeoutSeconds
        Prepare        = $Prepare
        ParentFlow     = $ParentFlow
        WorkerFlow     = $WorkerFlow
        WorkerFields   = [string[]]@($WorkerFields)
        Verdict        = $Verdict
    }
}

<#
.SYNOPSIS
    Validates one scenario record against the fixed ordered shape and its value rules.

.PARAMETER Record
    The candidate record.

.PARAMETER VerdictScenarios
    Registered verdict scenario names; defaults to Get-VerdictScenarioNames.

.OUTPUT
    $true when valid; throws a named violation otherwise.
#>
function Test-SmokeScenarioShape {
    param(
        [Parameter(Mandatory)] $Record,
        [string[]]$VerdictScenarios
    )

    $keys = @(Get-SmokeRecordKeyNames -Record $Record)
    $expected = @('Name', 'Description', 'OptIn', 'TimeoutSeconds', 'Prepare', 'ParentFlow',
        'WorkerFlow', 'WorkerFields', 'Verdict')
    if (($keys -join ',') -ne ($expected -join ',')) {
        throw ("Smoke scenario record must have exactly the keys {0} in that order; got '{1}'." -f
            ($expected -join ', '), ($keys -join ', '))
    }

    $name = [string](Get-SmokeRecordValue -Record $Record -Name 'Name')
    if ([string]::IsNullOrWhiteSpace($name)) { throw 'Smoke scenario record Name must be a non-empty string.' }
    if ([string]::IsNullOrWhiteSpace([string](Get-SmokeRecordValue -Record $Record -Name 'Description'))) {
        throw "Smoke scenario '$name' must carry a non-empty Description."
    }

    $optInValue = Get-SmokeRecordValue -Record $Record -Name 'OptIn'
    if ($optInValue -isnot [bool]) { throw "Smoke scenario '$name' OptIn must be a boolean." }

    $timeoutValue = Get-SmokeRecordValue -Record $Record -Name 'TimeoutSeconds'
    if ($timeoutValue -isnot [int] -or [int]$timeoutValue -lt 0) {
        throw "Smoke scenario '$name' TimeoutSeconds must be a non-negative integer."
    }
    $timeout = [int]$timeoutValue
    $workerFlow = Get-SmokeRecordValue -Record $Record -Name 'WorkerFlow'
    if ($null -eq $workerFlow) {
        if ($timeout -ne 0) {
            throw "Smoke scenario '$name' has no WorkerFlow, so TimeoutSeconds must be 0; got $timeout."
        }
    } elseif ($timeout -le 0) {
        throw "Smoke scenario '$name' has a WorkerFlow, so TimeoutSeconds must be positive; got $timeout."
    }

    if ((Get-SmokeRecordValue -Record $Record -Name 'Prepare') -isnot [scriptblock]) {
        throw "Smoke scenario '$name' Prepare must be a scriptblock."
    }
    if ((Get-SmokeRecordValue -Record $Record -Name 'ParentFlow') -isnot [scriptblock]) {
        throw "Smoke scenario '$name' ParentFlow must be a scriptblock."
    }
    if ($null -ne $workerFlow -and $workerFlow -isnot [scriptblock]) {
        throw "Smoke scenario '$name' WorkerFlow must be a scriptblock or null."
    }

    $fields = @(Get-SmokeRecordValue -Record $Record -Name 'WorkerFields')
    $seen = @{}
    foreach ($field in $fields) {
        if ([string]::IsNullOrWhiteSpace([string]$field)) {
            throw "Smoke scenario '$name' WorkerFields must contain only non-empty strings."
        }
        if (@('Scenario', 'ProcessId', 'TimeoutSeconds', 'ResultFile') -contains $field) {
            throw "Smoke scenario '$name' WorkerFields must not redeclare the reserved field '$field'."
        }
        if ($seen.ContainsKey([string]$field)) {
            throw "Smoke scenario '$name' declares WorkerField '$field' more than once."
        }
        $seen[[string]$field] = $true
    }

    $verdict = [string](Get-SmokeRecordValue -Record $Record -Name 'Verdict')
    if (-not $VerdictScenarios) { $VerdictScenarios = @(Get-VerdictScenarioNames) }
    if ($VerdictScenarios -notcontains $verdict) {
        throw ("Smoke scenario '$name' verdict '{0}' is not registered. Registered verdict scenarios: {1}." -f
            $verdict, (@($VerdictScenarios) -join ', '))
    }

    return $true
}

function New-SmokeLegacyScenario {
    param(
        [Parameter(Mandatory)] [string]$Name,
        [Parameter(Mandatory)] [bool]$OptIn,
        [Parameter(Mandatory)] [int]$TimeoutSeconds,
        [string[]]$WorkerFields = @(),
        [Parameter(Mandatory)] [string]$Description
    )
    return [ordered]@{
        Name           = $Name
        OptIn          = $OptIn
        TimeoutSeconds = $TimeoutSeconds
        WorkerFields   = [string[]]@($WorkerFields)
        Description    = $Description
    }
}

# Temporary metadata for the scenarios whose flow still lives in the harness. Each entry is
# one line; #43/#44 delete its entry as the flow moves into scenarios/.
$script:LegacyScenarios = @(
    New-SmokeLegacyScenario -Name 'BookAnalysis' -OptIn $false -TimeoutSeconds 1800 -WorkerFields @('ToggleRows', 'ExpectedRows', 'BookStem', 'AppDir', 'DataRoot') -Description 'Imports a staged whole-book EPUB and drives the real analysis review controls on a relocated app copy (minutes-scale).'
    New-SmokeLegacyScenario -Name 'AnalysisAssets' -OptIn $false -TimeoutSeconds 600 -WorkerFields @('EvidenceTag', 'AppDir', 'AssetsMode') -Description 'Missing and corrupt model checkpoints fail with a visible error dialog and analysis stays gated.'
    New-SmokeLegacyScenario -Name 'AnalysisInterrupt' -OptIn $false -TimeoutSeconds 900 -WorkerFields @('Phase', 'AppDir') -Description 'Cancel, kill, and shutdown paths for a running analysis leave no orphan workers.'
    New-SmokeLegacyScenario -Name 'EdgePreview' -OptIn $true -TimeoutSeconds 600 -WorkerFields @('AppDir', 'DataRoot', 'BookStem') -Description 'Drives the real Edge TTS catalog, audible previews, cancellation, and MP3 output (needs internet and audio).'
    New-SmokeLegacyScenario -Name 'CastingManual' -OptIn $true -TimeoutSeconds 540 -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'WorkerModeFile') -Description 'Manual casting screen end to end with a deterministic fixture worker (minutes-scale analysis).'
    New-SmokeLegacyScenario -Name 'CastingAutomatic' -OptIn $true -TimeoutSeconds 540 -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'WorkerModeFile') -Description 'Automatic casting pass, blocked-pass remedies, narrator takeover, and recast repeatability.'
)

# Load every listed scenario file, in manifest order, immediately at dot-source time.
$scenarioDirectory = $script:SmokeScenarioDirectory
if (-not (Test-Path -LiteralPath $scenarioDirectory)) {
    throw "Smoke scenario directory not found: $scenarioDirectory"
}
$script:SmokeScenarioRecords = @()
foreach ($file in $script:ScenarioFiles) {
    $path = Join-Path $scenarioDirectory $file
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Smoke scenario file '$file' is listed in the registry but does not exist: $path"
    }
    $produced = @(& $path)
    if ($produced.Count -ne 1) {
        throw "Smoke scenario file '$file' must produce exactly one record; produced $($produced.Count)."
    }
    $record = $produced[0]
    Test-SmokeScenarioShape -Record $record | Out-Null
    $baseName = [System.IO.Path]::GetFileNameWithoutExtension($file)
    $recordName = [string](Get-SmokeRecordValue -Record $record -Name 'Name')
    if (-not [string]::Equals($recordName, $baseName, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Smoke scenario file '$file' declares Name '$recordName'; the record Name must equal the file base name '$baseName'."
    }
    $script:SmokeScenarioRecords += $record
}

# Every scenario script must be listed: an unlisted file would silently never run.
foreach ($candidate in @(Get-ChildItem -LiteralPath $scenarioDirectory -Filter '*.ps1' -File)) {
    if ($script:ScenarioFiles -notcontains $candidate.Name) {
        throw "Smoke scenario file '$($candidate.Name)' exists but is not listed in `$script:ScenarioFiles; list it explicitly."
    }
}

# Catalog: scenario records first, then the temporary legacy metadata entries.
$script:SmokeScenarioCatalog = @()
foreach ($record in $script:SmokeScenarioRecords) {
    $script:SmokeScenarioCatalog += [pscustomobject]@{
        Name           = [string]$record.Name
        Description    = [string]$record.Description
        OptIn          = [bool]$record.OptIn
        TimeoutSeconds = [int]$record.TimeoutSeconds
        WorkerFields   = [string[]]@($record.WorkerFields)
        Record         = $record
    }
}
foreach ($legacy in $script:LegacyScenarios) {
    $script:SmokeScenarioCatalog += [pscustomobject]@{
        Name           = [string]$legacy.Name
        Description    = [string]$legacy.Description
        OptIn          = [bool]$legacy.OptIn
        TimeoutSeconds = [int]$legacy.TimeoutSeconds
        WorkerFields   = [string[]]@($legacy.WorkerFields)
        Record         = $null
    }
}

function Get-SmokeScenarioNamesForError {
    return [string[]](@('All') + @($script:SmokeScenarioCatalog | ForEach-Object { [string]$_.Name }))
}

<#
.SYNOPSIS
    Returns the ordered scenario catalog: five scenario records, then six legacy entries.

.OUTPUT
    pscustomobject[] with Name, Description, OptIn, TimeoutSeconds, WorkerFields, and Record
    (the fixed-shape scenario record, or $null for a legacy entry).
#>
function Get-SmokeScenarioCatalog {
    return @($script:SmokeScenarioCatalog)
}

<#
.SYNOPSIS
    Returns one catalog entry by name.

.PARAMETER Name
    A catalog scenario name; unknown names throw with the generated name set (All first).
#>
function Get-SmokeScenario {
    param([Parameter(Mandatory)] [string]$Name)
    foreach ($entry in $script:SmokeScenarioCatalog) {
        if ($entry.Name -eq $Name) { return $entry }
    }
    throw "Unknown smoke scenario '$Name'. Valid scenarios: $(@(Get-SmokeScenarioNamesForError) -join ', ')."
}

<#
.SYNOPSIS
    Returns every catalog scenario name, in catalog order.

.OUTPUT
    string[].
#>
function Get-SmokeScenarioNames {
    return [string[]]@($script:SmokeScenarioCatalog | ForEach-Object { [string]$_.Name })
}

<#
.SYNOPSIS
    Resolves -Scenario to the ordered names to run.

.PARAMETER Scenario
    'All' (every non-opt-in scenario) or one catalog scenario name.

.OUTPUT
    string[]; unknown names throw with the generated name set (All first).
#>
function Get-SmokeScenarioSelection {
    param([Parameter(Mandatory)] [string]$Scenario)
    if ($Scenario -eq 'All') {
        return [string[]]@($script:SmokeScenarioCatalog | Where-Object { -not $_.OptIn } | ForEach-Object { [string]$_.Name })
    }
    $entry = Get-SmokeScenario -Name $Scenario
    return [string[]]@($entry.Name)
}

<#
.SYNOPSIS
    Renders -ListScenarios help from the registry.

.OUTPUT
    Multi-line string naming every scenario, its opt-in status, and its description.
#>
function Get-SmokeScenarioHelpText {
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('Smoke scenarios (pass one to -Scenario; All runs every non-opt-in scenario):')
    foreach ($entry in $script:SmokeScenarioCatalog) {
        $suffix = if ($entry.OptIn) { ' [opt-in]' } else { '' }
        $lines.Add(('  {0}{1}' -f $entry.Name, $suffix))
        $lines.Add(('      {0}' -f $entry.Description))
    }
    $lines.Add('  All')
    $lines.Add('      Every non-opt-in scenario, in registry order.')
    return ($lines -join [Environment]::NewLine)
}

function Test-SmokeJobField {
    param($Job, [string]$Name)
    if ($Job -is [System.Collections.IDictionary]) { return $Job.Contains($Name) }
    return ($null -ne $Job.PSObject.Properties[$Name])
}

function Get-SmokeJobField {
    param($Job, [string]$Name)
    if ($Job -is [System.Collections.IDictionary]) { return $Job[$Name] }
    $property = $Job.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

<#
.SYNOPSIS
    Validates one worker job against the scenario's reserved and declared fields.

.DESCRIPTION
    Both sides of the worker boundary validate: the parent validates the assembled job
    (including ResultFile) before starting the worker process, and the worker validates the
    decoded job before touching UI Automation. A missing required field, an undeclared field,
    or an unknown scenario throws a message naming the problem.

.PARAMETER Job
    The job hashtable (parent side) or decoded PSCustomObject (worker side).

.PARAMETER Stage
    'parent' or 'worker'; identifies the validation site in failure messages.
#>
function Assert-SmokeWorkerJob {
    param(
        [Parameter(Mandatory)] $Job,
        [Parameter(Mandatory)] [ValidateSet('parent', 'worker')] [string]$Stage
    )

    if ($null -eq $Job) { throw "The $Stage worker job is missing." }

    if (-not (Test-SmokeJobField -Job $Job -Name 'Scenario')) {
        throw "Worker job field 'Scenario' is required at the $Stage stage."
    }
    $scenario = [string](Get-SmokeJobField -Job $Job -Name 'Scenario')
    $entry = Get-SmokeScenario -Name $scenario
    $reserved = @('Scenario', 'ProcessId', 'TimeoutSeconds', 'ResultFile')
    $declared = @($reserved) + @($entry.WorkerFields)

    $fields = if ($Job -is [System.Collections.IDictionary]) { @($Job.Keys) } else { @($Job.PSObject.Properties.Name) }
    foreach ($field in $fields) {
        if ($declared -notcontains [string]$field) {
            throw "Worker job field '$field' is not declared for scenario '$scenario'."
        }
    }

    foreach ($required in @($reserved) + @($entry.WorkerFields)) {
        if (-not (Test-SmokeJobField -Job $Job -Name $required)) {
            throw "Worker job field '$required' is required for scenario '$scenario' at the $Stage stage."
        }
    }

    $processId = Get-SmokeJobField -Job $Job -Name 'ProcessId'
    if ($null -eq $processId -or [int]$processId -le 0) {
        throw "Worker job field 'ProcessId' must be a positive integer for scenario '$scenario' (got '$processId')."
    }
    $timeout = Get-SmokeJobField -Job $Job -Name 'TimeoutSeconds'
    if ($null -eq $timeout -or [int]$timeout -le 0) {
        throw "Worker job field 'TimeoutSeconds' must be a positive integer for scenario '$scenario' (got '$timeout')."
    }
    if ([string]::IsNullOrWhiteSpace([string](Get-SmokeJobField -Job $Job -Name 'ResultFile'))) {
        throw "Worker job field 'ResultFile' must be a non-empty path for scenario '$scenario'."
    }

    return $true
}

function Assert-SmokeSelfTestFailure {
    param([string]$Label, [scriptblock]$Action, [string[]]$Contains)
    $threw = $false
    $message = ''
    try { & $Action } catch {
        $threw = $true
        $message = [string]$_.Exception.Message
    }
    if (-not $threw) {
        throw "Registry self-test: expected $Label to be rejected, but it was accepted."
    }
    foreach ($needle in @($Contains)) {
        if ($message.IndexOf([string]$needle, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) {
            throw "Registry self-test: the $Label rejection did not name '$needle'. Message: $message"
        }
    }
}

<#
.SYNOPSIS
    Proves the registry contract without a desktop or an application launch.

.DESCRIPTION
    Loads no desktop type and starts no process: checks the five loaded records, the fixed
    nine-key shape, record/file name equality, verdict coverage, scenario-file coverage,
    catalog order, All selection, named and unknown selection, help text, shape rejection,
    and parent/worker job validation (including missing, undeclared, and unknown rejections).

.OUTPUT
    Writes one 'Scenario registry self-test passed: ...' line.
#>
function Invoke-SmokeScenarioRegistrySelfTest {
    $catalog = @(Get-SmokeScenarioCatalog)
    $records = @($catalog | Where-Object { $null -ne $_.Record })
    if ($records.Count -ne 5) {
        throw "Registry self-test: expected 5 scenario records; found $($records.Count)."
    }

    $expectedKeys = @('Name', 'Description', 'OptIn', 'TimeoutSeconds', 'Prepare', 'ParentFlow',
        'WorkerFlow', 'WorkerFields', 'Verdict') -join ','
    foreach ($entry in $records) {
        $keys = @(Get-SmokeRecordKeyNames -Record $entry.Record) -join ','
        if ($keys -ne $expectedKeys) {
            throw "Registry self-test: record '$($entry.Name)' has keys '$keys'; expected '$expectedKeys'."
        }
    }

    foreach ($file in $script:ScenarioFiles) {
        $baseName = [System.IO.Path]::GetFileNameWithoutExtension($file)
        $match = @($records | Where-Object { $_.Name -eq $baseName })
        if ($match.Count -ne 1) {
            throw "Registry self-test: no single record matches scenario file '$file'."
        }
        if ([string]$match[0].Record.Name -ne $baseName) {
            throw "Registry self-test: record Name '$($match[0].Record.Name)' does not match file base name '$baseName'."
        }
    }

    foreach ($candidate in @(Get-ChildItem -LiteralPath $script:SmokeScenarioDirectory -Filter '*.ps1' -File)) {
        if ($script:ScenarioFiles -notcontains $candidate.Name) {
            throw "Registry self-test: scenario file '$($candidate.Name)' is not listed in the registry manifest."
        }
    }

    $registeredVerdicts = @(Get-VerdictScenarioNames)
    foreach ($entry in $catalog) {
        if ($registeredVerdicts -notcontains $entry.Name) {
            throw "Registry self-test: scenario '$($entry.Name)' has no registered verdict."
        }
        if ($null -ne $entry.Record -and $registeredVerdicts -notcontains $entry.Record.Verdict) {
            throw "Registry self-test: scenario '$($entry.Name)' verdict '$($entry.Record.Verdict)' is not registered."
        }
    }

    $expectedOrder = @(
        'ConfigFailure', 'SecondCopy', 'CrashRelease', 'ImportInteraction', 'ContainerProbe',
        'BookAnalysis', 'AnalysisAssets', 'AnalysisInterrupt', 'EdgePreview', 'CastingManual',
        'CastingAutomatic'
    )
    $actualOrder = @($catalog | ForEach-Object { [string]$_.Name })
    if (($actualOrder -join ',') -ne ($expectedOrder -join ',')) {
        throw "Registry self-test: catalog order '$($actualOrder -join ', ')' != expected '$($expectedOrder -join ', ')'."
    }

    $all = @(Get-SmokeScenarioSelection -Scenario 'All')
    $expectedAll = @('ConfigFailure', 'SecondCopy', 'CrashRelease', 'ImportInteraction',
        'BookAnalysis', 'AnalysisAssets', 'AnalysisInterrupt')
    if (($all -join ',') -ne ($expectedAll -join ',')) {
        throw "Registry self-test: All selection '$($all -join ', ')' != expected '$($expectedAll -join ', ')'."
    }
    $optIns = @($catalog | Where-Object { $_.OptIn } | ForEach-Object { [string]$_.Name })
    if ($optIns.Count -ne 4) {
        throw "Registry self-test: expected 4 opt-in scenarios; found $($optIns.Count) ($($optIns -join ', '))."
    }
    foreach ($optIn in $optIns) {
        if ($all -contains $optIn) {
            throw "Registry self-test: All selection must exclude opt-in scenario '$optIn'."
        }
    }

    foreach ($name in @('ConfigFailure', 'EdgePreview')) {
        $selected = @(Get-SmokeScenarioSelection -Scenario $name)
        if ($selected.Count -ne 1 -or $selected[0] -ne $name) {
            throw "Registry self-test: named selection '$name' did not return exactly itself."
        }
    }

    $help = Get-SmokeScenarioHelpText
    foreach ($entry in $catalog) {
        if (-not $help.Contains([string]$entry.Name)) {
            throw "Registry self-test: help text omits scenario '$($entry.Name)'."
        }
        if (-not $help.Contains([string]$entry.Description)) {
            throw "Registry self-test: help text omits the description for '$($entry.Name)'."
        }
    }

    $generatedNames = @('All') + @($catalog | ForEach-Object { [string]$_.Name })
    Assert-SmokeSelfTestFailure -Label 'unknown selection' -Contains $generatedNames -Action {
        Get-SmokeScenarioSelection -Scenario 'NoSuchScenario'
    }
    Assert-SmokeSelfTestFailure -Label 'unknown catalog lookup' -Contains $generatedNames -Action {
        Get-SmokeScenario -Name 'NoSuchScenario'
    }

    $brokenMissing = [ordered]@{ Name = 'Broken'; Description = 'x'; OptIn = $false; TimeoutSeconds = 0
        Prepare = { }; WorkerFlow = $null; WorkerFields = [string[]]@(); Verdict = 'Broken' }
    Assert-SmokeSelfTestFailure -Label 'record missing a required key' -Contains @('ParentFlow') -Action {
        Test-SmokeScenarioShape -Record $brokenMissing
    }

    $validRecord = $records[0].Record
    $brokenUnknown = [ordered]@{}
    foreach ($key in @($validRecord.Keys)) { $brokenUnknown[$key] = $validRecord[$key] }
    $brokenUnknown['Bogus'] = 'x'
    Assert-SmokeSelfTestFailure -Label 'record with an unknown key' -Contains @('Bogus') -Action {
        Test-SmokeScenarioShape -Record $brokenUnknown
    }

    $configJob = @{ Scenario = 'ConfigFailure'; ProcessId = 4242; TimeoutSeconds = 60; ResultFile = 'C:\smoke\worker.json' }
    $importJob = @{
        Scenario = 'ImportInteraction'; ProcessId = 4242; TimeoutSeconds = 90
        ResultFile = 'C:\smoke\worker.json'; ToggleRows = @(1, 9)
    }
    foreach ($stage in @('parent', 'worker')) {
        $configForStage = if ($stage -eq 'worker') { $configJob | ConvertTo-Json -Depth 4 | ConvertFrom-Json } else { $configJob }
        $importForStage = if ($stage -eq 'worker') { $importJob | ConvertTo-Json -Depth 4 | ConvertFrom-Json } else { $importJob }
        Assert-SmokeWorkerJob -Job $configForStage -Stage $stage | Out-Null
        Assert-SmokeWorkerJob -Job $importForStage -Stage $stage | Out-Null

        $missing = $configJob.Clone()
        $missing.Remove('ProcessId')
        $missingForStage = if ($stage -eq 'worker') { $missing | ConvertTo-Json -Depth 4 | ConvertFrom-Json } else { $missing }
        Assert-SmokeSelfTestFailure -Label "missing ProcessId ($stage)" -Contains @('ProcessId') -Action {
            Assert-SmokeWorkerJob -Job $missingForStage -Stage $stage
        }

        $bogus = $importJob.Clone()
        $bogus['Bogus'] = 'surprise'
        $bogusForStage = if ($stage -eq 'worker') { $bogus | ConvertTo-Json -Depth 4 | ConvertFrom-Json } else { $bogus }
        Assert-SmokeSelfTestFailure -Label "undeclared field ($stage)" -Contains @('Bogus') -Action {
            Assert-SmokeWorkerJob -Job $bogusForStage -Stage $stage
        }

        $unknown = $configJob.Clone()
        $unknown['Scenario'] = 'NoSuchScenario'
        $unknownForStage = if ($stage -eq 'worker') { $unknown | ConvertTo-Json -Depth 4 | ConvertFrom-Json } else { $unknown }
        Assert-SmokeSelfTestFailure -Label "unknown scenario ($stage)" -Contains $generatedNames -Action {
            Assert-SmokeWorkerJob -Job $unknownForStage -Stage $stage
        }
    }

    Write-Host ("Scenario registry self-test passed: $($records.Count) records, $($catalog.Count) catalog entries, " +
        'exact nine-key shape, file/name equality, full verdict coverage, listed-file coverage, current ' +
        'catalog order, All = the seven non-opt-in scenarios, named selection, unknown rejection naming ' +
        'every scenario, and parent/worker job validation including missing, undeclared, and unknown rejections.')
}
