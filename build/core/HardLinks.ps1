<#
.SYNOPSIS
    The hard-link primitives: a bundle shares its bytes with the build cache.

.DESCRIPTION
    Immutable tree assets are staged as hard links instead of copies, so the build holds the bytes
    once while the bundle stays a real, archive-transparent tree. The tree walk and
    kernel32!CreateHardLinkW live in one in-memory C# helper, so linking tens of thousands of
    files needs no per-file PowerShell cmdlet; \?\ extended-length paths keep deep trees linkable.
    A failed link is a named failure with both paths and the Win32 error, never a fallback copy.

    Only a source that is immutable or replaced whole may be linked. Move-BuildVendorTree
    replaces a cache tree with one directory move, so no file under it is ever rewritten in place.
#>

if (-not ('StoneText.Build.HardLinkTree' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace StoneText.Build
{
    public static class HardLinkTree
    {
        private const uint FILE_READ_ATTRIBUTES = 0x00000080;
        private const uint FILE_SHARE_READ_WRITE_DELETE = 0x00000007;
        private const uint OPEN_EXISTING = 3;

        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint LowDateTime;
            public uint HighDateTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public FILETIME CreationTime;
            public FILETIME LastAccessTime;
            public FILETIME LastWriteTime;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLinkW(string newFileName, string existingFileName, IntPtr securityAttributes);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string fileName, uint desiredAccess, uint shareMode,
            IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(IntPtr file, out BY_HANDLE_FILE_INFORMATION info);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        private static string ExtendedPath(string path)
        {
            string full = Path.GetFullPath(path);
            if (full.StartsWith("\\\\?\\", StringComparison.Ordinal)) return full;
            if (full.StartsWith("\\\\", StringComparison.Ordinal)) return "\\\\?\\UNC\\" + full.Substring(2);
            return "\\\\?\\" + full;
        }

        private static void EnsureDirectory(string directory, HashSet<string> created)
        {
            if (string.IsNullOrEmpty(directory)) return;
            if (created.Contains(directory)) return;
            Directory.CreateDirectory(directory);
            created.Add(directory);
        }

        private static void LinkFile(string source, string destination)
        {
            if (Directory.Exists(destination))
            {
                throw new IOException("hard link destination '" + destination + "' is a directory.");
            }
            if (File.Exists(destination))
            {
                File.Delete(destination);
            }
            if (!CreateHardLinkW(ExtendedPath(destination), ExtendedPath(source), IntPtr.Zero))
            {
                int error = Marshal.GetLastWin32Error();
                throw new IOException("hard link '" + destination + "' -> '" + source + "' failed: Win32 error " + error + ": " + new Win32Exception(error).Message);
            }
        }

        public static void Create(string source, string destination)
        {
            string sourceFull = Path.GetFullPath(source);
            string destinationFull = Path.GetFullPath(destination);
            if (!File.Exists(sourceFull))
            {
                throw new FileNotFoundException("hard link source '" + sourceFull + "' is not an existing file.", sourceFull);
            }
            if (Directory.Exists(destinationFull))
            {
                throw new IOException("hard link destination '" + destinationFull + "' is a directory.");
            }
            string parent = Path.GetDirectoryName(destinationFull);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            LinkFile(sourceFull, destinationFull);
        }

        public static int LinkTree(string sourceRoot, string destinationRoot, string[] excludeDirs)
        {
            string sourceFull = Path.GetFullPath(sourceRoot).TrimEnd('\\');
            string destinationFull = Path.GetFullPath(destinationRoot).TrimEnd('\\');
            if (!Directory.Exists(sourceFull))
            {
                throw new DirectoryNotFoundException("hard link tree source '" + sourceFull + "' is not an existing directory.");
            }
            HashSet<string> excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (excludeDirs != null)
            {
                foreach (string name in excludeDirs)
                {
                    if (!string.IsNullOrEmpty(name)) excluded.Add(name);
                }
            }
            string sourcePrefix = ExtendedPath(sourceFull);
            string destinationPrefix = ExtendedPath(destinationFull);
            HashSet<string> created = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            EnsureDirectory(destinationFull, created);

            int linked = 0;
            Stack<KeyValuePair<string, string>> pending = new Stack<KeyValuePair<string, string>>();
            pending.Push(new KeyValuePair<string, string>(sourceFull, ""));
            while (pending.Count > 0)
            {
                KeyValuePair<string, string> current = pending.Pop();
                string sourceDir = current.Key;
                string relativeDir = current.Value;
                string destinationDir = relativeDir.Length == 0 ? destinationFull : Path.Combine(destinationFull, relativeDir);
                EnsureDirectory(destinationDir, created);
                foreach (string file in Directory.EnumerateFiles(sourceDir))
                {
                    string name = Path.GetFileName(file);
                    string relative = relativeDir.Length == 0 ? name : relativeDir + "\\" + name;
                    string sourcePath = sourcePrefix + "\\" + relative;
                    string destinationPath = destinationPrefix + "\\" + relative;
                    if (!CreateHardLinkW(destinationPath, sourcePath, IntPtr.Zero))
                    {
                        int error = Marshal.GetLastWin32Error();
                        string destinationPlain = Path.Combine(destinationDir, name);
                        string sourcePlain = Path.Combine(sourceDir, name);
                        if (Directory.Exists(destinationPlain))
                        {
                            throw new IOException("hard link destination '" + destinationPlain + "' is a directory.");
                        }
                        if (File.Exists(destinationPlain))
                        {
                            File.Delete(destinationPlain);
                            if (!CreateHardLinkW(destinationPath, sourcePath, IntPtr.Zero))
                            {
                                error = Marshal.GetLastWin32Error();
                                throw new IOException("hard link '" + destinationPlain + "' -> '" + sourcePlain + "' failed: Win32 error " + error + ": " + new Win32Exception(error).Message);
                            }
                        }
                        else
                        {
                            throw new IOException("hard link '" + destinationPlain + "' -> '" + sourcePlain + "' failed: Win32 error " + error + ": " + new Win32Exception(error).Message);
                        }
                    }
                    linked++;
                }
                foreach (string child in Directory.EnumerateDirectories(sourceDir))
                {
                    string name = Path.GetFileName(child);
                    if (excluded.Contains(name)) continue;
                    string relative = relativeDir.Length == 0 ? name : relativeDir + "\\" + name;
                    pending.Push(new KeyValuePair<string, string>(child, relative));
                }
            }
            return linked;
        }

        public static int GetLinkCount(string path)
        {
            string full = Path.GetFullPath(path);
            IntPtr handle = CreateFileW(ExtendedPath(full), FILE_READ_ATTRIBUTES, FILE_SHARE_READ_WRITE_DELETE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle == new IntPtr(-1))
            {
                int error = Marshal.GetLastWin32Error();
                throw new IOException("could not open '" + full + "' to read its link count: Win32 error " + error + ": " + new Win32Exception(error).Message);
            }
            try
            {
                BY_HANDLE_FILE_INFORMATION info;
                if (!GetFileInformationByHandle(handle, out info))
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new IOException("could not read the link count of '" + full + "': Win32 error " + error + ": " + new Win32Exception(error).Message);
                }
                return (int)info.NumberOfLinks;
            }
            finally
            {
                CloseHandle(handle);
            }
        }
    }
}
"@ | Out-Null
}

<#
.SYNOPSIS
    Links one existing file at a new path.

.PARAMETER Source
    The existing file whose bytes are shared.

.PARAMETER Destination
    The file to create. An existing file there is removed first; a directory there is refused.
#>
function New-BuildHardLink {
    param(
        [Parameter(Mandatory = $true)] [string]$Source,
        [Parameter(Mandatory = $true)] [string]$Destination
    )

    if (-not (Test-Path -LiteralPath $Source -PathType Leaf)) {
        throw "hard link source '$Source' is not an existing file."
    }
    if (Test-Path -LiteralPath $Destination -PathType Container) {
        throw "hard link destination '$Destination' is a directory."
    }
    [StoneText.Build.HardLinkTree]::Create($Source, $Destination)
}

<#
.SYNOPSIS
    Links every file of a source tree at the same relative path under a destination tree.

.PARAMETER Source
    The source directory.

.PARAMETER Destination
    The destination root; created when absent.

.PARAMETER ExcludeDirs
    Directory leaf names to skip at any depth, case-insensitive. Every file below a matched
    directory is left out of the destination tree.
#>
function New-BuildHardLinkTree {
    param(
        [Parameter(Mandatory = $true)] [string]$Source,
        [Parameter(Mandatory = $true)] [string]$Destination,
        [string[]]$ExcludeDirs = @()
    )

    if (-not (Test-Path -LiteralPath $Source -PathType Container)) {
        throw "hard link tree source '$Source' is not an existing directory."
    }
    [void][StoneText.Build.HardLinkTree]::LinkTree($Source, $Destination, [string[]]@($ExcludeDirs))
}

<#
.SYNOPSIS
    Replaces a cache tree whole from a scratch tree and drops its staged consumers.

.DESCRIPTION
    Both roots sit under one work root on one volume, so the move is a rename that holds no copy.

.PARAMETER Source
    The fresh scratch tree. It must be an existing directory, and it no longer exists afterwards.

.PARAMETER Destination
    The cache tree to replace. An existing directory there is removed first.

.PARAMETER Invalidate
    Directories to remove before the move, such as the staged worker bundle runtime, so a crash
    cannot leave a consumer of the old tree reusable. An absent path is ignored.
#>
function Move-BuildVendorTree {
    param(
        [Parameter(Mandatory = $true)] [string]$Source,
        [Parameter(Mandatory = $true)] [string]$Destination,
        [string[]]$Invalidate = @()
    )

    if (-not (Test-Path -LiteralPath $Source -PathType Container)) {
        throw "vendor tree source '$Source' is not an existing directory."
    }

    foreach ($path in @($Invalidate)) {
        if ($path -and (Test-Path -LiteralPath $path)) {
            Remove-Item -LiteralPath $path -Recurse -Force
        }
    }
    if (Test-Path -LiteralPath $Destination) {
        Remove-Item -LiteralPath $Destination -Recurse -Force
    }
    $parent = Split-Path -Parent $Destination
    if ($parent -and -not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }

    try {
        Move-Item -LiteralPath $Source -Destination $Destination -ErrorAction Stop
    } catch {
        throw "move of vendor tree '$Source' -> '$Destination' failed: $($_.Exception.Message)"
    }
}
