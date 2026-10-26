<#
.SYNOPSIS
    Stages the pinned PSScriptAnalyzer module and runs the repository's PowerShell lint and
    format gate.

.DESCRIPTION
    PSScriptAnalyzer is a PowerShell Gallery module, and this repository may not install a
    global tool (AGENTS.md). This module owns the one pin (build/pssa-manifest.json), the cached
    .nupkg under .work/cache/downloads, the verified extraction under .work/cache/vendor/pssa,
    and the settings file the formatter and the linter share (build/PSScriptAnalyzerSettings.psd1).

    Every pin is verified twice: the downloaded package against its published SHA-256 and byte
    count, and the extracted module manifest against the pinned version. The module loads from
    the vendor path alone, so no machine-wide PSScriptAnalyzer can stand in for it.

    The formatter is the authority on layout: Invoke-Formatter rewrites a file, and the same
    settings then lint it. Lint findings the formatter owns are therefore reported only when the
    file is unformatted, which keeps one rule and one fixer per defect.
#>

$script:PssaManifestFileName = 'pssa-manifest.json'

<#
.SYNOPSIS
    Loads and validates the one PSScriptAnalyzer pin.

.PARAMETER ManifestPath
    Path to build/pssa-manifest.json.

.OUTPUT
    The pin record with version, url, sha256, bytes, archive_root, and staged_path.
#>
function Get-PssaPin {
    param([Parameter(Mandatory)] [string]$ManifestPath)

    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
        throw "PSScriptAnalyzer manifest is missing: $ManifestPath."
    }
    $pin = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    foreach ($field in @('version', 'url', 'sha256', 'bytes', 'archive_root', 'staged_path')) {
        $property = $pin.PSObject.Properties[$field]
        if ($null -eq $property -or $null -eq $property.Value) {
            throw "PSScriptAnalyzer manifest $ManifestPath is missing the required field '$field'."
        }
    }
    if ($pin.schema_version -ne 1) {
        throw "PSScriptAnalyzer manifest $ManifestPath has schema_version '$($pin.schema_version)'; expected 1."
    }
    if ([string]$pin.sha256 -notmatch '^[0-9a-f]{64}$') {
        throw "PSScriptAnalyzer manifest $ManifestPath carries an invalid sha256."
    }
    if ([long]$pin.bytes -le 0) {
        throw "PSScriptAnalyzer manifest $ManifestPath carries a non-positive byte count."
    }
    if ([string]$pin.staged_path -match '(^[\\/]|\.\.)') {
        throw "PSScriptAnalyzer manifest $ManifestPath carries an unsafe staged_path."
    }
    return $pin
}

<#
.SYNOPSIS
    Returns the cached, verified module directory, downloading and extracting on first use.

.PARAMETER ManifestPath
    Path to build/pssa-manifest.json.

.PARAMETER Downloads
    .work/cache/downloads.

.PARAMETER Vendor
    .work/cache/vendor.

.OUTPUT
    The absolute directory holding PSScriptAnalyzer.psd1.
#>
function Install-PssaModule {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Downloads,
        [Parameter(Mandatory)] [string]$Vendor
    )

    $pin = Get-PssaPin -ManifestPath $ManifestPath
    New-Item -ItemType Directory -Force -Path $Downloads, $Vendor | Out-Null

    $archive = Join-Path $Downloads "PSScriptAnalyzer.$($pin.version).nupkg"
    if (-not (Test-Path -LiteralPath $archive -PathType Leaf)) {
        Write-Host "downloading PSScriptAnalyzer $($pin.version)"
        # A package URL has no file name, so curl cannot derive one; -o names the cache entry.
        # --max-time is the supplementary in-tool limit; the runner owns the hard deadline.
        $curl = Invoke-TreeProcess -FilePath 'curl.exe' -ArgumentList @(
            '-L', '--fail', '--silent', '--show-error', '--max-time', '600', '-o', "$archive.part", $pin.url) `
            -WorkingDirectory $Downloads -DeadlineSeconds 660
        if ($curl.ExitCode -ne 0) {
            throw "download of PSScriptAnalyzer $($pin.version) failed with curl exit $($curl.ExitCode)."
        }
        Move-Item -LiteralPath "$archive.part" -Destination $archive
    }
    $archiveBytes = [long](Get-Item -LiteralPath $archive).Length
    if ($archiveBytes -ne [long]$pin.bytes) {
        throw "Pinned PSScriptAnalyzer package is $archiveBytes bytes; expected $([long]$pin.bytes)."
    }
    $archiveHash = Get-BuildSha256 $archive
    if ($archiveHash -ne [string]$pin.sha256) {
        throw "Pinned PSScriptAnalyzer package hash mismatch: expected $($pin.sha256), found $archiveHash."
    }

    $staged = Join-Path $Vendor ($pin.staged_path -replace '/', '\')
    $manifest = Join-Path $staged 'PSScriptAnalyzer.psd1'
    $stagedVersion = if (Test-Path -LiteralPath $manifest -PathType Leaf) {
        (Test-ModuleManifest -Path $manifest).Version.ToString()
    } else { $null }
    if ("$stagedVersion" -ne [string]$pin.version) {
        $extract = Join-Path $Vendor 'pssa/extract'
        if (Test-Path -LiteralPath $extract) { Remove-Item -LiteralPath $extract -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $extract | Out-Null
        # The gallery package is a zip with a .nupkg extension; Expand-Archive rejects it by
        # name, so the copy gets the extension the extractor accepts.
        $zip = Join-Path $extract 'pssa.zip'
        Copy-Item -LiteralPath $archive -Destination $zip
        Expand-Archive -LiteralPath $zip -DestinationPath $extract -Force
        Remove-Item -LiteralPath $zip -Force
        if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged -Recurse -Force }
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $staged) | Out-Null
        Move-Item -LiteralPath $extract -Destination $staged
        $stagedVersion = (Test-ModuleManifest -Path (Join-Path $staged 'PSScriptAnalyzer.psd1')).Version.ToString()
        if ("$stagedVersion" -ne [string]$pin.version) {
            throw "Staged PSScriptAnalyzer is version $stagedVersion; expected $($pin.version)."
        }
    }
    return $staged
}

<#
.SYNOPSIS
    Imports the pinned module from the given directory and returns it.

.PARAMETER ModulePath
    The directory returned by Install-PssaModule.

.OUTPUT
    The imported module object.
#>
function Import-PssaModule {
    param([Parameter(Mandatory)] [string]$ModulePath)

    # The vendor path alone: a machine-wide PSScriptAnalyzer must never stand in for the pin.
    $previous = $env:PSModulePath
    try {
        $env:PSModulePath = $ModulePath
        Remove-Module PSScriptAnalyzer -Force -ErrorAction SilentlyContinue
        Import-Module (Join-Path $ModulePath 'PSScriptAnalyzer.psd1') -Force -ErrorAction Stop
        return Get-Module PSScriptAnalyzer
    } finally {
        $env:PSModulePath = $previous
    }
}

<#
.SYNOPSIS
    Whether bytes start with a UTF-8 byte-order mark.

.PARAMETER Bytes
    File content.
#>
function Test-Utf8Mark {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [byte[]]$Bytes)

    return ($Bytes.Length -ge 3 -and $Bytes[0] -eq 0xEF -and $Bytes[1] -eq 0xBB -and $Bytes[2] -eq 0xBF)
}

<#
.SYNOPSIS
    The same bytes with no UTF-8 byte-order mark on the front.

.DESCRIPTION
    The repository's PowerShell carries no mark: the one encoding rule the whole tree follows is
    plain UTF-8, so a byte comparison across the formatter, the hook, and the git index needs no
    per-file inspection. An editor that adds one is a formatting change the gate strips, not a
    silent difference, which is why the check stays after the reason it used to have is gone.

.PARAMETER Bytes
    File content, with or without one.
#>
function Remove-Utf8Mark {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [byte[]]$Bytes)

    if (-not (Test-Utf8Mark -Bytes $Bytes)) { return , $Bytes }
    return , [byte[]]$Bytes[3..($Bytes.Length - 1)]
}

<#
.SYNOPSIS
    The layout Invoke-Formatter settles on for the given text.

.DESCRIPTION
    One pass is not a fixpoint: the whitespace rules rewrite a one-line block into a form the
    brace rules then re-space, so a file formatted once still fails the check that formatted it
    and a pre-commit rewrite could stage a layout Verify rejects. Reformat until the text stops
    changing. The cap is a defect signal, not a policy: rules that oscillate must be reported,
    never spun on.

.PARAMETER Text
    PowerShell source.

.PARAMETER Settings
    The shared settings file.

.OUTPUT
    The formatted text.
#>
function Get-FormattedText {
    param(
        [Parameter(Mandatory)] [AllowEmptyString()] [string]$Text,
        [Parameter(Mandatory)] [string]$Settings
    )

    $current = $Text
    for ($pass = 0; $pass -lt 8; $pass++) {
        $next = Invoke-Formatter -ScriptDefinition $current -Settings $Settings
        if ($next -ceq $current) { return $current }
        $current = $next
    }
    throw "The formatter did not settle after 8 passes; the rules in $Settings disagree about the layout."
}

<#
.SYNOPSIS
    One tracked PowerShell file and whether the formatter would change it.

.PARAMETER Path
    The file.

.PARAMETER Settings
    The shared settings file.

.OUTPUT
    { path; changed; formatted } where formatted is the rewritten text.
#>
function Get-PssaFormatResult {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [string]$Settings
    )

    # A byte-order mark is a formatting change like any other: the repository's PowerShell is
    # plain UTF-8, and a mark written by an editor that defaults to one is stripped here rather
    # than left to diverge from every other file.
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    $hasBom = Test-Utf8Mark -Bytes $bytes
    $offset = if ($hasBom) { 3 } else { 0 }
    $text = [System.Text.Encoding]::UTF8.GetString($bytes, $offset, $bytes.Length - $offset)
    $formatted = Get-FormattedText -Text $text -Settings $Settings
    return [pscustomobject]@{
        path      = $Path
        changed   = ($formatted -ne $text -or $hasBom)
        formatted = $formatted
    }
}

<#
.SYNOPSIS
    One path as the operator reads it: relative to the repository, forward slashes.

.PARAMETER Repo
    Repository root.

.PARAMETER Path
    An absolute path inside it.
#>
function Get-RepoRelativePath {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$Path
    )

    # The files this reports on are always inside the repository the caller named, and the
    # reported form uses forward slashes so a finding reads the same as a git path.
    $relative = [System.IO.Path]::GetRelativePath($Repo, [System.IO.Path]::GetFullPath($Path))
    return $relative -replace '\\', '/'
}

<#
.SYNOPSIS
    The repository's tracked PowerShell files under the given roots.

.PARAMETER Repo
    Repository root.

.OUTPUT
    Absolute paths.
#>
function Get-PowerShellSourceFile {
    param([Parameter(Mandatory)] [string]$Repo)

    $files = & git -C $Repo ls-files -- '*.ps1' '*.psm1' '*.psd1'
    if ($LASTEXITCODE -ne 0) {
        throw "git ls-files failed in $Repo with exit $LASTEXITCODE."
    }
    return , @($files | Where-Object { $_ } | ForEach-Object { Join-Path $Repo ($_ -replace '/', '\') })
}

<#
.SYNOPSIS
    Rewrites every unformatted tracked PowerShell file and reports what changed.

.PARAMETER Repo
    Repository root.

.PARAMETER Settings
    The shared settings file.

.OUTPUT
    The paths the formatter rewrote.
#>
function Format-PowerShellSource {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$Settings
    )

    $rewritten = [System.Collections.Generic.List[string]]::new()
    foreach ($path in (Get-PowerShellSourceFile -Repo $Repo)) {
        $result = Get-PssaFormatResult -Path $path -Settings $Settings
        if (-not $result.changed) { continue }
        [System.IO.File]::WriteAllText($path, $result.formatted, [System.Text.UTF8Encoding]::new($false))
        $rewritten.Add($path)
        Write-Host "  formatted $(Get-RepoRelativePath -Repo $Repo -Path $path)"
    }
    return , $rewritten.ToArray()
}

<#
.SYNOPSIS
    Fails naming every tracked PowerShell file the formatter would change.

.PARAMETER Repo
    Repository root.

.PARAMETER Settings
    The shared settings file.
#>
function Assert-PowerShellFormat {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$Settings
    )

    $unformatted = @(
        foreach ($path in (Get-PowerShellSourceFile -Repo $Repo)) {
            if ((Get-PssaFormatResult -Path $path -Settings $Settings).changed) {
                Get-RepoRelativePath -Repo $Repo -Path $path
            }
        }
    )
    if ($unformatted.Count -gt 0) {
        throw ("{0} tracked PowerShell file(s) are not formatted:`n  {1}`nRun the formatter: pwsh -File build/Format-PowerShell.ps1" -f
            $unformatted.Count, ($unformatted -join "`n  "))
    }
}

<#
.SYNOPSIS
    Lints every tracked PowerShell file under the given roots and fails on a warning or error.

.PARAMETER Repo
    Repository root.

.PARAMETER Settings
    The shared settings file.

.OUTPUT
    The findings that were reported, as diagnostic records.
#>
function Get-PowerShellLintFinding {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$Settings
    )

    $findings = [System.Collections.Generic.List[object]]::new()
    foreach ($path in (Get-PowerShellSourceFile -Repo $Repo)) {
        foreach ($finding in (Invoke-ScriptAnalyzer -Path $path -Settings $Settings -Severity Warning, Error)) {
            $findings.Add([pscustomobject]@{
                    path     = Get-RepoRelativePath -Repo $Repo -Path $path
                    line     = [int]$finding.Line
                    severity = [string]$finding.Severity
                    rule     = [string]$finding.RuleName
                    message  = [string]$finding.Message
                })
        }
    }
    return , $findings.ToArray()
}

<#
.SYNOPSIS
    Fails naming every PowerShell lint finding at warning or error severity.

.PARAMETER Repo
    Repository root.

.PARAMETER Settings
    The shared settings file.
#>
function Assert-PowerShellLint {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$Settings
    )

    $findings = Get-PowerShellLintFinding -Repo $Repo -Settings $Settings
    if ($findings.Count -gt 0) {
        $lines = $findings | ForEach-Object { '  {0}({1}): {2} {3}' -f $_.path, $_.line, $_.rule, $_.message }
        throw ("{0} PowerShell lint finding(s):`n{1}" -f $findings.Count, ($lines -join "`n"))
    }
}
