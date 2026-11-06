function Expand-WorkerRuntimeTemplate {
    param(
        [AllowNull()] [string]$Value,
        [hashtable]$Context
    )

    if ($null -eq $Value) { return $null }
    $result = $Value
    while ($true) {
        $match = [regex]::Match($result, '\{\{(?<key>[A-Za-z][A-Za-z0-9]*)\}\}')
        if (-not $match.Success) { break }
        $key = $match.Groups['key'].Value
        if (-not $Context.ContainsKey($key)) { throw "worker runtime rail: unknown context key '$key'." }
        $result = $result.Substring(0, $match.Index) + [string]$Context[$key] +
        $result.Substring($match.Index + $match.Length)
    }
    if ($result.Contains('{{')) { throw "worker runtime rail: unexpanded placeholder in '$Value'." }
    return $result
}

function Expand-WorkerRuntimeList {
    param(
        [object[]]$Values,
        [hashtable]$Context
    )

    return @(foreach ($value in @($Values)) {
            Expand-WorkerRuntimeTemplate -Value ([string]$value) -Context $Context
        })
}
