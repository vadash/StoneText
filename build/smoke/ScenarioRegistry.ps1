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
# Explicit manifest, one file per line, in catalog order. A new scenario is added here.
$script:ScenarioFiles = @(
    'ConfigFailure.ps1'
    'SecondCopy.ps1'
    'ImportInteraction.ps1'
    'ThemeToggle.ps1'
    'Settings.ps1'
    'BookAnalysis.ps1'
    'BundleRelocation.ps1'
    'AnalysisInterrupt.ps1'
    'EdgePreview.ps1'
    'CastingManual.ps1'
    'CastingAutomatic.ps1'
    'CarryOverSurface.ps1'
    'ConversionRecovery.ps1'
    'MixedProviders.ps1'
    'CudaFloor.ps1'
    'CudaSynthesis.ps1'
    'OmniVoiceSynthesis.ps1'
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

# A record is invoked with `&`, so its scriptblocks cannot see functions defined in its own
# scope; the flow helpers live in their own part, loaded here before any record runs.
. (Join-Path $PSScriptRoot 'ScenarioFlow.ps1')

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

<#
.SYNOPSIS
    Corruptions a Record candidate tries, one scalar field at a time.

.DESCRIPTION
    Only JSON scalars are corrupted: a boolean flips, a zero number becomes 1 and any other
    number becomes 0, a non-empty string empties and an empty string becomes 'recorded'. Objects
    and arrays are never touched, so the corruption stays one field and the evidence shape stays
    the run's own.

.PARAMETER Value
    The field value to corrupt.

.OUTPUT
    The replacement values to try, in order; an empty array when the value has no corruption.
#>
function Get-SmokeRecordCorruption {
    param($Value)
    if ($Value -is [bool]) { return @(-not [bool]$Value) }
    if ($Value -is [int] -or $Value -is [long] -or $Value -is [double]) {
        if ([double]$Value -eq 0) { return @(1) }
        return @(0)
    }
    if ($Value -is [string]) {
        if ([string]$Value -eq '') { return @('recorded') }
        return @('')
    }
    return @()
}

<#
.SYNOPSIS
    Renders one mutated value as the PowerShell literal the record snippet pastes.

.PARAMETER Value
    The mutated value.

.OUTPUT
    A PowerShell literal: $true/$false, $null, a single-quoted string, or the number itself.
#>
function Get-SmokeRecordValueLiteral {
    param($Value)
    if ($null -eq $Value) { return '$null' }
    if ($Value -is [bool]) { if ([bool]$Value) { return '$true' } return '$false' }
    if ($Value -is [string]) { return ("'" + ([string]$Value -replace "'", "''") + "'") }
    return [string]$Value
}

<#
.SYNOPSIS
    Finds the first one-field corruption the verdict fails, in recorded step and field order.

.DESCRIPTION
    Only top-level steps are corrupted, which is where every committed mutation lives, and only
    scalar fields besides 'step' and 'steps'. The first corruption whose verdict failures contain
    its own <step>.<field> criterion wins, so the search is deterministic for one evidence
    document. A document no single-field corruption fails is refused: the mutation is declared
    by hand, never widened by the tool.

.PARAMETER Evidence
    The evidence document the live run wrote.

.PARAMETER Verdict
    The scenario's verdict function name.

.PARAMETER Name
    The scenario name, for the refusal message.

.OUTPUT
    The mutation hashtable the scenario record declares: Step, Field, Value, Criterion.
#>
function Find-SmokeRecordMutation {
    param($Evidence, [Parameter(Mandatory)] [string]$Verdict, [Parameter(Mandatory)] [string]$Name)
    foreach ($step in @($Evidence.steps)) {
        $stepName = [string]$step.step
        if ([string]::IsNullOrWhiteSpace($stepName)) { continue }
        foreach ($property in @($step.PSObject.Properties | Where-Object { $_.Name -ne 'step' -and $_.Name -ne 'steps' })) {
            foreach ($candidate in @(Get-SmokeRecordCorruption -Value $property.Value)) {
                $clone = $Evidence | ConvertTo-Json -Depth 20 | ConvertFrom-Json
                $target = Get-VerdictStep -Steps $clone.steps -Name $stepName
                $target.PSObject.Properties[$property.Name].Value = $candidate
                $failed = @(Invoke-VerdictFunction -Verdict $Verdict -Evidence $clone)
                if ($failed -contains "$stepName.$($property.Name)") {
                    return @{ Step = $stepName; Field = $property.Name; Value = $candidate; Criterion = "$stepName.$($property.Name)" }
                }
            }
        }
    }
    throw "Smoke Record found no single-field corruption that scenario '$Name' fails; declare the mutation by hand."
}

<#
.SYNOPSIS
    Records a candidate sample and its one-field mutation from a live run.

.DESCRIPTION
    Copies the live evidence document byte-for-byte to build/smoke/samples/<Name>.json, so the
    sample is the run's own document and never hand-written evidence, then searches the first
    one-field corruption the scenario's verdict fails and prints the -Mutation snippet the
    record declares. A run the verdict fails is refused before anything is written, and a
    committed sample is refused without -Force. The printed pair is still a candidate: a human
    pastes it into the scenario record and commits it after review.

.PARAMETER Name
    A catalog scenario name; unknown names throw with the generated name set.

.PARAMETER EvidencePath
    The live run's evidence document, usually evidence/<run-id>/scenario-<Name>.json.

.PARAMETER Force
    Overwrite the committed sample; without it an existing sample throws.

.OUTPUT
    A record with Scenario, Sample, Mutation, and Snippet; the RED (mutated fails) and GREEN
    (live passes) proof is printed beside it.
#>
function Export-SmokeScenarioSample {
    param(
        [Parameter(Mandatory)] [string]$Name,
        [Parameter(Mandatory)] [string]$EvidencePath,
        [switch]$Force
    )
    $entry = Get-SmokeScenario -Name $Name
    if (-not (Test-Path -LiteralPath $EvidencePath -PathType Leaf)) {
        throw "Smoke Record for scenario '$Name' found no evidence document at '$EvidencePath'."
    }
    $target = Join-Path (Join-Path $PSScriptRoot 'samples') "$Name.json"
    if ((Test-Path -LiteralPath $target -PathType Leaf) -and -not $Force) {
        throw "Smoke Record refuses to overwrite the committed sample '$target' for scenario '$Name' without -Force."
    }
    $verdict = [string](Get-SmokeRecordValue -Record $entry.Record -Name 'Verdict')
    $evidence = Get-Content -LiteralPath $EvidencePath -Raw -Encoding UTF8 | ConvertFrom-Json
    $failed = @(Invoke-VerdictFunction -Verdict $verdict -Evidence $evidence)
    if ($failed.Count -ne 0) {
        throw ("Smoke Record refuses to record scenario '$Name': the live run fails " + ($failed -join ', ') + ".")
    }
    Copy-Item -LiteralPath $EvidencePath -Destination $target -Force:$Force
    $mutation = Find-SmokeRecordMutation -Evidence $evidence -Verdict $verdict -Name $Name
    $snippet = ("-Mutation @{{ Step = '{0}'; Field = '{1}'; Value = {2}; Criterion = '{3}' }}" -f
        $mutation.Step, $mutation.Field, (Get-SmokeRecordValueLiteral -Value $mutation.Value), $mutation.Criterion)
    Write-Host "Scenario ${Name}: live run passes $verdict (GREEN)."
    Write-Host "Scenario ${Name}: applying the mutation fails $($mutation.Criterion) (RED)."
    Write-Host $snippet
    return [pscustomobject]@{ Scenario = $Name; Sample = $target; Mutation = $mutation; Snippet = $snippet }
}

# The one cached analysis result a UI-only loop may reuse instead of the real offline analysis,
# with the code hash beside it that forces the live run once the analysis or worker code moves.
$script:SmokeCachedAnalysisPath = Join-Path (Join-Path $PSScriptRoot 'fixtures') 'CachedAnalysis.json'
$script:SmokeCachedAnalysisHashPath = Join-Path (Join-Path $PSScriptRoot 'fixtures') 'CachedAnalysis.sha256'

<#
.SYNOPSIS
    The analysis and worker code the cached result depends on, in a stable order.

.OUTPUT
    Full paths: the app's analysis sources and the BookNLP worker tree beside them.
#>
function Get-SmokeCachedAnalysisCodeFiles {
    $repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $files = New-Object System.Collections.Generic.List[string]
    foreach ($path in @(Get-ChildItem -LiteralPath (Join-Path $repo 'src/StoneText.App/Analysis') -Filter '*.cs' -File -Recurse | Sort-Object -Property FullName)) {
        $files.Add($path.FullName)
    }
    foreach ($path in @(Get-ChildItem -LiteralPath (Join-Path $repo 'workers/booknlp') -File -Recurse | Sort-Object -Property FullName)) {
        $files.Add($path.FullName)
    }
    return [string[]]$files
}

<#
.SYNOPSIS
    Hashes the analysis and worker code the cached result depends on.

.OUTPUT
    Lowercase SHA-256 hex over each file's repo-relative path and bytes, in sorted order, so a
    rename counts the same as a content change.
#>
function Get-SmokeCachedAnalysisCodeHash {
    $repo = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) + [System.IO.Path]::DirectorySeparatorChar
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        foreach ($path in @(Get-SmokeCachedAnalysisCodeFiles)) {
            $relative = [string]$path
            if ($relative.StartsWith($repo)) { $relative = $relative.Substring($repo.Length) }
            $nameBytes = [System.Text.Encoding]::UTF8.GetBytes($relative + "`0")
            $sha.TransformBlock($nameBytes, 0, $nameBytes.Length, $null, 0) | Out-Null
            $content = [System.IO.File]::ReadAllBytes($path)
            if ($content.Length -gt 0) {
                $sha.TransformBlock($content, 0, $content.Length, $null, 0) | Out-Null
            }
        }
        $sha.TransformFinalBlock([byte[]]@(), 0, 0) | Out-Null
        return ([System.BitConverter]::ToString($sha.Hash) -replace '-', '').ToLowerInvariant()
    } finally {
        $sha.Dispose()
    }
}

<#
.SYNOPSIS
    True when the committed analysis hash still matches the tree; false means run live.

.OUTPUT
    [bool]; a missing hash sidecar reads as stale, never as current.
#>
function Test-SmokeCachedAnalysisCurrent {
    if (-not (Test-Path -LiteralPath $script:SmokeCachedAnalysisHashPath -PathType Leaf)) { return $false }
    $expected = ([string](Get-Content -LiteralPath $script:SmokeCachedAnalysisHashPath -Raw -Encoding UTF8)).Trim().ToLowerInvariant()
    if ([string]::IsNullOrWhiteSpace($expected)) { return $false }
    return (Get-SmokeCachedAnalysisCodeHash) -eq $expected
}

<#
.SYNOPSIS
    The one cached analysis result for UI-only loops, with its substitution stamp.

.DESCRIPTION
    Exactly one committed result exists, so UI-only iterations share it instead of rerunning
    the real offline analysis. The live run stays required whenever the analysis or worker
    code changed since the recording: a stale hash throws here, so no caller can reuse the
    cache past its proof. A cached run stamps the returned substitution in its report and
    never counts as the live analysis proof.

.OUTPUT
    A record with Path (the committed result) and Substitution (the report's honesty line).
#>
function Get-SmokeCachedAnalysis {
    if (-not (Test-Path -LiteralPath $script:SmokeCachedAnalysisPath -PathType Leaf)) {
        throw "Smoke cached analysis is missing: $($script:SmokeCachedAnalysisPath) was never recorded; run the live analysis."
    }
    if (-not (Test-SmokeCachedAnalysisCurrent)) {
        throw "Smoke cached analysis is stale: analysis or worker code changed since it was recorded, so a UI-only loop must not reuse it; run the live analysis and re-record the fixture."
    }
    return [pscustomobject]@{
        Path         = $script:SmokeCachedAnalysisPath
        Substitution = 'cached analysis result build/smoke/fixtures/CachedAnalysis.json (derived from a live offline BookNLP run on 2026-11-15; spans and samples remapped to Calibre TXT with whitespace-normalized matching); the real BookNLP model was NOT exercised'
    }
}
