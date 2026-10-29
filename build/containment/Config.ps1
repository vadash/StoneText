<#
.SYNOPSIS
    The containment probe's fixed configuration, its record hash, and its read-only registry access.

.DESCRIPTION
    Loaded first by build/tools/ContainmentProbe.ps1. The literals below are the closed sample the capture
    and the comparator both agree on, so neither of them spells an area, a variable, or a key twice.
    Every registry read goes through a helper here, and each one opens its key with the read-only
    overload: a probe that could write would have to be audited like a build.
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
