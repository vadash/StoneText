<# .SYNOPSIS
  Lists the model ids a pasted online profile can use.
.DESCRIPTION
  Takes the one-line profile JSON pasted into Settings (name, type, url, key,
  model, ...) or a bare -Url/-Key pair, calls GET <base>/models with the
  profile key, and prints one model id per line, sorted. The base is the
  profile url with a trailing /chat/completions stripped, matching
  OnlineWireClient.Endpoint which appends that suffix when missing.
.EXAMPLE
  pwsh build/Show-OnlineModels.ps1 -ProfileJson '{"name":"nvidia-01","type":"openai","url":"https://host/v1/chat/completions","key":"nvapi-...","model":"..."}'
.EXAMPLE
  Get-Clipboard | pwsh build/Show-OnlineModels.ps1
.EXAMPLE
  pwsh build/Show-OnlineModels.ps1 -Url https://host/v1/chat/completions -Key nvapi-...
#>
[CmdletBinding()]
param(
    [Parameter(ValueFromPipeline = $true)]
    [string]$ProfileJson = "",
    [string]$Url = "",
    [string]$Key = "",
    [string]$ModelsUrl = "",
    [int]$TimeoutSeconds = 30
)

process {
    if ([string]::IsNullOrWhiteSpace($ProfileJson) -and [string]::IsNullOrWhiteSpace($Url)) {
        try { $ProfileJson = Get-Clipboard -Raw } catch { $ProfileJson = "" }
    }
    $ProfileJson = ($ProfileJson | Out-String).Trim()
    if ($ProfileJson.StartsWith('"') -and $ProfileJson.EndsWith('"') -and $ProfileJson.Length -ge 2) {
        # Pasted through a quoting layer; unwrap once.
        $ProfileJson = $ProfileJson.Substring(1, $ProfileJson.Length - 2)
    }

    $profileName = ""
    if (-not [string]::IsNullOrWhiteSpace($ProfileJson)) {
        try {
            $profile = $ProfileJson | ConvertFrom-Json
        } catch {
            throw "Not profile JSON: $($_.Exception.Message)`nPaste one {...} line or pass -Url/-Key."
        }
        if ([string]::IsNullOrWhiteSpace($Url)) { $Url = "$($profile.url)" }
        if ([string]::IsNullOrWhiteSpace($Key)) { $Key = "$($profile.key)" }
        $profileName = "$($profile.name)"
        if ([string]::IsNullOrWhiteSpace($Url) -or [string]::IsNullOrWhiteSpace($Key)) {
            throw "Profile JSON has no url/key fields. Paste one {...} line or pass -Url/-Key."
        }
    }
    if ([string]::IsNullOrWhiteSpace($Url)) { throw "Missing -Url (or -ProfileJson with a url field)." }
    if ([string]::IsNullOrWhiteSpace($Key)) { throw "Missing -Key (or -ProfileJson with a key field)." }
    $Key = $Key.Trim()
    if ([string]::IsNullOrWhiteSpace($ModelsUrl)) {
        $base = $Url.Trim().TrimEnd('/')
        if ($base -match '(?i)/chat/completions$') {
            $base = $base.Substring(0, $base.Length - '/chat/completions'.Length)
        }
        $ModelsUrl = "$base/models"
    }

    $headers = @{ Authorization = "Bearer $Key" }
    try {
        $payload = Invoke-RestMethod -Method Get -Uri $ModelsUrl -Headers $headers -TimeoutSec $TimeoutSeconds
    } catch {
        throw "GET $ModelsUrl failed: $($_.Exception.Message)"
    }

    $rows = @()
    if ($null -ne $payload.data) { $rows = @($payload.data) }
    elseif ($payload -is [array]) { $rows = @($payload) }
    else { throw "Unexpected /models shape; expected {`"data`":[{`"id`":...}]}." }

    $ids = foreach ($row in $rows) {
        if ($row -is [string]) { $row }
        elseif ($null -ne $row.id) { "$($row.id)" }
    }
    $ids = @($ids | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Sort-Object -Unique)
    if ($profileName -ne "") { Write-Host "${profileName}: $($ids.Count) model(s) via $ModelsUrl" }
    else { Write-Host "$($ids.Count) model(s) via $ModelsUrl" }
    $ids
}
