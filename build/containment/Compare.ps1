<#
.SYNOPSIS
    Record-shape helpers and the first four difference areas.

.DESCRIPTION
    Loaded third by build/tools/ContainmentProbe.ps1, after the capture part defines the record shape they
    read. A capture is compared through Get-ContainmentField so a live ordered dictionary and a
    reloaded PSCustomObject compare identically; the helpers below are the only place that shape is
    interpreted, and no comparison here ever reports a value, only the area and the field that moved.
#>

# One property of a record that may be an ordered dictionary (fresh capture) or a PSCustomObject
# (reloaded capture). The comparator must read the two the same way or the Before/After files
# would compare differently from the in-memory records.
function Get-ContainmentField {
    param([AllowNull()] $Record, [Parameter(Mandatory)] [string]$Name)
    if ($null -eq $Record) { return $null }
    if ($Record -is [System.Collections.IDictionary]) {
        if ($Record.Contains($Name)) { return $Record[$Name] }
        return $null
    }
    $property = $Record.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

# A record's list field as an array of items, whatever shape the caller supplied: a live capture
# hands ordered dictionaries, a reloaded JSON file hands PSCustomObjects, and an absent field
# yields an empty result rather than $null so callers can count without a guard. The array is
# returned WITHOUT a comma prefix: callers both index it and pipe it, and an unenumerated array
# in a pipeline would arrive as one item.
function Get-ContainmentItems {
    param([AllowNull()] $Value)
    $items = [System.Collections.Generic.List[object]]::new()
    if ($null -ne $Value) {
        foreach ($item in $Value) { [void]$items.Add($item) }
    }
    return $items.ToArray()
}

# One difference record. The detail names the AREA and the field that moved, never the value:
# the whole point of hashing values is that the evidence can be printed and shared.
function New-ContainmentDifference {
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [System.Collections.Generic.List[object]]$Into,
        [Parameter(Mandatory)] [string]$Area,
        [Parameter(Mandatory)] [string]$Detail
    )
    [void]$Into.Add([ordered]@{ area = $Area; detail = $Detail })
}

# Names at most ten entries of a set difference and counts the rest, so one noisy uninstall
# inventory cannot bury the differences that matter.
function Format-ContainmentNames {
    param([AllowEmptyCollection()] [string[]]$Names)
    $sorted = @($Names | Sort-Object -Unique)
    if ($sorted.Count -le 10) { return ($sorted -join ', ') }
    return (($sorted[0..9] -join ', ') + " and $($sorted.Count - 10) more")
}

# A set difference as the added and removed names, walked both ways so an entry that appeared
# and one that vanished are both named.
function Get-ContainmentSetDifference {
    param(
        [AllowEmptyCollection()] [string[]]$Before,
        [AllowEmptyCollection()] [string[]]$After
    )
    $beforeSet = @($Before | Sort-Object -Unique)
    $afterSet = @($After | Sort-Object -Unique)
    return [ordered]@{
        added   = @($afterSet | Where-Object { $beforeSet -notcontains $_ })
        removed = @($beforeSet | Where-Object { $afterSet -notcontains $_ })
    }
}

# Compares one hash-bearing record pair. A record that exists on one side only is a difference;
# a changed hash is a difference; a changed LAST-WRITE STAMP ALONE IS NOT. A directory or key
# stamp is not evidence of a write by this build - a read cannot bump it but neither can the
# probe prove who did - so the stamp is context a reader can inspect and never a verdict.
function Compare-ContainmentHashField {
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [System.Collections.Generic.List[object]]$Into,
        [Parameter(Mandatory)] [string]$Area,
        [Parameter(Mandatory)] [string]$Label,
        [AllowNull()] $Before,
        [AllowNull()] $After
    )
    $beforeRaw = Get-ContainmentField -Record $Before -Name 'sha256'
    $afterRaw = Get-ContainmentField -Record $After -Name 'sha256'
    # Absent on both sides is unchanged: a machine without that value is not a difference from
    # itself, which is why the null case is a skip rather than a difference.
    if ($null -eq $beforeRaw -and $null -eq $afterRaw) { return }
    if ($null -eq $beforeRaw -or $null -eq $afterRaw) {
        $side = if ($null -eq $beforeRaw) { 'before' } else { 'after' }
        New-ContainmentDifference -Into $Into -Area $Area -Detail "$Label value absent from the $side capture"
        return
    }
    $beforeSha = [string]$beforeRaw
    $afterSha = [string]$afterRaw
    if ($beforeSha -ne $afterSha) {
        New-ContainmentDifference -Into $Into -Area $Area -Detail "$Label hash changed $($beforeSha.Substring(0, 12))... -> $($afterSha.Substring(0, 12))..."
    }
}

# The path area: USER, MACHINE and process PATH, each by hash.
function Compare-ContainmentPathArea {
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [System.Collections.Generic.List[object]]$Into,
        [AllowNull()] $Before,
        [AllowNull()] $After
    )
    $beforeSection = Get-ContainmentField -Record $Before -Name 'path'
    $afterSection = Get-ContainmentField -Record $After -Name 'path'
    foreach ($scope in @('user', 'machine', 'process')) {
        Compare-ContainmentHashField -Into $Into -Area 'path' -Label "path.$scope" `
            -Before (Get-ContainmentField -Record $beforeSection -Name $scope) `
            -After (Get-ContainmentField -Record $afterSection -Name $scope)
    }
}

# The environment area, keyed by name AND scope: the same variable in the user registry and in
# this process are two different pieces of machine state.
function Compare-ContainmentEnvironmentArea {
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [System.Collections.Generic.List[object]]$Into,
        [AllowNull()] $Before,
        [AllowNull()] $After
    )
    $index = {
        param($Value)
        $map = @{}
        foreach ($entry in (Get-ContainmentItems $Value)) {
            $key = ([string](Get-ContainmentField -Record $entry -Name 'name')) + '|' +
            ([string](Get-ContainmentField -Record $entry -Name 'scope'))
            $map[$key] = $entry
        }
        return $map
    }
    $beforeMap = & $index (Get-ContainmentField -Record $Before -Name 'environment')
    $afterMap = & $index (Get-ContainmentField -Record $After -Name 'environment')
    $keys = @(@($beforeMap.Keys) + @($afterMap.Keys) | Sort-Object -Unique)
    foreach ($key in $keys) {
        $label = $key -replace '\|', '.'
        if (-not $beforeMap.ContainsKey($key) -or -not $afterMap.ContainsKey($key)) {
            $side = if ($beforeMap.ContainsKey($key)) { 'after' } else { 'before' }
            New-ContainmentDifference -Into $Into -Area 'environment' -Detail "$label record missing from the $side capture"
            continue
        }
        $beforeEntry = $beforeMap[$key]
        $afterEntry = $afterMap[$key]
        $beforePresent = [bool](Get-ContainmentField -Record $beforeEntry -Name 'present')
        $afterPresent = [bool](Get-ContainmentField -Record $afterEntry -Name 'present')
        if ($beforePresent -ne $afterPresent) {
            New-ContainmentDifference -Into $Into -Area 'environment' -Detail "$label presence changed $beforePresent -> $afterPresent"
            continue
        }
        Compare-ContainmentHashField -Into $Into -Area 'environment' -Label $label `
            -Before ([ordered]@{ sha256 = (Get-ContainmentField -Record $beforeEntry -Name 'valueSha256') }) `
            -After ([ordered]@{ sha256 = (Get-ContainmentField -Record $afterEntry -Name 'valueSha256') })
    }
}

# The registry area: every recorded environment value by hash, then the two uninstall subkey
# inventories as name sets. lastWriteUtc is deliberately not compared, per the reasoning on
# Compare-ContainmentHashField.
function Compare-ContainmentRegistryArea {
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [System.Collections.Generic.List[object]]$Into,
        [AllowNull()] $Before,
        [AllowNull()] $After
    )
    $index = {
        param($Value)
        $map = @{}
        foreach ($entry in (Get-ContainmentItems (Get-ContainmentField -Record $Value -Name 'values'))) {
            $key = ([string](Get-ContainmentField -Record $entry -Name 'key')) + '|' +
            ([string](Get-ContainmentField -Record $entry -Name 'name'))
            $map[$key] = $entry
        }
        return $map
    }
    $beforeMap = & $index (Get-ContainmentField -Record $Before -Name 'registry')
    $afterMap = & $index (Get-ContainmentField -Record $After -Name 'registry')
    $keys = @(@($beforeMap.Keys) + @($afterMap.Keys) | Sort-Object -Unique)
    foreach ($key in $keys) {
        $label = 'registry value ' + $key
        if (-not $beforeMap.ContainsKey($key)) {
            New-ContainmentDifference -Into $Into -Area 'registry' -Detail "$label appeared after the run"
            continue
        }
        if (-not $afterMap.ContainsKey($key)) {
            New-ContainmentDifference -Into $Into -Area 'registry' -Detail "$label disappeared after the run"
            continue
        }
        Compare-ContainmentHashField -Into $Into -Area 'registry' -Label $label `
            -Before ([ordered]@{ sha256 = (Get-ContainmentField -Record $beforeMap[$key] -Name 'valueSha256') }) `
            -After ([ordered]@{ sha256 = (Get-ContainmentField -Record $afterMap[$key] -Name 'valueSha256') })
    }

    $uninstallIndex = {
        param($Section)
        $map = @{}
        foreach ($entry in (Get-ContainmentItems (Get-ContainmentField -Record $Section -Name 'uninstall'))) {
            $map[[string](Get-ContainmentField -Record $entry -Name 'hive')] =
            Get-ContainmentItems (Get-ContainmentField -Record $entry -Name 'names')
        }
        return $map
    }
    $beforeUninstall = & $uninstallIndex (Get-ContainmentField -Record $Before -Name 'registry')
    $afterUninstall = & $uninstallIndex (Get-ContainmentField -Record $After -Name 'registry')
    $hives = @(@($beforeUninstall.Keys) + @($afterUninstall.Keys) | Sort-Object -Unique)
    foreach ($hive in $hives) {
        $beforeNames = @(if ($beforeUninstall.ContainsKey($hive)) { $beforeUninstall[$hive] } else { @() })
        $afterNames = @(if ($afterUninstall.ContainsKey($hive)) { $afterUninstall[$hive] } else { @() })
        $diff = Get-ContainmentSetDifference -Before $beforeNames -After $afterNames
        if (@($diff.added).Count -gt 0) {
            New-ContainmentDifference -Into $Into -Area 'registry' `
                -Detail ("uninstall $hive subkey added: " + (Format-ContainmentNames @($diff.added)))
        }
        if (@($diff.removed).Count -gt 0) {
            New-ContainmentDifference -Into $Into -Area 'registry' `
                -Detail ("uninstall $hive subkey removed: " + (Format-ContainmentNames @($diff.removed)))
        }
    }
}
