# A compile step writes .pyc files, and for the worker trees the sources sit inside the staged
# bundle: py_compile's default cfile would ship __pycache__ to every user. Bytecode suppression
# is therefore a property of the plan, checked on every plan the self-test makes.
function Assert-WorkerRuntimeCompilePurity {
    param(
        [object[]]$Plan,
        [string]$Label
    )

    $steps = @($Plan | Where-Object { $_.Kind -eq 'compile' })
    if ($steps.Count -ne 1) {
        throw "worker runtime rail self-test: the plan for '$Label' carries $($steps.Count) compile steps, expected 1."
    }
    $compileText = [string]@($steps[0].Arguments)[1]
    # Split so this check's own source text never reads as the leaking call it forbids; it runs
    # first because it is the sharper signal.
    $leaking = 'py_compile.compile(f, ' + 'doraise=True)'
    if ($compileText.Contains($leaking)) {
        throw "worker runtime rail self-test: the compile step for '$Label' still writes __pycache__ beside each source."
    }
    foreach ($required in @('dont_write_bytecode', 'cfile=')) {
        if (-not $compileText.Contains($required)) {
            throw "worker runtime rail self-test: the compile step for '$Label' does not carry '$required'; bytecode would land beside the sources."
        }
    }
}
