param(
    [Parameter(Mandatory)] [string] $AssetsPath,
    [Parameter(Mandatory)] [string] $OutputPath
)

$ErrorActionPreference = 'Stop'
$assets = Get-Content -LiteralPath $AssetsPath -Raw | ConvertFrom-Json -AsHashtable
$folders = @($assets.packageFolders.Keys)
$packages = [ordered]@{}
foreach ($library in $assets.libraries.GetEnumerator()) {
    if ($library.Value.type -eq 'package') {
        $packages[$library.Key] = $library.Value.path
    }
}
foreach ($framework in $assets.project.frameworks.Values) {
    foreach ($runtime in $framework.downloadDependencies) {
        if ($runtime.name -notin @('Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64')) {
            continue
        }
        $version = ($runtime.version -split '[\[\], ]+' | Where-Object { $_ })[0]
        $key = "$($runtime.name)/$version"
        $packages[$key] = $key.ToLowerInvariant()
    }
}

$expressions = [Collections.Generic.HashSet[string]]::new()
$notice = [Collections.Generic.List[string]]::new()
$notice.Add("Scriptora Pony - Third-party notices" + [Environment]::NewLine)
foreach ($package in ($packages.Keys | Sort-Object)) {
    $path = $folders | ForEach-Object { Join-Path $_ $packages[$package] } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
    if (!$path) { throw "Missing restored package $package" }

    $manifest = Get-ChildItem -LiteralPath $path -File -Filter '*.nuspec' | Select-Object -First 1
    [xml]$xml = Get-Content -LiteralPath $manifest.FullName -Raw
    $metadata = $xml.SelectSingleNode("//*[local-name()='metadata']")
    $license = $metadata.SelectSingleNode("*[local-name()='license']")
    $url = $metadata.SelectSingleNode("*[local-name()='licenseUrl']")
    $copyright = $metadata.SelectSingleNode("*[local-name()='copyright']")
    $notice.Add("$package")
    if ($copyright) { $notice.Add($copyright.InnerText) }
    if ($license) {
        $notice.Add("License ($($license.type)): $($license.InnerText)")
        if ($license.type -eq 'expression') { [void]$expressions.Add($license.InnerText) }
    }
    if ($url) { $notice.Add("License reference: $($url.InnerText)") }

    $files = @(Get-ChildItem -LiteralPath $path -File | Where-Object {
        $_.Name -match '^(LICENSE|LICENCE|COPYING|NOTICE|THIRD[ -]?PARTY)' -and $_.Extension -notin @('.dll', '.exe')
    } | Select-Object -ExpandProperty FullName)
    if ($license -and $license.type -eq 'file') {
        $licensePath = Join-Path $path $license.InnerText
        if (!(Test-Path -LiteralPath $licensePath -PathType Leaf)) { throw "Missing declared license in $package" }
        $files += $licensePath
    }
    if (!$license -and !$url -and !$files) { throw "Missing license metadata for $package" }
    foreach ($file in ($files | Sort-Object -Unique)) {
        $notice.Add((Get-Content -LiteralPath $file -Raw))
    }
    $notice.Add('')
}

foreach ($expression in ($expressions | Sort-Object)) {
    if ($expression -notin @('MIT', 'Apache-2.0')) { continue }
    $notice.Add("Standard license text: $expression")
    $notice.Add((Get-Content -LiteralPath (Join-Path $PSScriptRoot "license-texts/$expression.txt") -Raw))
}

$assetDirectory = Join-Path $PSScriptRoot '../OjtAssistant.Desktop/Assets'
foreach ($assetLicense in @('Fonts/OFL.txt', 'Horse.LICENSE.txt')) {
    $notice.Add((Get-Content -LiteralPath (Join-Path $assetDirectory $assetLicense) -Raw))
}
$notice | Set-Content -LiteralPath $OutputPath -Encoding utf8
