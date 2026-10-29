<#
.SYNOPSIS
    The seven read-only capture sections and the snapshot that assembles them.

.DESCRIPTION
    Loaded second by build/tools/ContainmentProbe.ps1, after build/containment/Config.ps1 supplies the keys,
    the variable list, and the read-only registry helpers these sections read through. Nothing here
    writes and no child process starts: keys are opened read-only and disposed in a finally, and
    every directory probe is one immediate-child listing.
#>

# The USER and MACHINE Path registry values plus this process's PATH. The record keeps the value
# (PATH is not a secret) and its hash, so the comparator can be hash-only while a reader can
# still see what the machine looked like.
function Get-ContainmentPathSection {
    $userKey = Open-ContainmentSubKey -Hive 'CurrentUser' -Path $script:ContainmentUserEnvironmentKey
    $machineKey = Open-ContainmentSubKey -Hive 'LocalMachine' -Path $script:ContainmentMachineEnvironmentKey
    try {
        $user = ConvertTo-ContainmentValueText (Get-ContainmentRegistryValue -Key $userKey -Name 'Path')
        $machine = ConvertTo-ContainmentValueText (Get-ContainmentRegistryValue -Key $machineKey -Name 'Path')
    } finally {
        if ($userKey) { $userKey.Dispose() }
        if ($machineKey) { $machineKey.Dispose() }
    }
    $process = [string]$env:PATH
    return [ordered]@{
        user    = [ordered]@{ value = $user; sha256 = (Get-ContainmentTextSha256 $user) }
        machine = [ordered]@{ value = $machine; sha256 = (Get-ContainmentTextSha256 $machine) }
        process = [ordered]@{ value = $process; sha256 = (Get-ContainmentTextSha256 $process) }
    }
}

# The tool variables in the user registry environment, the machine registry environment and this
# process. Only the hash of each value is recorded: PYTHONPATH and friends can carry a credential
# or a private path, and a containment proof that quoted them would leak what it was reading.
function Get-ContainmentEnvironmentSection {
    $userKey = Open-ContainmentSubKey -Hive 'CurrentUser' -Path $script:ContainmentUserEnvironmentKey
    $machineKey = Open-ContainmentSubKey -Hive 'LocalMachine' -Path $script:ContainmentMachineEnvironmentKey
    $records = [System.Collections.Generic.List[object]]::new()
    try {
        foreach ($name in $script:ContainmentToolVariables) {
            foreach ($scope in @(
                    @{ name = 'user'; key = $userKey }
                    @{ name = 'machine'; key = $machineKey }
                )) {
                $value = ConvertTo-ContainmentValueText (Get-ContainmentRegistryValue -Key $scope.key -Name $name)
                [void]$records.Add([ordered]@{
                        name        = $name
                        scope       = $scope.name
                        present     = ($null -ne $value)
                        valueSha256 = (Get-ContainmentTextSha256 $value)
                    })
            }
            $processValue = [Environment]::GetEnvironmentVariable($name, 'Process')
            [void]$records.Add([ordered]@{
                    name        = $name
                    scope       = 'process'
                    present     = ($null -ne $processValue)
                    valueSha256 = (Get-ContainmentTextSha256 $processValue)
                })
        }
    } finally {
        if ($userKey) { $userKey.Dispose() }
        if ($machineKey) { $machineKey.Dispose() }
    }
    return @($records)
}

# Every value of the two environment keys with the key's own last-write stamp, and the two
# Uninstall inventories reduced to sorted subkey-name sets: a global install is a new name there.
# ALL values of those keys are recorded, not only the tool variables, because a build that
# appended anything to PATH-adjacent state would otherwise sit in the one place nobody looked.
# The uninstall inventories are read through this process's registry view, so a 32-bit-only
# entry under WOW6432Node is outside this sample.
function Get-ContainmentRegistrySection {
    $values = [System.Collections.Generic.List[object]]::new()
    foreach ($keySpec in @(
            @{ hive = 'CurrentUser'; path = $script:ContainmentUserEnvironmentKey }
            @{ hive = 'LocalMachine'; path = $script:ContainmentMachineEnvironmentKey }
        )) {
        $key = Open-ContainmentSubKey -Hive $keySpec.hive -Path $keySpec.path
        if ($null -eq $key) { continue }
        try {
            $stamp = Get-ContainmentRegistryLastWrite -Key $key
            foreach ($name in @($key.GetValueNames() | Sort-Object)) {
                $text = ConvertTo-ContainmentValueText (Get-ContainmentRegistryValue -Key $key -Name $name)
                [void]$values.Add([ordered]@{
                        key          = "$($keySpec.hive)\$($keySpec.path)"
                        name         = [string]$name
                        valueSha256  = (Get-ContainmentTextSha256 $text)
                        lastWriteUtc = $stamp
                    })
            }
        } finally {
            $key.Dispose()
        }
    }

    $uninstall = [System.Collections.Generic.List[object]]::new()
    foreach ($spec in $script:ContainmentUninstallKeys) {
        $key = Open-ContainmentSubKey -Hive $spec.hive -Path $spec.path
        if ($null -eq $key) {
            [void]$uninstall.Add([ordered]@{
                    hive = $spec.hive; key = $spec.path; lastWriteUtc = $null; names = @()
                })
            continue
        }
        try {
            $stamp = Get-ContainmentRegistryLastWrite -Key $key
            [void]$uninstall.Add([ordered]@{
                    hive         = $spec.hive
                    key          = $spec.path
                    lastWriteUtc = $stamp
                    names        = @($key.GetSubKeyNames() | Sort-Object)
                })
        } finally {
            $key.Dispose()
        }
    }

    return [ordered]@{ values = @($values); uninstall = @($uninstall) }
}

# Where this machine resolves the tools the bundle must not need. Get-Command performs the same
# lookup as `where` without starting a child process, which keeps the probe free of both child
# deadlines and TEMP side effects. An entry with no source (a shell function or an alias named
# like a tool) is dropped: it is not a machine location.
function Get-ContainmentToolSection {
    $records = [System.Collections.Generic.List[object]]::new()
    foreach ($name in $script:ContainmentToolCommands) {
        $resolved = @(Get-Command -Name $name -All -ErrorAction SilentlyContinue |
                ForEach-Object { [string]$_.Source } |
                Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
                Sort-Object)
        [void]$records.Add([ordered]@{ name = $name; resolved = @($resolved) })
    }
    return @($records)
}

# The fixed package-manager and toolchain roots. Entry count is the IMMEDIATE child count, never
# recursive: a recursive walk of a real .nuget or pip cache is seconds of I/O per capture and
# nothing the probe needs. A root whose environment variable is unset is skipped rather than
# recorded at a nonsense path built from an empty variable.
function Get-ContainmentGlobalRootSection {
    $roots = @(
        @{ variable = 'LOCALAPPDATA'; relative = 'pip' }
        @{ variable = 'LOCALAPPDATA'; relative = 'Programs\Python' }
        @{ variable = 'APPDATA'; relative = 'Python' }
        @{ variable = 'USERPROFILE'; relative = '.nuget\packages' }
        @{ variable = 'USERPROFILE'; relative = '.dotnet' }
        @{ variable = 'USERPROFILE'; relative = '.cache' }
        @{ variable = 'USERPROFILE'; relative = '.python' }
        @{ variable = 'LOCALAPPDATA'; relative = 'Microsoft\dotnet' }
        @{ variable = 'ProgramFiles'; relative = 'dotnet' }
        @{ variable = 'ProgramData'; relative = 'chocolatey' }
    )
    $records = [System.Collections.Generic.List[object]]::new()
    foreach ($root in $roots) {
        $base = [Environment]::GetEnvironmentVariable($($root.variable))
        if ([string]::IsNullOrWhiteSpace($base)) { continue }
        $path = Join-Path $base $root.relative
        $exists = Test-Path -LiteralPath $path -PathType Container
        if ($exists) {
            $children = @(Get-ChildItem -LiteralPath $path -Force -ErrorAction SilentlyContinue)
            $entryCount = $children.Count
            $item = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
            $stamp = if ($item) { $item.LastWriteTimeUtc.ToString('o') } else { $null }
        } else {
            $entryCount = 0
            $stamp = $null
        }
        [void]$records.Add([ordered]@{
                path         = $path
                exists       = $exists
                entryCount   = $entryCount
                lastWriteUtc = $stamp
            })
    }
    return @($records)
}

# The immediate child DIRECTORY names of %LOCALAPPDATA% and %APPDATA%: names only, no recursion.
# A tool that wrote outside the workspace while running leaves a new folder here, which is the
# cheapest visible trace of a global install the fixed root list would miss.
function Get-ContainmentAppDataSection {
    $section = [ordered]@{}
    foreach ($pair in @(
            @{ name = 'localAppData'; variable = 'LOCALAPPDATA' }
            @{ name = 'roamingAppData'; variable = 'APPDATA' }
        )) {
        $base = [Environment]::GetEnvironmentVariable($pair.variable)
        if ([string]::IsNullOrWhiteSpace($base) -or -not (Test-Path -LiteralPath $base -PathType Container)) {
            $section[$pair.name] = @()
            continue
        }
        $section[$pair.name] = @(Get-ChildItem -LiteralPath $base -Directory -Force -ErrorAction SilentlyContinue |
                ForEach-Object { $_.Name } | Sort-Object)
    }
    return $section
}

# Top-level *.exe/*.dll names per deduplicated temp root, with the scope recorded in the record
# itself: TOP LEVEL ONLY is deliberate, because a recursive walk of a real user temp directory is
# unbounded.
function Get-ContainmentTempSection {
    $roots = @([System.IO.Path]::GetTempPath(), $env:TEMP)
    $seen = @{}
    $records = [System.Collections.Generic.List[object]]::new()
    foreach ($root in $roots) {
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        $full = ([string]$root).TrimEnd('\', '/')
        if (-not $full) { continue }
        $key = $full.ToLowerInvariant()
        if ($seen.ContainsKey($key)) { continue }
        $seen[$key] = $true
        $names = @()
        if (Test-Path -LiteralPath $full -PathType Container) {
            $names = @(Get-ChildItem -LiteralPath $full -File -Force -ErrorAction SilentlyContinue |
                    Where-Object { $_.Extension -eq '.exe' -or $_.Extension -eq '.dll' } |
                    ForEach-Object { $_.Name } | Sort-Object)
        }
        [void]$records.Add([ordered]@{
                root  = $full
                names = @($names)
                scope = 'top-level *.exe/*.dll names per temp root (a recursive walk of a real user temp is unbounded, so it is deliberately not attempted)'
            })
    }
    return @($records)
}

<#
.SYNOPSIS
    Read-only, bounded capture of the global machine state a contained build must not change.

.DESCRIPTION
    Reads the seven areas named in the parent's synopsis. Nothing is written anywhere and no
    child process is started. Registry keys are opened read-only, values are read without
    environment expansion, and every directory probe is a single immediate-child listing.

    This is a bounded sample, not a syscall audit: a write to an unprobed path does not appear.
    Compare-ContainmentState is what turns two captures into the containment claim.

.PARAMETER Repo
    Repository root, recorded for provenance only.

.OUTPUT
    An ordered record: schema_version, captured_utc, repo, areas, limits, path, environment,
    registry, tools, globalRoots, appData, tempExecutables.
#>
function Get-ContainmentState {
    param([Parameter(Mandatory)] [string]$Repo)

    return [ordered]@{
        schema_version  = $script:ContainmentSchemaVersion
        captured_utc    = [DateTime]::UtcNow.ToString('o')
        repo            = [System.IO.Path]::GetFullPath($Repo)
        areas           = @($script:ContainmentAreas)
        limits          = 'bounded sample of PATH/registry environment, tool resolution, global package and toolset roots, AppData top-level folders, and top-level temp executables; not a syscall or Process Monitor trace, so a write to an unprobed path does not appear'
        path            = Get-ContainmentPathSection
        environment     = Get-ContainmentEnvironmentSection
        registry        = Get-ContainmentRegistrySection
        tools           = Get-ContainmentToolSection
        globalRoots     = Get-ContainmentGlobalRootSection
        appData         = Get-ContainmentAppDataSection
        tempExecutables = Get-ContainmentTempSection
    }
}
