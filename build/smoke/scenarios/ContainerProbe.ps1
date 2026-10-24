<#
.SYNOPSIS
    ContainerProbe: the kernel-enforced AppContainer network block (opt-in).
#>

New-SmokeScenario -Name 'ContainerProbe' -TimeoutSeconds 0 -WorkerFields @() -OptIn `
    -Description 'AppContainer network-block probe (opt-in; needs elevated ancestor traverse grants).' `
    -Prepare {
        param($smoke)
        $smoke.ContainerUsed = $true
        $probeAppDir = Join-Path $smoke.SmokeRoot 'container-probe-app'
        New-Item -ItemType Directory -Force -Path $probeAppDir | Out-Null
        # The runner quotes each argument; paths with spaces stay single arguments.
        Invoke-BuildRobocopy -Name 'probe runtime staging' -ArgumentList @(
            (Join-Path $smoke.PublishDir 'runtime\booknlp'),
            (Join-Path $probeAppDir 'runtime\booknlp'),
            '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
        $sid = $smoke.ContainerSid()
        $smoke.GrantContainerAccess($sid, @($probeAppDir, $smoke.SmokeTemp))
        return @{ ProbeAppDir = $probeAppDir; Sid = $sid }
    } `
    -ParentFlow {
        param($smoke, $fixture)
        try {
            $inProbe = $smoke.ProbeSockets($fixture.ProbeAppDir, 'in')
            $outProbe = $smoke.ProbeSockets($fixture.ProbeAppDir, 'out')
        } catch {
            if ($_.Exception.Message -match 'CreateProcessW failed.*error 2') {
                throw ("AppContainer launch denied: the container SID lacks traverse on a repo ancestor " +
                    "directory (CreateProcessW reports it as file-not-found). Grant 'RX' for the derived " +
                    "SID on every ancestor from the drive root down to .work/scratch/smoke in an ELEVATED console, " +
                    "then rerun. Full diagnosis: AGENTS.md, 'AppContainer network-block'.")
            }
            throw
        }
        $steps = New-EvidenceStepList
        Add-EvidenceStep -Steps $steps -Step @{ step = 'inside-probe'; probes = @($inProbe.probes) }
        Add-EvidenceStep -Steps $steps -Step @{ step = 'outside-probe'; probes = @($outProbe.probes) }
        Add-EvidenceStep -Steps $steps -Step @{ step = 'container'; name = $smoke.ContainerName; sid = $fixture.Sid }
        return @{
            Steps  = $steps
            Report = [ordered]@{
                container   = $smoke.ContainerName
                sid         = $fixture.Sid
                inContainer = $inProbe
                outside     = $outProbe
            }
        }
    } `
    -Verdict 'ContainerProbe'
