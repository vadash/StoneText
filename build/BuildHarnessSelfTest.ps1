<#
.SYNOPSIS
    Proves the host guard and the host-path resolution the whole build tree depends on.

.DESCRIPTION
    Assert-PowerShellHost runs at harness load, so it is proven here rather than by a caller:
    a guard that widened by one branch would let a Windows PowerShell 5.1 run get as far as a
    parse error inside a dot-sourced part, naming the wrong file. The acceptance case for the
    passing half is every entry point that starts at all.

.PARAMETER TempDir
    Unused; kept so every self-test has the same call shape.
#>
function Invoke-BuildHarnessSelfTest {
    param([string]$TempDir)

    # Windows PowerShell, and any 5.1 near-miss, is refused by name with the host it found.
    foreach ($case in @(
            @{ edition = 'Desktop'; version = [version]'5.1.26100.9711' }
            @{ edition = 'Core'; version = [version]'7.0.0' }
        )) {
        $failed = ''
        try { Assert-PowerShellHost -Edition $case.edition -Version $case.version } catch { $failed = [string]$_.Exception.Message }
        if ($failed -notlike 'The build tree requires PowerShell 7*') {
            throw "Build harness self-test: the $($case.edition) $($case.version) host was not refused by name. Got: '$failed'"
        }
    }

    # The running host passes, which states the minimum version the guard actually enforces.
    Assert-PowerShellHost

    # The host path is the running executable, so a child starts under the same runtime.
    $hostPath = Get-PowerShellHostPath
    if ([System.IO.Path]::GetFileNameWithoutExtension($hostPath) -ne 'pwsh') {
        throw "Build harness self-test: the host path resolved to '$hostPath', which is not pwsh."
    }

    # A process path that names no file falls back to $PSHOME; two dead candidates are a
    # named failure rather than a child that starts under whatever the PATH happens to hold.
    $fallback = Get-PowerShellHostPath -ProcessPath (Join-Path $TempDir 'absent-pwsh.exe') -InstallRoot $PSHOME
    if ($fallback -ne (Join-Path $PSHOME 'pwsh.exe')) {
        throw "Build harness self-test: a dead process path did not fall back to `$PSHOME. Got: '$fallback'"
    }
    $failed = ''
    try { Get-PowerShellHostPath -ProcessPath (Join-Path $TempDir 'absent-pwsh.exe') -InstallRoot (Join-Path $TempDir 'absent-home') } catch { $failed = [string]$_.Exception.Message }
    if ($failed -notlike '*no PowerShell host*') {
        throw "Build harness self-test: two dead host candidates were not refused by name. Got: '$failed'"
    }

    Write-Host 'Build harness self-test passed: a Windows PowerShell or sub-7.4 host is refused by name, and the host path falls back to $PSHOME.'
}
