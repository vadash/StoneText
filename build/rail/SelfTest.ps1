function Invoke-WorkerRuntimeRailSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $specs = @(Get-WorkerRuntimeSpecs)
    if ($specs.Count -lt 1) { throw 'worker runtime rail self-test: the spec records are empty.' }
    $pins = @{}
    foreach ($pin in @(
            @{ name = 'python-3.12.10-embed-amd64.zip'; sha256 = ('a' * 64) }
            @{ name = 'get-pip.py'; sha256 = ('b' * 64) }
        )) { $pins[$pin.name] = $pin }
    $context = @{
        Repo        = 'C:\rail-selftest\repo'
        Work        = 'C:\rail-selftest\work'
        Downloads   = 'C:\rail-selftest\downloads'
        Temp        = 'C:\rail-selftest\temp'
        CacheVendor = 'C:\rail-selftest\cache\vendor'
        Bundle      = 'C:\rail-selftest\bundle'
        ProbeRoot   = 'C:\rail-selftest\probe'
        BuildPython = 'C:\rail-selftest\cache\python\build\python.exe'
    }
    # The specs name their own cache keys in the vendor template; supply each key here rather
    # than restating it, so the same spec data drives the self-test and the real bundle.
    foreach ($spec in $specs) {
        foreach ($match in [regex]::Matches($spec.VendorDir, '\{\{(?<key>[A-Za-z][A-Za-z0-9]*)\}\}')) {
            $key = $match.Groups['key'].Value
            if (-not $context.ContainsKey($key)) { $context[$key] = "C:\rail-selftest\cache\$($key.ToLowerInvariant())" }
        }
    }
    # Acceptance: every shipped spec yields exactly one bytecode-free compile step.
    foreach ($spec in $specs) {
        $specContext = $context.Clone()
        $specContext.Runtime = Join-Path $context.Bundle "runtime/$($spec.Name)"
        $specContext.Workers = Join-Path $context.Bundle "workers/$($spec.Name)"
        $plan = @(Get-WorkerRuntimePlan -Spec $spec -Context $specContext -Pins $pins)
        Assert-WorkerRuntimeCompilePurity -Plan $plan -Label $spec.Name
    }
    # The purity rule must refuse a regression, or acceptance proves nothing; the leaking call is
    # assembled from fragments so this file never contains it.
    $leaking = 'py_compile.compile(f, ' + 'doraise=True)'
    $cfile = "cfile = r'C:\rail-selftest\temp\rail-compile.pyc'"
    $cases = @(
        @{ label = 'a compile script that writes beside each source'; needle = 'still writes __pycache__'
            text = 'for f in files:' + "`n    " + $leaking
        }
        @{ label = 'dont_write_bytecode without cfile='; needle = 'cfile='
            text = 'sys.dont_write_bytecode = True' + "`nfor f in files:" + "`n    py_compile.compile(f, optimize=0, doraise=True)"
        }
        @{ label = 'cfile= without dont_write_bytecode'; needle = 'dont_write_bytecode'
            text = $cfile + "`nfor f in files:" + "`n    py_compile.compile(f, cfile=cfile, doraise=True)"
        }
    )
    foreach ($case in $cases) {
        $message = ''
        try {
            Assert-WorkerRuntimeCompilePurity -Label $case.label `
                -Plan @(@{ Kind = 'compile'; Arguments = @('-c', $case.text) })
        } catch { $message = [string]$_.Exception.Message }
        if (-not $message.Contains($case.needle)) {
            throw "worker runtime rail self-test: $($case.label) was not refused for '$($case.needle)': $message"
        }
    }
    # The resolve step is skipped only when every pinned package is vendored at that exact
    # version; anything less resolves again.
    $guard = Join-Path $TempDir 'rail-constraints'
    if (Test-Path -LiteralPath $guard) { Remove-Item -LiteralPath $guard -Recurse -Force }
    $vendor = Join-Path $guard 'vendor'
    New-Item -ItemType Directory -Force -Path $vendor | Out-Null
    $constraints = Join-Path $guard 'constraints.txt'
    Set-Content -LiteralPath $constraints -Value "alpha==1.0`n# a comment`n`nbeta==2.0" -Encoding ASCII
    if (Test-WorkerRuntimeConstraintsSatisfied -Vendor $vendor -ConstraintsFile $constraints) {
        throw 'worker runtime rail self-test: an empty vendor tree satisfied the constraints.'
    }
    New-Item -ItemType Directory -Force -Path "$vendor/alpha-1.0.dist-info" | Out-Null
    if (Test-WorkerRuntimeConstraintsSatisfied -Vendor $vendor -ConstraintsFile $constraints) {
        throw 'worker runtime rail self-test: a missing pinned package satisfied the constraints.'
    }
    New-Item -ItemType Directory -Force -Path "$vendor/beta-2.0.dist-info" | Out-Null
    if (-not (Test-WorkerRuntimeConstraintsSatisfied -Vendor $vendor -ConstraintsFile $constraints)) {
        throw 'worker runtime rail self-test: a complete pinned set was refused.'
    }
    Set-Content -LiteralPath $constraints -Value 'alpha==1.1' -Encoding ASCII
    if (Test-WorkerRuntimeConstraintsSatisfied -Vendor $vendor -ConstraintsFile $constraints) {
        throw 'worker runtime rail self-test: a wrong pinned version satisfied the constraints.'
    }
    Write-Host 'worker runtime rail self-test passed: one bytecode-free compile step per spec, 3 compile-script refusals, constraints guard.'
}
