<#
.SYNOPSIS
    Proves the clear guard refuses the targets that would delete the wrong tree.

.DESCRIPTION
    Loaded fourth by build/BuildHarness.ps1, after build/core/harness/Clear.ps1 has defined
    Assert-BuildClearTarget, which is the one thing this self-test exercises.

    The clear path is reachable from a command line, so a guard that widened by one branch is
    a delete of the user's repository. The acceptance case is every real clear run.
#>

<#
.SYNOPSIS
    Proves the clear guard refuses the targets that would delete the wrong tree.

.OUTPUT
    Writes one 'Build clear self-test passed: ...' line.
#>
function Invoke-BuildClearSelfTest {
    $layout = Get-BuildLayout
    $rejected = [ordered]@{
        'repository root' = $layout.Repo
        'work root'       = $layout.Work
        'wildcard'        = (Join-Path $layout.Scratch '*')
    }
    foreach ($case in $rejected.GetEnumerator()) {
        $message = ''
        try { Assert-BuildClearTarget -Root ([string]$case.Value) | Out-Null } catch { $message = [string]$_.Exception.Message }
        if ($message -notlike 'refusing*') {
            throw "Build clear self-test: the $($case.Key) case '$($case.Value)' was not refused: '$message'"
        }
    }

    Write-Host 'Build clear self-test passed: a repository root, a work root and a wildcard target are refused.'
}
