# ---------------- Relocation (published-bundle invariance) helpers. ----------------

# The four files whose hashes pin the relocated application copy: the executable the shell
# starts, the bundled interpreter, the worker script the app spawns, and one staged model
# asset. A size-only diff could hide a rewritten binary of the same size; these hashes cannot.
$script:RelocationPinnedFiles = @(
    'StoneText.exe'
    'runtime/booknlp/python.exe'
    'workers/booknlp/worker.py'
    'models/spacy/en_core_web_sm/config.cfg'
)

function Get-AppTreeState {
    # One recursive walk of the relocated application folder: every file's bytes by
    # application-relative forward-slash path, plus the pinned-file hashes. The file map stays
    # in the scenario fixture (it is far too large for evidence); only the diff is recorded.
    param([Parameter(Mandatory)] [string]$AppDir)
    $root = (Get-Item -LiteralPath $AppDir).FullName
    $files = @{}
    $total = [int64]0
    $count = 0
    foreach ($file in @(Get-ChildItem -LiteralPath $root -Recurse -File -Force -ErrorAction SilentlyContinue)) {
        $relative = $file.FullName.Substring($root.Length).TrimStart('\', '/') -replace '\\', '/'
        $files[$relative] = [int64]$file.Length
        $total += [int64]$file.Length
        $count++
    }
    $pinned = [ordered]@{}
    foreach ($relative in $script:RelocationPinnedFiles) {
        $path = Join-Path $root ($relative -replace '/', '\')
        $pinned[$relative] = if (Test-Path -LiteralPath $path -PathType Leaf) { Get-BuildSha256 $path } else { '<missing>' }
    }
    return [ordered]@{
        fileCount    = $count
        totalBytes   = $total
        files        = $files
        pinnedHashes = $pinned
    }
}

function Compare-AppTreeState {
    # Compares two Get-AppTreeState results, excluding the named paths (config.json: the
    # harness rewrites it before launch, so it is a harness fact, not an application write).
    param($Before, $After, [string[]]$Excluded = @())
    $isExcluded = { param($relative) @($Excluded) -contains [string]$relative }
    $added = @()
    $removed = @()
    $changed = @()
    foreach ($relative in @($After.files.Keys)) {
        if (& $isExcluded $relative) { continue }
        if (-not $Before.files.ContainsKey($relative)) { $added += [string]$relative; continue }
        if ([int64]$Before.files[$relative] -ne [int64]$After.files[$relative]) { $changed += [string]$relative }
    }
    foreach ($relative in @($Before.files.Keys)) {
        if (& $isExcluded $relative) { continue }
        if (-not $After.files.ContainsKey($relative)) { $removed += [string]$relative }
    }
    foreach ($relative in @($Before.pinnedHashes.Keys)) {
        if ($Before.pinnedHashes[$relative] -ne $After.pinnedHashes[$relative] -and
            $changed -notcontains $relative -and -not (& $isExcluded $relative)) {
            $changed += [string]$relative
        }
    }
    return [ordered]@{
        addedFiles       = @($added | Sort-Object)
        removedFiles     = @($removed | Sort-Object)
        changedFiles     = @($changed | Sort-Object)
        fileCountBefore  = [int]$Before.fileCount
        fileCountAfter   = [int]$After.fileCount
        totalBytesBefore = [int64]$Before.totalBytes
        totalBytesAfter  = [int64]$After.totalBytes
    }
}

function Get-AppBytecodePaths {
    # Any __pycache__ directory or .pyc file under the application folder: the tree a -B/-I
    # child must never leave behind.
    param([Parameter(Mandatory)] [string]$AppDir)
    return @(Get-ChildItem -LiteralPath $AppDir -Recurse -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -eq '__pycache__' -or $_.Extension -eq '.pyc' } |
            ForEach-Object { $_.FullName })
}

function Get-TempExecutableState {
    # Top-level *.exe/*.dll names per temp root. TOP LEVEL ONLY is deliberate: a recursive walk
    # of a real user temp directory is unbounded, so the recorded scope says exactly this.
    param([string[]]$Roots)
    if (-not $Roots -or $Roots.Count -eq 0) {
        $Roots = @([System.IO.Path]::GetTempPath(), (Join-Path $env:LOCALAPPDATA 'Temp'))
    }
    $state = @()
    $seen = @{}
    foreach ($root in $Roots) {
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        $full = $root.TrimEnd('\', '/')
        if (-not $full) { continue }
        $key = $full.ToLowerInvariant()
        if ($seen.ContainsKey($key)) { continue }
        $seen[$key] = $true
        if (-not (Test-Path -LiteralPath $full -PathType Container)) { continue }
        $names = @(Get-ChildItem -LiteralPath $full -File -ErrorAction SilentlyContinue |
                Where-Object { $_.Extension -eq '.exe' -or $_.Extension -eq '.dll' } |
                ForEach-Object { $_.Name } | Sort-Object)
        $state += [ordered]@{ root = $full; names = @($names) }
    }
    return , @($state)
}

function Compare-TempExecutableState {
    # Per root, the file names present now that were absent before.
    param($Before, $After)
    $beforeByName = @{}
    foreach ($entry in @($Before)) { $beforeByName[([string]$entry.root).ToLowerInvariant()] = @($entry.names) }
    $new = @()
    foreach ($entry in @($After)) {
        $key = ([string]$entry.root).ToLowerInvariant()
        $known = if ($beforeByName.ContainsKey($key)) { @($beforeByName[$key]) } else { @() }
        $names = @(@($entry.names) | Where-Object { $known -notcontains $_ })
        if ($names.Count -gt 0) { $new += [ordered]@{ root = [string]$entry.root; names = @($names) } }
    }
    return , @($new)
}
