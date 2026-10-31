function Add-WorkerManifestPin {
    param(
        $ManifestPins,
        [string]$Path,
        [string]$File,
        [string]$What
    )

    $item = Get-Item -LiteralPath $File
    $ManifestPins.Add([ordered]@{
            path   = $Path
            bytes  = $item.Length
            sha256 = Get-BuildSha256 $File
            what   = $What
        })
}

function Add-WorkerRuntimeManifestPins {
    param(
        [Parameter(Mandatory)] [hashtable]$Spec,
        [Parameter(Mandatory)] $Runtime,
        [Parameter(Mandatory)] $Manifest,
        [AllowNull()] $PatchEntry,
        [Parameter(Mandatory)] $ManifestPins,
        [Parameter(Mandatory)] [hashtable]$Pins
    )

    $runtimeRoot = "runtime/$($Spec.Name)"
    $labels = $Spec.Manifest.Labels

    $section = [ordered]@{}
    foreach ($key in $Spec.Manifest.StaticFields.Keys) {
        $section[$key] = Expand-WorkerRuntimeTemplate -Value ([string]$Spec.Manifest.StaticFields[$key]) `
            -Context @{} -Pins $Pins
    }
    $section['pth'] = @($Runtime.PthLines)
    $section['pythonExePath'] = "$runtimeRoot/python.exe"
    $section['pythonExeSha256'] = Get-BuildSha256 (Join-Path $Runtime.RuntimeDir 'python.exe')
    $section['pythonExeBytes'] = (Get-Item -LiteralPath (Join-Path $Runtime.RuntimeDir 'python.exe')).Length
    $section['pthPath'] = "$runtimeRoot/python312._pth"
    $Manifest[$Spec.Manifest.SectionName] = $section

    Add-WorkerManifestPin -ManifestPins $ManifestPins -Path "$runtimeRoot/python.exe" `
        -File (Join-Path $Runtime.RuntimeDir 'python.exe') -What $labels.PythonExe
    Add-WorkerManifestPin -ManifestPins $ManifestPins -Path "$runtimeRoot/python312._pth" `
        -File (Join-Path $Runtime.RuntimeDir 'python312._pth') -What $labels.Pth
    foreach ($dll in @($Runtime.NativeDlls)) {
        Add-WorkerManifestPin -ManifestPins $ManifestPins -Path "$runtimeRoot/$dll" `
            -File (Join-Path $Runtime.RuntimeDir $dll) -What ($labels.NativeDll -f $dll)
    }

    # One map entry per dist-info directory name: two versions of one distribution coexist
    # (e.g. setuptools), and a distribution-name key would drop all but the last version.
    $packages = [ordered]@{}
    foreach ($distInfo in @($Runtime.DistInfos)) {
        if (@($labels.RecordSkip) -contains $distInfo.Name) { continue }
        $record = Join-Path $distInfo.FullName 'RECORD'
        if (-not (Test-Path -LiteralPath $record)) { throw ($labels.MissingRecordError -f $distInfo.Name) }
        $parts = ($distInfo.Name -replace '\.dist-info$', '') -split '-'
        $distribution = $parts[0..($parts.Count - 2)] -join '-'
        $version = $parts[-1]
        $packages[$distInfo.Name] = [ordered]@{
            distribution = $distribution
            version      = $version
            path         = "$runtimeRoot/packages/$($distInfo.Name)"
            recordSha256 = Get-BuildSha256 $record
            recordBytes  = (Get-Item -LiteralPath $record).Length
        }
        Add-WorkerManifestPin -ManifestPins $ManifestPins -Path "$runtimeRoot/packages/$($distInfo.Name)/RECORD" `
            -File $record -What ($labels.PackageRecord -f $distribution, $version)
    }
    $Manifest[$Spec.Manifest.PackagesKey] = $packages

    if ($PatchEntry) {
        foreach ($target in @($Runtime.PatchTargets)) {
            $source = Join-Path $Runtime.VendorDir $target
            if (-not (Test-Path -LiteralPath $source)) { throw ($labels.MissingTargetError -f $target) }
            $PatchEntry['targets'] += [ordered]@{
                path   = "$runtimeRoot/packages/$($target -replace '\\', '/')"
                sha256 = Get-BuildSha256 $source
                bytes  = (Get-Item -LiteralPath $source).Length
            }
            Add-WorkerManifestPin -ManifestPins $ManifestPins -Path "$runtimeRoot/packages/$target" `
                -File $source -What ($labels.PatchedFile -f $target)
        }
    }
}
