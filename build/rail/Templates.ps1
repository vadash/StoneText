function Expand-WorkerRuntimeTemplate {
    param(
        [AllowNull()] [string]$Value,
        [hashtable]$Context,
        [hashtable]$Pins
    )

    if ($null -eq $Value) { return $null }
    $result = $Value
    while ($true) {
        $match = [regex]::Match($result, '\{\{Pin:(?<name>[^}]+)\}\}')
        if (-not $match.Success) { break }
        $name = $match.Groups['name'].Value
        if (-not $Pins.ContainsKey($name)) { throw "worker runtime rail: unknown pin '$name'." }
        $result = $result.Substring(0, $match.Index) + [string]$Pins[$name].sha256 +
        $result.Substring($match.Index + $match.Length)
    }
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
        [hashtable]$Context,
        [hashtable]$Pins
    )

    return @(foreach ($value in @($Values)) {
            Expand-WorkerRuntimeTemplate -Value ([string]$value) -Context $Context -Pins $Pins
        })
}
