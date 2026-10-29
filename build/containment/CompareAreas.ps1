<#
.SYNOPSIS
    The remaining difference areas and the comparator entry point that runs all seven.

.DESCRIPTION
    Loaded fourth by build/tools/ContainmentProbe.ps1, after the record helpers and the first four areas.
    Compare-ContainmentState is the public verdict: it runs every area in the fixed order the capture
    records, and it accepts a live capture or a reloaded JSON one.
#>

# The tools area: the resolved source list per command name, compared as an ordered set so a
# reordered PATH is visible and a newly shadowing interpreter is visible with it.
function Compare-ContainmentToolsArea {
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [System.Collections.Generic.List[object]]$Into,
        [AllowNull()] $Before,
        [AllowNull()] $After
    )
    $index = {
        param($Value)
        $map = @{}
        foreach ($entry in (Get-ContainmentItems $Value)) {
            $map[[string](Get-ContainmentField -Record $entry -Name 'name')] =
            @(Get-ContainmentItems (Get-ContainmentField -Record $entry -Name 'resolved') | ForEach-Object { [string]$_ })
        }
        return $map
    }
    $beforeMap = & $index (Get-ContainmentField -Record $Before -Name 'tools')
    $afterMap = & $index (Get-ContainmentField -Record $After -Name 'tools')
    $names = @(@($beforeMap.Keys) + @($afterMap.Keys) | Sort-Object -Unique)
    foreach ($name in $names) {
        $beforeList = @(if ($beforeMap.ContainsKey($name)) { $beforeMap[$name] } else { @() })
        $afterList = @(if ($afterMap.ContainsKey($name)) { $afterMap[$name] } else { @() })
        $beforeText = @($beforeList | ForEach-Object { [string]$_ })
        $afterText = @($afterList | ForEach-Object { [string]$_ })
        if (($beforeText -join "`n") -ne ($afterText -join "`n")) {
            $added = @($afterText | Where-Object { $beforeText -notcontains $_ })
            $removed = @($beforeText | Where-Object { $afterText -notcontains $_ })
            $parts = @()
            if ($added.Count -gt 0) { $parts += ('resolved added ' + (Format-ContainmentNames $added)) }
            if ($removed.Count -gt 0) { $parts += ('resolved removed ' + (Format-ContainmentNames $removed)) }
            if ($parts.Count -eq 0) { $parts += 'resolution order changed' }
            New-ContainmentDifference -Into $Into -Area 'tools' -Detail ("tool $name " + ($parts -join '; '))
        }
    }
}

# The globalRoots area: exists and entryCount per fixed root, keyed by path. A changed
# lastWriteUtc alone is not a difference (see Compare-ContainmentHashField): touching a
# directory is not the same claim as a build writing into it, and the probe cannot attribute it.
function Compare-ContainmentGlobalRootsArea {
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [System.Collections.Generic.List[object]]$Into,
        [AllowNull()] $Before,
        [AllowNull()] $After
    )
    $index = {
        param($Value)
        $map = @{}
        foreach ($entry in (Get-ContainmentItems $Value)) {
            $map[[string](Get-ContainmentField -Record $entry -Name 'path')] = $entry
        }
        return $map
    }
    $beforeMap = & $index (Get-ContainmentField -Record $Before -Name 'globalRoots')
    $afterMap = & $index (Get-ContainmentField -Record $After -Name 'globalRoots')
    $paths = @(@($beforeMap.Keys) + @($afterMap.Keys) | Sort-Object -Unique)
    foreach ($path in $paths) {
        if (-not $beforeMap.ContainsKey($path)) {
            New-ContainmentDifference -Into $Into -Area 'globalRoots' -Detail "root $path recorded only after the run"
            continue
        }
        if (-not $afterMap.ContainsKey($path)) {
            New-ContainmentDifference -Into $Into -Area 'globalRoots' -Detail "root $path recorded only before the run"
            continue
        }
        $beforeEntry = $beforeMap[$path]
        $afterEntry = $afterMap[$path]
        $beforeExists = [bool](Get-ContainmentField -Record $beforeEntry -Name 'exists')
        $afterExists = [bool](Get-ContainmentField -Record $afterEntry -Name 'exists')
        if ($beforeExists -ne $afterExists) {
            New-ContainmentDifference -Into $Into -Area 'globalRoots' -Detail "root $path exists changed $beforeExists -> $afterExists"
            continue
        }
        $beforeCount = [int](Get-ContainmentField -Record $beforeEntry -Name 'entryCount')
        $afterCount = [int](Get-ContainmentField -Record $afterEntry -Name 'entryCount')
        if ($beforeCount -ne $afterCount) {
            New-ContainmentDifference -Into $Into -Area 'globalRoots' -Detail "root $path entryCount changed $beforeCount -> $afterCount"
        }
    }
}

# The appData area: the set of immediate child folder names under LOCALAPPDATA and APPDATA.
function Compare-ContainmentAppDataArea {
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [System.Collections.Generic.List[object]]$Into,
        [AllowNull()] $Before,
        [AllowNull()] $After
    )
    $beforeSection = Get-ContainmentField -Record $Before -Name 'appData'
    $afterSection = Get-ContainmentField -Record $After -Name 'appData'
    foreach ($scope in @('localAppData', 'roamingAppData')) {
        $beforeNames = @(Get-ContainmentItems (Get-ContainmentField -Record $beforeSection -Name $scope) | ForEach-Object { [string]$_ })
        $afterNames = @(Get-ContainmentItems (Get-ContainmentField -Record $afterSection -Name $scope) | ForEach-Object { [string]$_ })
        $diff = Get-ContainmentSetDifference -Before $beforeNames -After $afterNames
        if (@($diff.added).Count -gt 0) {
            New-ContainmentDifference -Into $Into -Area 'appData' `
                -Detail ("$scope folder added: " + (Format-ContainmentNames @($diff.added)))
        }
        if (@($diff.removed).Count -gt 0) {
            New-ContainmentDifference -Into $Into -Area 'appData' `
                -Detail ("$scope folder removed: " + (Format-ContainmentNames @($diff.removed)))
        }
    }
}

# The tempExecutables area: the top-level executable name set per temp root.
function Compare-ContainmentTempArea {
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [System.Collections.Generic.List[object]]$Into,
        [AllowNull()] $Before,
        [AllowNull()] $After
    )
    $index = {
        param($Value)
        $map = @{}
        foreach ($entry in (Get-ContainmentItems $Value)) {
            $rootKey = ([string](Get-ContainmentField -Record $entry -Name 'root')).ToLowerInvariant()
            $map[$rootKey] = [ordered]@{
                root  = [string](Get-ContainmentField -Record $entry -Name 'root')
                names = @(Get-ContainmentItems (Get-ContainmentField -Record $entry -Name 'names') | ForEach-Object { [string]$_ })
            }
        }
        return $map
    }
    $beforeMap = & $index (Get-ContainmentField -Record $Before -Name 'tempExecutables')
    $afterMap = & $index (Get-ContainmentField -Record $After -Name 'tempExecutables')
    $roots = @(@($beforeMap.Keys) + @($afterMap.Keys) | Sort-Object -Unique)
    foreach ($rootKey in $roots) {
        if (-not $beforeMap.ContainsKey($rootKey)) {
            New-ContainmentDifference -Into $Into -Area 'tempExecutables' -Detail "temp root $rootKey recorded only after the run"
            continue
        }
        if (-not $afterMap.ContainsKey($rootKey)) {
            New-ContainmentDifference -Into $Into -Area 'tempExecutables' -Detail "temp root $rootKey recorded only before the run"
            continue
        }
        $diff = Get-ContainmentSetDifference -Before $beforeMap[$rootKey].names -After $afterMap[$rootKey].names
        if (@($diff.added).Count -gt 0) {
            New-ContainmentDifference -Into $Into -Area 'tempExecutables' `
                -Detail ("temp root $($afterMap[$rootKey].root) executable added: " + (Format-ContainmentNames @($diff.added)))
        }
        if (@($diff.removed).Count -gt 0) {
            New-ContainmentDifference -Into $Into -Area 'tempExecutables' `
                -Detail ("temp root $($afterMap[$rootKey].root) executable removed: " + (Format-ContainmentNames @($diff.removed)))
        }
    }
}

<#
.SYNOPSIS
    Names every difference between two containment captures, area by area.

.DESCRIPTION
    Both arguments may be a live Get-ContainmentState record (ordered dictionaries) or a
    capture reloaded from JSON (PSCustomObjects); every field is read through
    Get-ContainmentField so the two shapes compare identically.

    Rules: path, environment and registry values are compared by hash and a difference names the
    area and the field, never the raw value. The registry uninstall inventories are compared as
    name sets and name the added and removed subkeys, capped at ten names plus a count. Tools are
    compared as ordered source lists per command name. globalRoots are compared by exists and
    entryCount only - a changed lastWriteUtc alone is NOT a difference, because a read cannot
    bump a directory stamp but neither can this probe attribute one, so the stamp is context and
    never a verdict. appData and tempExecutables are compared as name sets.

    AllowedRoots is accepted and recorded for provenance but NEVER suppresses a difference: the
    contract being proved is that nothing outside .work/ changes, so a suppression list would
    let the probe excuse exactly the change it exists to catch.

.PARAMETER Before
    The earlier capture.

.PARAMETER After
    The later capture.

.PARAMETER AllowedRoots
    Roots the caller intends the build to stay inside. Recorded in the result; it suppresses
    nothing.

.OUTPUT
    { identical; differences = @(@{ area; detail }); checked = @(area names); allowed_roots }
#>
function Compare-ContainmentState {
    param(
        [Parameter(Mandatory)] [AllowNull()] $Before,
        [Parameter(Mandatory)] [AllowNull()] $After,
        [string[]]$AllowedRoots
    )

    $differences = [System.Collections.Generic.List[object]]::new()
    $checked = [System.Collections.Generic.List[string]]::new()

    $areas = @(
        @{ name = 'path'; action = { Compare-ContainmentPathArea -Into $differences -Before $Before -After $After } }
        @{ name = 'environment'; action = { Compare-ContainmentEnvironmentArea -Into $differences -Before $Before -After $After } }
        @{ name = 'registry'; action = { Compare-ContainmentRegistryArea -Into $differences -Before $Before -After $After } }
        @{ name = 'tools'; action = { Compare-ContainmentToolsArea -Into $differences -Before $Before -After $After } }
        @{ name = 'globalRoots'; action = { Compare-ContainmentGlobalRootsArea -Into $differences -Before $Before -After $After } }
        @{ name = 'appData'; action = { Compare-ContainmentAppDataArea -Into $differences -Before $Before -After $After } }
        @{ name = 'tempExecutables'; action = { Compare-ContainmentTempArea -Into $differences -Before $Before -After $After } }
    )
    foreach ($area in $areas) {
        & $area.action
        [void]$checked.Add($area.name)
    }

    return [ordered]@{
        identical     = ($differences.Count -eq 0)
        differences   = @($differences)
        checked       = @($checked)
        allowed_roots = @($AllowedRoots | Where-Object { $_ })
    }
}
