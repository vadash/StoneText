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

function Install-FixtureAnalysisWorker {
    # A deterministic analysis fixture without running BookNLP. The app hardcodes the booknlp
    # worker script path, so the fixture worker is staged OVER it. The pinned model assets
    # stay in place because the app validates them before spawning, and the fixture never
    # loads them. Test infrastructure only.
    param([string]$AppDir, [string]$FixtureWorker = 'carry_over_analysis_worker.py')
    $bookNlpWorkerDir = Join-Path $AppDir 'workers/booknlp'
    $fixtureWorkerSource = Join-Path $repo "tests/fixtures/workers/$FixtureWorker"
    if (-not (Test-Path $fixtureWorkerSource)) { throw "fixture worker missing: $fixtureWorkerSource" }
    if (-not (Test-Path $bookNlpWorkerDir)) { throw "booknlp worker directory missing: $bookNlpWorkerDir" }
    Copy-Item $fixtureWorkerSource (Join-Path $bookNlpWorkerDir 'worker.py') -Force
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
