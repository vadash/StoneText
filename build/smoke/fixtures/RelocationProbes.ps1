# Mirrors the publish self-containment proof (build/bundle/WorkerBundle.ps1): the loader may resolve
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
        exitCode           = [int]$result.ExitCode
        hasLibopus         = $text.Contains('libopus')
        versionLine        = [string]$versionLine
        pathEmptied        = $true
        emptyPathDirectory = $emptyDir
    }
}
