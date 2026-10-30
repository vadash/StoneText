<#
.SYNOPSIS
    Scenario registry for the StoneText desktop smoke.

.DESCRIPTION
    Owns the closed scenario catalog: exactly the scenario records under
    build/smoke/scenarios. The harness derives -Scenario validation, help text, the All
    selection, parent/worker dispatch, and worker-job field validation from this file; no
    scenario name list is duplicated there.

    Scenario records have exactly these keys, in this order: Name, Description, OptIn,
    TimeoutSeconds, Prepare, ParentFlow, WorkerFlow, WorkerFields, Verdict, Sample, Mutation.
    Prepare and ParentFlow are required scriptblocks; WorkerFlow is optional; TimeoutSeconds is
    a positive worker-job timeout when WorkerFlow is present and 0 otherwise; WorkerFields lists
    the scenario-specific job fields beyond Scenario, ProcessId, TimeoutSeconds, and ResultFile;
    Verdict is the verdict function name (required, no default) that Assert-VerdictScenarioRecord
    requires to exist; Sample is the committed evidence file name relative to
    build/smoke/samples, or null; Mutation is the @{ Step; Field; Value; Criterion } corruption
    of that sample, or null. A Sample and a Mutation come together: both present means proven,
    both null means unproven.

    The loader executes each listed scenarios/*.ps1 once, validates its shape, refuses a record
    whose verdict function, sample, or mutation is not real (Assert-VerdictScenarioRecord names
    each defect), and requires exactly one record whose Name equals the file base name. Every
    *.ps1 under scenarios must be listed explicitly.

    Loading resolves no desktop-only type: the file is safe on a headless build agent.
#>

$script:SmokeScenarioDirectory = Join-Path $PSScriptRoot 'scenarios'
# Unqualified because a record runs as its own script scope; these still resolve from there.
$SmokeFlowDirectory = Join-Path $PSScriptRoot 'flows'
$SmokeBuildPartsPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'core/BuildParts.ps1'
# Explicit manifest, one file per line, in catalog order. A new scenario is added here.
$script:ScenarioFiles = @(
    'ConfigFailure.ps1'
    'SecondCopy.ps1'
    'ImportInteraction.ps1'
    'BookAnalysis.ps1'
    'BundleRelocation.ps1'
    'AnalysisAssets.ps1'
    'AnalysisInterrupt.ps1'
    'EdgePreview.ps1'
    'CastingManual.ps1'
    'CastingAutomatic.ps1'
    'ConversionRecovery.ps1'
    'MixedProviders.ps1'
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
    $worker carries Name, Job, Driver, Steps, Repo, and SmokeTemp.

.PARAMETER WorkerFields
    Scenario-specific job fields beyond the reserved common fields.

.PARAMETER Verdict
    Verdict function name; required, with no default.

.PARAMETER Sample
    Committed evidence file name relative to build/smoke/samples, or null when unproven.

.PARAMETER Mutation
    @{ Step; Field; Value; Criterion } corruption of that sample, or null when unproven.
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
        [Parameter(Mandatory)] [string]$Verdict,
        [AllowNull()] $Sample,
        [AllowNull()] $Mutation
    )

    # The loader validates the returned record (and its verdict, sample, and mutation) in the
    # registry's own scope; validating here would resolve verdict state from the scenario file's
    # scope.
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
        Sample         = $Sample
        Mutation       = $Mutation
    }
}

<#
.SYNOPSIS
    Validates one scenario record against the fixed ordered shape and its value rules.

.PARAMETER Record
    The candidate record.

.OUTPUT
    $true when valid; throws a named violation otherwise.
#>
function Test-SmokeScenarioShape {
    param(
        [Parameter(Mandatory)] $Record
    )

    $keys = @(Get-SmokeRecordKeyNames -Record $Record)
    $expected = @('Name', 'Description', 'OptIn', 'TimeoutSeconds', 'Prepare', 'ParentFlow',
        'WorkerFlow', 'WorkerFields', 'Verdict', 'Sample', 'Mutation')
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
    if ([string]::IsNullOrWhiteSpace($verdict)) {
        throw "Smoke scenario '$name' Verdict must be a non-empty verdict function name."
    }

    $sample = Get-SmokeRecordValue -Record $Record -Name 'Sample'
    if ($null -ne $sample -and $sample -isnot [string]) {
        throw "Smoke scenario '$name' Sample must be a sample file name or null."
    }
    if ($null -ne $sample -and [string]::IsNullOrWhiteSpace([string]$sample)) {
        throw "Smoke scenario '$name' Sample must be a non-empty sample file name or null."
    }

    $mutation = Get-SmokeRecordValue -Record $Record -Name 'Mutation'
    if ($null -ne $mutation) {
        if ($mutation -isnot [System.Collections.IDictionary]) {
            throw "Smoke scenario '$name' Mutation must be a hashtable or null."
        }
        $mutationKeys = @('Step', 'Field', 'Value', 'Criterion')
        $actualKeys = @($mutation.Keys | ForEach-Object { [string]$_ })
        if ($actualKeys.Count -ne $mutationKeys.Count -or @($mutationKeys | Where-Object { $actualKeys -notcontains $_ })) {
            throw ("Smoke scenario '$name' Mutation must have exactly the keys {0}; got '{1}'." -f
                ($mutationKeys -join ', '), ($actualKeys -join ', '))
        }
        foreach ($key in @('Step', 'Field', 'Criterion')) {
            if ([string]::IsNullOrWhiteSpace([string]$mutation[$key])) {
                throw "Smoke scenario '$name' Mutation $key must be a non-empty string."
            }
        }
    }

    if (($null -ne $sample) -ne ($null -ne $mutation)) {
        $present = if ($null -ne $sample) { 'Sample' } else { 'Mutation' }
        throw "Smoke scenario '$name' declares a $present without its pair; Sample and Mutation come together."
    }

    return $true
}

<#
.SYNOPSIS
    Rejects a scenario name declared more than once.

.PARAMETER Name
    Every declared scenario name, in catalog order.
#>
function Assert-SmokeScenarioDistinctName {
    param([string[]]$Name)
    $seen = @{}
    foreach ($candidate in @($Name)) {
        if ($seen.ContainsKey([string]$candidate)) {
            throw "Smoke scenario name '$candidate' is declared more than once; every scenario name must be unique."
        }
        $seen[[string]$candidate] = $true
    }
}

<#
.SYNOPSIS
    Validates a scenario's conventional flow parts at registry load; emits nothing.
#>
function Assert-SmokeFlowParts {
    param([Parameter(Mandatory)] [string]$Name)
    if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) { . $SmokeBuildPartsPath }
    $null = Get-BuildPartPath -Directory (Join-Path $SmokeFlowDirectory $Name) -Name @('Prepare.ps1', 'ParentFlow.ps1', 'WorkerFlow.ps1')
}

<#
.SYNOPSIS
    Dot-sources the part per call because the record's scope is gone by phase time, runs the
    phase against it, and returns the phase's output.
#>
function Invoke-SmokeFlowPhase {
    param([Parameter(Mandatory)] [string]$Name,
        [Parameter(Mandatory)] [ValidateSet('Prepare', 'ParentFlow', 'WorkerFlow')] [string]$Phase,
        $Smoke, $Fixture, $Worker)
    . (Join-Path (Join-Path $SmokeFlowDirectory $Name) "$Phase.ps1")
    $entry = "Invoke-$Name$Phase"
    if ($Phase -eq 'Prepare') { return (& $entry $Smoke) }
    if ($Phase -eq 'ParentFlow') { return (& $entry $Smoke $Fixture) }
    return (& $entry $Worker)
}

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
    $recordName = [string](Get-SmokeRecordValue -Record $record -Name 'Name')
    Assert-VerdictScenarioRecord -Name $recordName `
        -Verdict ([string](Get-SmokeRecordValue -Record $record -Name 'Verdict')) `
        -Sample (Get-SmokeRecordValue -Record $record -Name 'Sample') `
        -Mutation (Get-SmokeRecordValue -Record $record -Name 'Mutation')
    $baseName = [System.IO.Path]::GetFileNameWithoutExtension($file)
    if (-not [string]::Equals($recordName, $baseName, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Smoke scenario file '$file' declares Name '$recordName'; the record Name must equal the file base name '$baseName'."
    }
    $script:SmokeScenarioRecords += $record
}
Assert-SmokeScenarioDistinctName -Name @($script:SmokeScenarioRecords | ForEach-Object { [string](Get-SmokeRecordValue -Record $_ -Name 'Name') })

# Every scenario script must be listed: an unlisted file would silently never run.
foreach ($candidate in @(Get-ChildItem -LiteralPath $scenarioDirectory -Filter '*.ps1' -File)) {
    if ($script:ScenarioFiles -notcontains $candidate.Name) {
        throw "Smoke scenario file '$($candidate.Name)' exists but is not listed in `$script:ScenarioFiles; list it explicitly."
    }
}

# Catalog: one entry per scenario record.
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

function Get-SmokeScenarioNamesForError {
    return [string[]](@('All') + @($script:SmokeScenarioCatalog | ForEach-Object { [string]$_.Name }))
}

<#
.SYNOPSIS
    Returns the ordered scenario catalog: one entry per scenario record.

.OUTPUT
    pscustomobject[] with Name, Description, OptIn, TimeoutSeconds, WorkerFields, and Record
    (the fixed-shape scenario record).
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
