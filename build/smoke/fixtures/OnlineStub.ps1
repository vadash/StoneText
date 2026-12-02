<#
.SYNOPSIS
    Local OpenAI-compatible HTTP stub for the OnlineAnalysis smoke scenario.

.DESCRIPTION
    Started by the OnlineAnalysis parent flow as a bounded background job, serving only the
    staged app copy's requests on 127.0.0.1. It answers the Settings Test LLM probe, Stage 1
    chapter-block calls, and Stage 2 pair-batch calls with canned JSON, and returns malformed
    JSON for the second distinct Stage 1 block so the run proves the FailedBlocks Activity
    warning. Every request is appended to the log file the parent flow records. Nothing here
    reaches a live service; the scenario's evidence says so.
#>

param([Parameter(Mandatory)] [int]$Port, [Parameter(Mandatory)] [string]$LogPath)

$ErrorActionPreference = 'Stop'

function Write-StubReply {
    param($Context, [string]$Content)
    $envelope = @{
        id      = 'stub'
        object  = 'chat.completion'
        created = 1
        model   = 'stub-model'
        choices = @(@{
                index         = 0
                message       = @{ role = 'assistant'; content = $Content }
                finish_reason = 'stop'
            })
        usage   = @{ prompt_tokens = 100; completion_tokens = 50 }
    }
    $json = ConvertTo-Json $envelope -Depth 8 -Compress
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($json)
    $Context.Response.ContentType = 'application/json'
    $Context.Response.ContentLength64 = $bytes.Length
    $Context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
    $Context.Response.OutputStream.Close()
}

function Get-StageOneKeys {
    param([string]$UserContent)
    $linesMatch = [regex]::Match($UserContent, '(?s)<lines>(.*)</lines>')
    if (-not $linesMatch.Success) { return @() }
    $keys = @()
    foreach ($line in ($linesMatch.Groups[1].Value -split "`n")) {
        $keyMatch = [regex]::Match($line, '^\[([^\]]+)\]')
        if ($keyMatch.Success) { $keys += $keyMatch.Groups[1].Value }
    }
    return @($keys | Sort-Object -Unique)
}

$listener = New-Object System.Net.HttpListener
$listener.Prefixes.Add("http://127.0.0.1:$Port/")
$listener.Start()
try {
    $order = New-Object System.Collections.Generic.List[string]
    $requestIndex = 0
    while ($listener.IsListening) {
        $context = $null
        try {
            $task = $listener.GetContextAsync()
            # A bounded slice so Stop-Job never waits on a blocked accept.
            if (-not $task.Wait(500)) { continue }
            $context = $task.Result
        } catch {
            break
        }
        $requestIndex++
        $type = 'unknown'
        $detail = ''
        try {
            $reader = New-Object System.IO.StreamReader($context.Request.InputStream, [System.Text.Encoding]::UTF8)
            $body = $reader.ReadToEnd()
            $reader.Close()
            $request = $body | ConvertFrom-Json
            $userContent = ''
            foreach ($message in @($request.messages)) {
                if ([string]$message.role -eq 'user') { $userContent = [string]$message.content }
            }
            if ($userContent.Contains('Mara')) {
                # The Settings Test LLM probe's fixed block.
                $type = 'probe'
                Write-StubReply $context '{"speakers":[],"assignments":{}}'
            } elseif ($userContent.Contains('<pairs>')) {
                $type = 'stage2'
                $pairIds = @([regex]::Matches($userContent, '"pair_id"\s*:\s*"([^"]+)"') |
                    ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
                $results = @($pairIds | ForEach-Object {
                        @{ pair_id = $_; decision = 'no_match'; confidence = 'high' }
                    })
                $detail = 'pairs=' + $pairIds.Count
                Write-StubReply $context ((@{ results = $results } | ConvertTo-Json -Depth 5 -Compress))
            } else {
                $type = 'stage1'
                $keys = @(Get-StageOneKeys $userContent)
                $signature = ($keys -join '|')
                if (-not $order.Contains($signature)) { $order.Add($signature) }
                $detail = 'keys=' + $keys.Count
                if ($order.IndexOf($signature) -eq 1) {
                    # The one malformed block: unusable Stage 1 JSON on both attempts, so the
                    # runner retries once and then records it on the result's FailedBlocks.
                    $type = 'stage1-malformed'
                    Write-StubReply $context 'not json at all'
                } else {
                    $speakers = @(
                        @{ id = 'S1'; name = 'Ella'; aliases = @(); gender = 'female'; viewpoint = $false; proper = $true }
                        @{ id = 'S2'; name = 'Marcus'; aliases = @(); gender = 'male'; viewpoint = $false; proper = $true }
                    )
                    $assignments = [ordered]@{}
                    for ($index = 0; $index -lt $keys.Count; $index++) {
                        $assignments[$keys[$index]] = if ($index % 2 -eq 0) { 'S1' } else { 'S2' }
                    }
                    $reply = @{ speakers = $speakers; assignments = $assignments }
                    Write-StubReply $context (($reply | ConvertTo-Json -Depth 6 -Compress))
                }
            }
        } catch {
            $type = 'error'
            $detail = [string]$_.Exception.Message
        }
        $line = (@{ index = $requestIndex; type = $type; detail = $detail } | ConvertTo-Json -Compress)
        Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8
        if ($null -ne $context) {
            try { $context.Response.Close() } catch { }
        }
    }
} finally {
    $listener.Stop()
}
