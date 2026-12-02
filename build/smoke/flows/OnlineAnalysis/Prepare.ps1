<#
.SYNOPSIS
    The OnlineAnalysis fixture: a staged app copy with a local-stub .env entry, a fresh data
    root, and the tiny two-character dialogue book.
#>

<#
.SYNOPSIS
    Builds the fixture hashtable the OnlineAnalysis parent flow reads.

.PARAMETER smoke
    The scenario parent context.

.OUTPUT
    Ordered map with AppDir, DataRoot, BookStem, StubPort, EnvPath, StubLogPath, LaunchDir, and Book.
#>
function Invoke-OnlineAnalysisPrepare {
    param($smoke)
    # No fixture worker is staged: analysis runs the app's own online pipeline against the
    # local stub below, and the bundle's edge worker stays live (unused by this scenario).
    $stage = New-SmokeStage -Smoke $smoke -Tag 'online-analysis' -Book 'casting-automatic.epub' `
        -Bundle @('runtime/booknlp/python.exe')

    # A free loopback port for the stub; the .env entry beside the executable is what the
    # app's own entry counter reads to enable the Online source.
    $probe = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
    $probe.Start()
    $port = $probe.LocalEndpoint.Port
    $probe.Stop()
    $entry = [ordered]@{
        name              = 'stub'
        type              = 'openai'
        url               = "http://127.0.0.1:$port"
        key               = 'stub-key'
        model             = 'stub-model'
        max_input_tokens  = 8000
        max_output_tokens = 2000
    }
    $envPath = Join-Path $stage.AppDir '.env'
    ($entry | ConvertTo-Json -Compress) | Set-Content -LiteralPath $envPath -Encoding Ascii

    $stage['StubPort'] = $port
    $stage['EnvPath'] = $envPath
    $stage['StubLogPath'] = Join-Path $smoke.SmokeRoot 'online-stub-log.jsonl'
    if (Test-Path -LiteralPath $stage['StubLogPath']) {
        Remove-Item -LiteralPath $stage['StubLogPath'] -Force
    }
    return $stage
}
