<#
.SYNOPSIS
    Bounded, read-only capture of the global machine state a contained build must not touch, and
    the comparator that names every difference between two captures.

.DESCRIPTION
    Ticket 27 (spec 15.5 and 16). The containment claim is not "the build only tried to write
    under .work" but "here is the machine state before, here it is after, and nothing moved".
    Get-ContainmentState takes that snapshot and Compare-ContainmentState names every
    difference, so the proof is an argument about observed state rather than about intent.

    Every probe here is READ-ONLY and cheap. Registry keys are opened with the read-only
    OpenSubKey overload, values are read with DoNotExpandEnvironmentNames so a REG_EXPAND_SZ
    value hashes the stored bytes instead of a string that depends on the calling process's
    environment, and nothing outside .work/ is ever written. The two things a snapshot cannot
    do read-only are recorded as such: uninstall inventory (names only, no error-suppression
    games) and directory timestamps (read, never used as the sole evidence of a write).

    The areas captured, each a fixed and bounded sample:
      path             the USER and MACHINE Path registry values and the child-visible
                       $env:PATH, each as value plus SHA-256
      environment      the machine-wide tool variables a build could set (PYTHONPATH,
                       PYTHONHOME, HF_HOME, HF_HUB_CACHE, TRANSFORMERS_CACHE, UV_CACHE_DIR,
                       PIP_CACHE_DIR, NUGET_PACKAGES, DOTNET_CLI_HOME) in the user registry
                       environment, the machine registry environment, and this process
      registry         the value records above with each key's last-write stamp, plus the
                       user and machine Uninstall subkey name sets (a new global install shows
                       up as a new subkey)
      tools            where this machine resolves python, python3, py, ffmpeg, ffprobe,
                       dotnet and pip, via Get-Command rather than a where.exe child
      globalRoots      the fixed package-manager and toolchain roots (pip, Programs\Python,
                       APPDATA\Python, .nuget\packages, .dotnet, .cache, .python,
                       LOCALAPPDATA\Microsoft\dotnet, Program Files\dotnet, ProgramData\
                       chocolatey) with exists/entryCount/lastWriteUtc
      appData          the sorted immediate child DIRECTORY names of %LOCALAPPDATA% and
                       %APPDATA%, the visible trace of a tool that wrote outside the workspace
      tempExecutables  top-level *.exe/*.dll names per deduplicated temp root

    HONEST LIMITS. This is a bounded sample of the global locations a build tool would
    plausibly write, compared before and after. It is NOT a syscall audit, NOT a filesystem
    filter driver, and NOT a Process Monitor trace: a write to an arbitrary unprobed path,
    to a registry key outside the two environment keys and the two Uninstall inventories, or
    to a subkey of an uninstall entry, would not appear here. The temp scan is top level only
    because a recursive walk of a real user temp directory is unbounded, and it covers the temp
    roots THIS probe process sees: build/Invoke-ContainmentProbe.ps1 Initializes the harness
    before the first capture, so [System.IO.Path]::GetTempPath() and $env:TEMP both resolve into
    .work/scratch/tmp/containment and this area proves the contained temp stayed clean. It
    therefore does NOT observe the real per-user temp folder: a leak straight into the user's own
    %TEMP% is outside this sample, deliberately, because the process-wide redirection is what
    keeps the probe from comparing a directory other applications rewrite while the build runs
    and calling their churn a containment failure. Directory and key last-write stamps are
    recorded as context, never as the sole evidence of a change: a read can bump nothing but a
    directory's own timestamp is not a write by this build. The uninstall inventories are read
    through this process's registry view, so a 32-bit install that lands only in the WOW6432Node
    view is outside the sample.

    AllowedRoots is accepted and recorded by the comparator but NEVER suppresses a
    difference. The contract being proved is that nothing outside .work/ changes; a
    suppression list would let the probe excuse exactly the state change it exists to catch,
    so the list is evidence of intent only.

    Invoke-ContainmentProbeSelfTest proves the comparator against synthetic records, so the
    comparison rules cannot rot into prose.
#>

$script:ContainmentSchemaVersion = 1

# The two value-bearing environment keys. Both are read, never written.
$script:ContainmentUserEnvironmentKey = 'Environment'
$script:ContainmentMachineEnvironmentKey = 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment'

# The install inventories: a new global install appears as a new subkey name.
$script:ContainmentUninstallKeys = @(
    [ordered]@{ hive = 'CurrentUser'; path = 'Software\Microsoft\Windows\CurrentVersion\Uninstall' }
    [ordered]@{ hive = 'LocalMachine'; path = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall' }
)

# The tool variables a build would set to redirect a toolchain at itself. Missing is recorded
# as present=false rather than omitted, so an absent variable appearing later is a difference.
$script:ContainmentToolVariables = @(
    'PYTHONPATH', 'PYTHONHOME', 'HF_HOME', 'HF_HUB_CACHE', 'TRANSFORMERS_CACHE',
    'UV_CACHE_DIR', 'PIP_CACHE_DIR', 'NUGET_PACKAGES', 'DOTNET_CLI_HOME'
)

# What `where` would find, resolved through the same lookup without a child process.
$script:ContainmentToolCommands = @('python', 'python3', 'py', 'ffmpeg', 'ffprobe', 'dotnet', 'pip')

# The compared areas, in the order the comparator reports them.
$script:ContainmentAreas = @(
    'path', 'environment', 'registry', 'tools', 'globalRoots', 'appData', 'tempExecutables'
)

<#
.SYNOPSIS
    Lowercase hex SHA-256 of a string, or $null when the input is $null.

.DESCRIPTION
    Values are never stored verbatim: PYTHONPATH can carry a token or a machine path, and a
    probe that quoted it would turn a containment proof into a secret leak. The hash is the
    whole record.
#>
function Get-ContainmentTextSha256 {
    # [object] and not [string]: PowerShell coerces a $null argument into '' for a [string]
    # parameter, which would record the hash of the empty string for a value that is ABSENT.
    # An absent value hashes to $null so 'present = false' and 'present = true with empty text'
    # stay different records.
    param([AllowNull()] [object]$Text)
    if ($null -eq $Text) { return $null }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes([string]$Text)
        return ([System.BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-', '').ToLowerInvariant()
    } finally {
        $sha.Dispose()
    }
}

# One registry root object by the record's hive name.
function Get-ContainmentRegistryRoot {
    param([Parameter(Mandatory)] [string]$Hive)
    switch ($Hive) {
        'CurrentUser' { return [Microsoft.Win32.Registry]::CurrentUser }
        'LocalMachine' { return [Microsoft.Win32.Registry]::LocalMachine }
        default { throw "containment probe: unknown registry hive '$Hive'." }
    }
}

# The read-only raw-stored timestamp of the key a handle refers to. RegQueryInfoKey reports the
# key's own last-write stamp; .NET exposes no managed equivalent on RegistryKey, so the one
# read-only P/Invoke in this module is compiled lazily (only when a real capture runs, never for
# the synthetic self-test) and the handle is only ever queried, never modified.
function Get-ContainmentRegistryLastWrite {
    param([Parameter(Mandatory)] [Microsoft.Win32.RegistryKey]$Key)
    if (-not ('StoneText.Build.ContainmentRegStamp' -as [type])) {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

namespace StoneText.Build
{
    public static class ContainmentRegStamp
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint Low;
            public uint High;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegQueryInfoKeyW")]
        private static extern int RegQueryInfoKey(IntPtr key, IntPtr className, IntPtr classNameLength,
            IntPtr reserved, out uint subKeyCount, out uint maxSubKeyLength, out uint maxClassLength,
            out uint valueCount, out uint maxValueNameLength, out uint maxValueLength,
            IntPtr securityDescriptor, out FILETIME lastWriteTime);

        // Read-only: RegQueryInfoKey only reports. A zero stamp means "not recorded".
        public static string LastWriteUtc(Microsoft.Win32.SafeHandles.SafeRegistryHandle handle)
        {
            if (handle == null || handle.IsInvalid) { return null; }
            uint subKeyCount, maxSubKeyLength, maxClassLength, valueCount, maxValueNameLength, maxValueLength;
            FILETIME stamp;
            int status = RegQueryInfoKey(handle.DangerousGetHandle(), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                out subKeyCount, out maxSubKeyLength, out maxClassLength, out valueCount,
                out maxValueNameLength, out maxValueLength, IntPtr.Zero, out stamp);
            if (status != 0) { return null; }
            long ticks = ((long)stamp.High << 32) | stamp.Low;
            if (ticks == 0) { return null; }
            try { return DateTime.FromFileTimeUtc(ticks).ToString("o"); } catch { return null; }
        }
    }
}
"@
    }
    return [StoneText.Build.ContainmentRegStamp]::LastWriteUtc($Key.Handle)
}

# Opens one subkey read-only. The writable OpenSubKey overload is never used: a probe that
# could write would have to be audited like a build.
function Open-ContainmentSubKey {
    param([Parameter(Mandatory)] [string]$Hive, [Parameter(Mandatory)] [string]$Path)
    $root = Get-ContainmentRegistryRoot -Hive $Hive
    try {
        return $root.OpenSubKey($Path, $false)
    } catch {
        return $null
    }
}

# One registry value, read raw. DoNotExpandEnvironmentNames is deliberate: expansion depends on
# the calling process's environment, so an expanded read would make the hash of an unchanged
# REG_EXPAND_SZ value differ between two captures taken in differently-configured processes.
function Get-ContainmentRegistryValue {
    param(
        [AllowNull()] $Key,
        [Parameter(Mandatory)] [string]$Name
    )
    if ($null -eq $Key) { return $null }
    try {
        return $Key.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    } catch {
        return $null
    }
}

# A registry value that may be a string, an expanded string or a numeric type, as the text whose
# hash is recorded. Binary values cannot appear in an environment key, but base64 keeps one
# that did from silently hashing as "System.Byte[]".
function ConvertTo-ContainmentValueText {
    param([AllowNull()] $Value)
    if ($null -eq $Value) { return $null }
    if ($Value -is [byte[]]) { return [System.Convert]::ToBase64String($Value) }
    return [string]$Value
}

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

# --- capture ------------------------------------------------------------------------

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
    Reads the seven areas named at the top of this file. Nothing is written anywhere and no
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

# --- comparison ---------------------------------------------------------------------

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

# --- self-test -----------------------------------------------------------------------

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

