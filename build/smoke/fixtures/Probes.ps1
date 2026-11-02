# ---------------- Runtime probes. ----------------

function Get-VersionsProbeSource {
    return @'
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
}

# Mirrors workers/booknlp/worker.py apply_thread_policy(): env exists before torch loads,
# intra-op 4 and inter-op 1 are set before any model work.
function Get-PolicyProbeSource {
    return @'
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
}

function Invoke-RuntimeProbe {
    param([string]$RuntimeDir, [string]$Script, [string]$ScriptName, [hashtable]$Environment = @{})
    $probeFile = Join-Path $smokeTemp "probe-$ScriptName-$PID.py"
    Set-Content -Path $probeFile -Value $Script -Encoding UTF8
    foreach ($key in $Environment.Keys) { Set-Item -Path "env:$key" -Value $Environment[$key] }
    try {
        # -B: the probe must not write bytecode into the tree it is measuring; a probe that ran
        # without it turned a verified release into a release its manifest no longer describes.
        $result = Invoke-TreeProcess -FilePath (Join-Path $RuntimeDir 'python.exe') `
            -ArgumentList @('-B', $probeFile) -DeadlineSeconds 600 `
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
