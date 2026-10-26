<#
.SYNOPSIS
    Harness-scope helpers shared by parent and worker modes: application launch and
    configuration, fixtures, containment, and staging.
#>

function Read-Log {
    param([string]$Path)
    if (Test-Path $Path) {
        $content = Get-Content $Path -Raw -ErrorAction SilentlyContinue
        if ($null -eq $content) { return '' }
        return $content.Trim()
    }
    return ''
}

function Test-LockHeld {
    param([string]$DataRoot)
    try {
        $stream = [System.IO.File]::Open((Join-Path $DataRoot '.stonetext.lock'), 'Open', 'ReadWrite', 'None')
        $stream.Dispose()
        return $false
    } catch [System.IO.FileNotFoundException] {
        return $false
    } catch [System.IO.IOException] {
        return $true
    }
}

$runtimeIsolation = @{
    'DOTNET_ROOT' = 'C:\nonexistent-stonetext-runtime'
    'DOTNET_ROOT_X86' = 'C:\nonexistent-stonetext-runtime'
    'DOTNET_MULTILEVEL_LOOKUP' = '0'
}

function Write-AppConfig {
    param([string]$AppDir, [string]$DataRoot)
    @"
{
  "schema_version": 1,
  "data_root": "$($DataRoot.Replace('\', '/'))",
  "edge": { "concurrency": 2 },
  "export": { "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7 }
}
"@ | Set-Content -Path (Join-Path $AppDir 'config.json') -Encoding UTF8
}

function Start-StoneText {
    param([string]$DesktopName, [string]$AppDir, [string]$DataRoot, [string]$Tag, [string]$Arguments = '', [string]$WorkingDirectory = '')
    Write-AppConfig -AppDir $AppDir -DataRoot $DataRoot
    if (-not $WorkingDirectory) { $WorkingDirectory = $DataRoot }
    # The harness redirects HF_HOME/HF_HUB_CACHE into its own cache root for the build tools.
    # The launched product must not inherit that: its bundled BookNLP worker selects the pinned
    # Hugging Face snapshot from the application folder through HF_HOME, and an inherited
    # HF_HUB_CACHE would override it with the (possibly empty) build cache and fail offline.
    $toolingHfHome = $env:HF_HOME
    $toolingHfHubCache = $env:HF_HUB_CACHE
    Remove-Item env:HF_HOME, env:HF_HUB_CACHE -ErrorAction SilentlyContinue
    try {
        $handles = [StoneTextSmoke.Launcher]::StartOnDesktop(
            $DesktopName,
            (Join-Path $AppDir 'StoneText.exe'),
            $Arguments,
            $WorkingDirectory,
            (Join-Path $evidenceDir "$Tag.stdout.log"),
            (Join-Path $evidenceDir "$Tag.stderr.log"))
    } finally {
        if ($null -ne $toolingHfHome) { $env:HF_HOME = $toolingHfHome }
        if ($null -ne $toolingHfHubCache) { $env:HF_HUB_CACHE = $toolingHfHubCache }
    }
    $script:smokePids += [int]$handles[1]
    return @{ Handle = $handles[0]; Pid = [int]$handles[1]; Tag = $Tag }
}

function Stop-App {
    param([hashtable]$App)
    [StoneTextSmoke.Launcher]::Kill($App.Handle)
    [void](Wait-UiaProcessClosed -Driver $driver -TimeoutSeconds 10 -Optional `
        -ExitCodeProbe { [StoneTextSmoke.Launcher]::ExitCode($App.Handle) } `
        -Description "application process $($App.Pid) to exit after kill")
    [StoneTextSmoke.Launcher]::Close($App.Handle)
}

function Wait-Exit {
    param([hashtable]$App, [int]$TimeoutSeconds)
    return Wait-UiaProcessClosed -Driver $driver -TimeoutSeconds $TimeoutSeconds -Optional `
        -ExitCodeProbe { [StoneTextSmoke.Launcher]::ExitCode($App.Handle) } `
        -Description "application process $($App.Pid) to exit"
}

# ---------------- Committed EPUB fixture books. ----------------

# The smoke's books are authored once by the test fixture project
# (tests/StoneText.App.Tests/Fixtures/EpubFixtureSet.cs) and committed under
# tests/fixtures/epub with a generated fixtures.json descriptor that pins each book's size and
# SHA-256. Scenario setup copies a committed book into its staging folder and verifies the pin:
# the smoke never authors an EPUB and never touches the network.
function Get-FixtureBookDirectory {
    return Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'tests/fixtures/epub'
}

function Get-FixtureBookCatalog {
    # The generated descriptor: one entry per committed book, pinned by size and SHA-256.
    $catalogPath = Join-Path (Get-FixtureBookDirectory) 'fixtures.json'
    if (-not (Test-Path $catalogPath)) {
        throw "EPUB fixture catalog missing: $catalogPath (generate it with EpubFixtureGeneratorTests)."
    }
    return Get-Content $catalogPath -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Install-FixtureBook {
    # Copies one committed fixture book into a scenario staging folder and proves the copy is
    # the pinned bytes. The destination is overwritten so a stale book from an earlier run can
    # never leak into the scenario.
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$DestinationDir)
    $fixtureDir = Get-FixtureBookDirectory
    $catalogPath = Join-Path $fixtureDir 'fixtures.json'
    $catalog = Get-FixtureBookCatalog
    $entry = $catalog.books.PSObject.Properties[$Name]
    if (-not $entry) {
        throw "EPUB fixture catalog ${catalogPath} has no entry for book '$Name'."
    }
    $book = $entry.Value
    $source = Join-Path $fixtureDir $Name
    if (-not (Test-Path $source)) { throw "committed EPUB fixture book '$Name' is missing: $source" }
    New-Item -ItemType Directory -Force -Path $DestinationDir | Out-Null
    $epubPath = Join-Path $DestinationDir $Name
    Copy-Item $source $epubPath -Force

    $bytes = (Get-Item $epubPath).Length
    if ($bytes -ne [long]$book.bytes) {
        throw "EPUB fixture '$Name' size mismatch at ${epubPath}: expected $($book.bytes) bytes, got $bytes."
    }
    $sha256 = Get-BuildSha256 $epubPath
    if ($sha256 -ne $book.sha256) {
        throw "EPUB fixture '$Name' SHA-256 mismatch at ${epubPath}: expected $($book.sha256), got $sha256."
    }

    $info = [ordered]@{
        title = $book.title
        provenance = $book.provenance
        chapters = $book.chapters
        words = $book.words
        epub = $epubPath
        epubBytes = $bytes
        epubSha256 = $sha256
    }
    if ($book.PSObject.Properties['excludedChapterProbe']) { $info.excludedChapterProbe = $book.excludedChapterProbe }
    if ($book.PSObject.Properties['characters']) { $info.characters = $book.characters }
    return $info
}

# ---------------- Contained-network analysis helpers. ----------------

# Mechanism: a no-capability AppContainer. Any process in the container gets a kernel token
# without network capability SIDs, so outbound socket connections fail with WSAEACCES — enforced
# by the OS network stack for that process tree, not by an environment variable, proxy, or
# firewall rule. The profile is per-user state created for the smoke and deleted afterwards.

$script:containerName = 'stonetext.smoke.netblock'

$socketProbeSource = @'
import json, os, socket, sys

mode = sys.argv[1]
results = {"mode": mode, "pid": os.getpid(), "probes": []}


def probe(name, action):
    try:
        action()
        results["probes"].append({"probe": name, "connected": True})
    except OSError as error:
        results["probes"].append({
            "probe": name,
            "connected": False,
            "error": "%s: %s" % (type(error).__name__, error),
        })


def raw_ip():
    sock = socket.socket()
    sock.settimeout(8)
    sock.connect(("8.8.8.8", 53))
    sock.close()


def by_name():
    sock = socket.create_connection(("huggingface.co", 443), timeout=8)
    sock.close()


probe("tcp-8.8.8.8:53 (raw IP, no DNS)", raw_ip)
probe("tcp-huggingface.co:443", by_name)

if mode == "in":
    # The real library request path BookNLP would take if it tried to fetch anything.
    for name in ("HF_HUB_OFFLINE", "TRANSFORMERS_OFFLINE", "HF_DATASETS_OFFLINE"):
        os.environ.pop(name, None)
    try:
        from huggingface_hub import hf_hub_download
        hf_hub_download("hf-internal-testing/tiny-random-bert", "config.json")
        results["probes"].append({"probe": "hf_hub_download(config.json)", "connected": True})
    except OSError as error:
        results["probes"].append({
            "probe": "hf_hub_download(config.json)",
            "connected": False,
            "error": "%s: %s" % (type(error).__name__, error),
        })
    except Exception as error:
        results["probes"].append({
            "probe": "hf_hub_download(config.json)",
            "connected": False,
            "error": "%s: %s" % (type(error).__name__, error),
        })

print(json.dumps(results))
'@

$versionsProbeSource = @'
import json, sys
import importlib.metadata as metadata
import torch, transformers, tokenizers, spacy, thinc, booknlp
info = {
    "python": sys.version.split()[0],
    "torch": torch.__version__,
    "transformers": transformers.__version__,
    "tokenizers": tokenizers.__version__,
    "spacy": spacy.__version__,
    "thinc": thinc.__version__,
    "booknlp": metadata.version("booknlp"),
    "torch_default_num_threads": torch.get_num_threads(),
}
print(json.dumps(info))
'@

# Mirrors workers/booknlp/worker.py apply_thread_policy(): env exists before torch loads,
# intra-op 4 and inter-op 1 are set before any model work.
$policyProbeSource = @'
import json, os
for name in ("OMP_NUM_THREADS", "MKL_NUM_THREADS", "OPENBLAS_NUM_THREADS"):
    os.environ.setdefault(name, "4")
import torch
torch.set_num_threads(4)
torch.set_num_interop_threads(1)
info = {
    "env": {name: os.environ.get(name) for name in ("OMP_NUM_THREADS", "MKL_NUM_THREADS", "OPENBLAS_NUM_THREADS")},
    "parallel_info": torch.__config__.parallel_info(),
}
print(json.dumps(info))
'@

function Invoke-RuntimeProbe {
    param([string]$RuntimeDir, [string]$Script, [string]$ScriptName, [hashtable]$Environment = @{})
    $probeFile = Join-Path $smokeTemp "probe-$ScriptName-$PID.py"
    Set-Content -Path $probeFile -Value $Script -Encoding UTF8
    foreach ($key in $Environment.Keys) { Set-Item -Path "env:$key" -Value $Environment[$key] }
    try {
        $result = Invoke-TreeProcess -FilePath (Join-Path $RuntimeDir 'python.exe') `
            -ArgumentList @($probeFile) -DeadlineSeconds 600 `
            -StdoutFile "$probeFile.out" -StderrFile "$probeFile.err"
        if ($result.ExitCode -ne 0 -or -not $result.StdOut) {
            throw "runtime probe '$ScriptName' failed (exit $($result.ExitCode)): $(Read-Log "$probeFile.err")"
        }
        $lastLine = ($result.StdOut.TrimEnd() -split "`r?`n") | Select-Object -Last 1
        return ($lastLine | ConvertFrom-Json)
    } finally {
        foreach ($key in $Environment.Keys) { Remove-Item "env:$key" -ErrorAction SilentlyContinue }
    }
}

function Invoke-SocketProbe {
    # in: inside the no-capability AppContainer (denied). out: caller context (control).
    param([string]$AppDir, [string]$Mode)
    $runtime = Join-Path $AppDir 'runtime/booknlp'
    $probeFile = Join-Path $smokeTemp "socket-probe-$Mode-$PID.py"
    Set-Content -Path $probeFile -Value $socketProbeSource -Encoding UTF8
    $lastLine = $null
    if ($Mode -eq 'out') {
        $env:HF_HOME = Join-Path $SmokeRoot 'cache/hf-control'
        try {
            $result = Invoke-TreeProcess -FilePath (Join-Path $runtime 'python.exe') `
                -ArgumentList @($probeFile, 'out') -DeadlineSeconds 600 `
                -StdoutFile "$probeFile.out" -StderrFile "$probeFile.err"
        } finally {
            Remove-Item env:HF_HOME -ErrorAction SilentlyContinue
        }
        if ($result.ExitCode -ne 0) { throw "socket probe out failed: $(Read-Log "$probeFile.err")" }
        $lastLine = ($result.StdOut.TrimEnd() -split "`r?`n") | Select-Object -Last 1
    } else {
        # The containerized interpreter inherits this environment: point its HF cache inside the
        # granted smoke temp so a denial can only come from the network block, never from a
        # missing write location.
        $env:HF_HOME = Join-Path $smokeTemp "hf-in-$PID"
        New-Item -ItemType Directory -Force -Path $env:HF_HOME | Out-Null
        $handles = [StoneTextSmoke.Container]::StartInContainer(
            $script:containerName,
            (Join-Path $runtime 'python.exe'),
            "`"$probeFile`" in",
            $SmokeRoot,
            "$probeFile.out.log", "$probeFile.err.log", '')
        try {
            $exitCode = Wait-UiaProcessClosed -Driver $driver -TimeoutSeconds 120 -Optional `
                -ExitCodeProbe { [StoneTextSmoke.Launcher]::ExitCode($handles[0]) } `
                -Description 'the in-container socket probe to exit'
            if ($null -eq $exitCode) {
                # Deadline expired: the owned containerized probe is terminated and reaped BEFORE
                # its handle closes, and the timeout is a named failure, never a result.
                [StoneTextSmoke.Launcher]::Kill($handles[0])
                [void](Wait-UiaProcessClosed -Driver $driver -TimeoutSeconds 10 -Optional `
                    -ExitCodeProbe { [StoneTextSmoke.Launcher]::ExitCode($handles[0]) } `
                    -Description 'the terminated in-container socket probe to be reaped')
                throw 'in-container socket probe exceeded its 120s deadline and was terminated.'
            }
            if ($exitCode -ne 0) { throw "socket probe in failed (exit $exitCode): $(Read-Log "$probeFile.err.log")" }
        } finally {
            [StoneTextSmoke.Launcher]::Close($handles[0])
            Remove-Item env:HF_HOME -ErrorAction SilentlyContinue
        }
        $lines = @(Get-Content "$probeFile.out.log" -ErrorAction SilentlyContinue)
        if (-not $lines) { throw "in-container socket probe produced no output: $(Read-Log "$probeFile.err.log")" }
        $lastLine = $lines | Select-Object -Last 1
    }
    return ($lastLine | ConvertFrom-Json)
}

function Grant-ContainerAccess {
    param([string]$Sid, [string[]]$Paths)
    foreach ($path in $Paths) {
        $result = Invoke-TreeProcess -FilePath 'icacls.exe' `
            -ArgumentList @($path, '/grant', "*${Sid}:(OI)(CI)M") -DeadlineSeconds 120
        if ($result.ExitCode -ne 0) {
            $detail = (($result.StdOut, $result.StdErr) -join ' ').Trim()
            throw "icacls grant failed for ${path}: $detail"
        }
    }
}

function Start-StoneTextInContainer {
    param([string]$AppDir, [string]$DataRoot, [string]$Tag, [string]$WorkingDirectory = '')
    Write-AppConfig -AppDir $AppDir -DataRoot $DataRoot
    if (-not $WorkingDirectory) { $WorkingDirectory = $DataRoot }
    $handles = [StoneTextSmoke.Container]::StartInContainer(
        $script:containerName,
        (Join-Path $AppDir 'StoneText.exe'),
        '',
        $WorkingDirectory,
        (Join-Path $evidenceDir "$Tag.stdout.log"),
        (Join-Path $evidenceDir "$Tag.stderr.log"), '')
    $script:smokePids += [int]$handles[1]
    return @{ Handle = $handles[0]; Pid = [int]$handles[1]; Tag = $Tag }
}

function Install-FixtureEdgeWorker {
    # Shared by the casting and conversion-recovery scenarios: the deterministic fixture
    # edge worker is staged OVER the bundle's real worker script because the app hardcodes
    # that path and has no provider override seam. The scenario's catalog is therefore the
    # deterministic fixture, never the live Edge service. Returns the per-spawn control-file
    # path: the app launches the worker with no arguments, so a file read at each one-shot
    # spawn is the minimal deterministic way to flip catalog-ok / catalog-outage mid-session.
    # -Mode selects the initial dispatcher mode; 'mixed' pairs catalog-ok with a synthesize
    # mode read from the same folder's smoke-synth-mode.txt.
    # Test infrastructure only; product code untouched.
    param([string]$AppDir, [string]$Mode = 'catalog-ok')
    $edgeWorkerDir = Join-Path $AppDir 'workers/edge'
    $fixtureWorkerSource = Join-Path $repo 'tests/fixtures/workers/edge_fixture_worker.py'
    if (-not (Test-Path $fixtureWorkerSource)) { throw "fixture worker missing: $fixtureWorkerSource" }
    Copy-Item $fixtureWorkerSource (Join-Path $edgeWorkerDir 'edge_fixture_worker.py') -Force
    @'
"""Smoke-only dispatcher over the deterministic fixture edge worker.

Staged by the casting and conversion-recovery smoke scenarios in place of the production
worker script: the application launches the worker with no arguments, so a mode control file
read at each one-shot spawn is the deterministic catalog-ok / catalog-outage / mixed switch.
"""
import os
import runpy
import sys

_here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, _here)
with open(os.path.join(_here, "smoke-mode.txt"), "r", encoding="ascii") as _handle:
    _mode = _handle.read().strip() or "catalog-ok"
print("fixture edge worker dispatcher: mode %s" % _mode, file=sys.stderr, flush=True)
sys.argv = [sys.argv[0], "--mode", _mode]
runpy.run_path(os.path.join(_here, "edge_fixture_worker.py"), run_name="__main__")
'@ | Set-Content -Path (Join-Path $edgeWorkerDir 'worker.py') -Encoding Ascii
    $modeFile = Join-Path $edgeWorkerDir 'smoke-mode.txt'
    Set-Content -Path $modeFile -Value $Mode -Encoding Ascii
    return $modeFile
}

function Get-WorkerPythonPids {
    # Live python.exe processes whose command line points into the given application directory.
    param([string]$AppDir)
    $prefix = $AppDir.TrimEnd('\').ToLowerInvariant()
    $pids = @()
    foreach ($process in @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'")) {
        if ($process.CommandLine -and $process.CommandLine.ToLowerInvariant().Contains($prefix)) {
            $pids += [int]$process.ProcessId
        }
    }
    return $pids
}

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

# Mirrors the publish self-containment proof (build/WorkerBundle.ps1): the loader may resolve
# native dependencies only from the application directory plus explicit user directories, then
# the real production import stack must still load and tokenize. The audit hook COUNTS network
# events (it never blocks them): no event means nothing in this stack tried to reach out.
$relocationProbeSource = @'
import ctypes, json, os, sys

app_dir = os.path.abspath(sys.argv[1])
model_path = os.path.join(app_dir, "models", "spacy", "en_core_web_sm")

WATCHED = ("socket.connect", "socket.getaddrinfo", "urllib.Request", "http.client.connect")
counts = {}


def audit_hook(event, args):
    if event in WATCHED:
        counts[event] = counts.get(event, 0) + 1


sys.addaudithook(audit_hook)

# Boot state, read before any project import: the interpreter's own ._pth has no
# "import site" line and -I sets sys.flags.no_site, so ambient site resolution never ran.
boot_site_imported = "site" in sys.modules
boot_no_site = int(sys.flags.no_site)
path_before_imports = list(sys.path)

LOAD_LIBRARY_SEARCH_APPLICATION_DIR = 0x200
LOAD_LIBRARY_SEARCH_USER_DIRS = 0x400
if not ctypes.windll.kernel32.SetDefaultDllDirectories(
        LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_SEARCH_USER_DIRS):
    raise SystemExit("SetDefaultDllDirectories failed")

import importlib.metadata as metadata
import torch, transformers, tokenizers, spacy, thinc, booknlp

if not os.path.isdir(model_path):
    raise SystemExit("staged spaCy pipeline missing: " + model_path)
nlp = spacy.load(model_path)
tokens = [token.text for token in nlp.tokenizer("Don't go -- it's 3.5%!")]

app_prefix = os.path.normcase(app_dir.rstrip("\\/")) + os.sep


def inside_app(entry):
    if not entry:
        return False
    return os.path.normcase(os.path.abspath(entry)).startswith(app_prefix)


site_module = sys.modules.get("site")
info = {
    "python": sys.version.split()[0],
    "isolated": bool(sys.flags.isolated),
    "site_imported": boot_site_imported,
    "site_no_site_flag": boot_no_site,
    "site_imported_after_imports": "site" in sys.modules,
    "site_user_site_enabled": bool(getattr(site_module, "ENABLE_USER_SITE", False)) if site_module else False,
    "site_path_unchanged": list(sys.path) == path_before_imports,
    "sys_executable": sys.executable,
    "sys_prefix": sys.prefix,
    "app_dir": app_dir,
    "path": [str(entry) for entry in sys.path],
    "path_outside_app": [str(entry) for entry in sys.path if entry and not inside_app(entry)],
    "model_components": list(nlp.pipe_names),
    "tokens": tokens,
    "network_events": [{"event": name, "count": counts[name]} for name in sorted(counts)],
    "torch": torch.__version__,
    "transformers": transformers.__version__,
    "spacy": spacy.__version__,
    "booknlp": metadata.version("booknlp"),
}
print(json.dumps(info))
'@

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
        addedFiles      = @($added | Sort-Object)
        removedFiles    = @($removed | Sort-Object)
        changedFiles    = @($changed | Sort-Object)
        fileCountBefore = [int]$Before.fileCount
        fileCountAfter  = [int]$After.fileCount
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
    return ,@($state)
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
    return ,@($new)
}

function Invoke-RelocationRuntimeProbe {
    # Runs the relocated interpreter with -B -I so the probe cannot write bytecode into the copy
    # it is proving, under the offline environment the worker sets for itself.
    param(
        [Parameter(Mandatory)] [string]$AppDir,
        [string]$TempDir,
        [int]$DeadlineSeconds = 600
    )
    if (-not $TempDir) { $TempDir = $smokeTemp }
    New-Item -ItemType Directory -Force -Path $TempDir | Out-Null
    $probeFile = Join-Path $TempDir "relocation-runtime-probe-$PID.py"
    Set-Content -Path $probeFile -Value $relocationProbeSource -Encoding UTF8
    $savedOffline = @{}
    foreach ($name in @('HF_HUB_OFFLINE', 'TRANSFORMERS_OFFLINE')) {
        $savedOffline[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        Set-Item -Path "env:$name" -Value '1'
    }
    try {
        $result = Invoke-TreeProcess -FilePath (Join-Path $AppDir 'runtime/booknlp/python.exe') `
            -ArgumentList @('-B', '-I', $probeFile, $AppDir) -DeadlineSeconds $DeadlineSeconds `
            -StdoutFile "$probeFile.out" -StderrFile "$probeFile.err"
    } finally {
        foreach ($name in $savedOffline.Keys) {
            if ($null -eq $savedOffline[$name]) {
                Remove-Item "env:$name" -ErrorAction SilentlyContinue
            } else {
                Set-Item -Path "env:$name" -Value $savedOffline[$name]
            }
        }
    }
    if ($result.ExitCode -ne 0 -or -not $result.StdOut) {
        throw "relocated runtime probe failed (exit $($result.ExitCode)): $(Read-Log "$probeFile.err")"
    }
    $lastLine = ($result.StdOut.TrimEnd() -split "`r?`n") | Select-Object -Last 1
    $info = $lastLine | ConvertFrom-Json
    $info | Add-Member -NotePropertyName exitCode -NotePropertyValue ([int]$result.ExitCode)
    return $info
}

function Invoke-RelocationFfmpegProbe {
    # The relocated FFmpeg must answer with its own build facts while PATH is an empty
    # directory: a system FFmpeg on PATH cannot satisfy this, only the bundled one can.
    param(
        [Parameter(Mandatory)] [string]$AppDir,
        [string]$TempDir,
        [int]$DeadlineSeconds = 120
    )
    if (-not $TempDir) { $TempDir = $smokeTemp }
    $emptyDir = Join-Path $TempDir 'relocation-empty-path'
    New-Item -ItemType Directory -Force -Path $emptyDir | Out-Null
    foreach ($stale in @(Get-ChildItem -LiteralPath $emptyDir -File -ErrorAction SilentlyContinue)) {
        Remove-Item -LiteralPath $stale.FullName -Force
    }
    $savedPath = $env:PATH
    $stdoutFile = Join-Path $TempDir 'relocation-ffmpeg.out'
    $stderrFile = Join-Path $TempDir 'relocation-ffmpeg.err'
    $env:PATH = $emptyDir
    try {
        $result = Invoke-TreeProcess -FilePath (Join-Path $AppDir 'runtime/ffmpeg/ffmpeg.exe') `
            -ArgumentList @('-hide_banner', '-version') -DeadlineSeconds $DeadlineSeconds `
            -StdoutFile $stdoutFile -StderrFile $stderrFile
    } finally {
        $env:PATH = $savedPath
    }
    $text = [string]$result.StdOut
    $versionLine = @(($text -split "`r?`n") | Where-Object { $_ -match '^ffmpeg version ' }) | Select-Object -First 1
    return [ordered]@{
        exitCode          = [int]$result.ExitCode
        hasLibopus        = $text.Contains('libopus')
        versionLine       = [string]$versionLine
        pathEmptied       = $true
        emptyPathDirectory = $emptyDir
    }
}
