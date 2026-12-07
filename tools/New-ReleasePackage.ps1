param(
    [string] $OutputDirectory = 'artifacts/release',
    [string] $Tag
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$manifest = Join-Path $root '.release-please-manifest.json'
$version = (Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json -AsHashtable)['.']
[xml]$brand = Get-Content -LiteralPath (Join-Path $root 'Brand.props') -Raw
$brandVersion = [string]$brand.Project.PropertyGroup.Version
if ($version -cne $brandVersion -or $version -cnotmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)-alpha(?:\.(0|[1-9][0-9]*))?$') {
    throw 'Release Please manifest and Brand.props must agree on an Alpha SemVer.'
}
if ($Tag -and $Tag -cne "v$version") { throw "Tag $Tag does not match $version" }

$output = [IO.Path]::GetFullPath($OutputDirectory, $root)
if (Test-Path -LiteralPath $output) { throw "Release output already exists: $output" }
$publish = Join-Path $output 'publish'
$build = Join-Path $output 'build'
$packages = Join-Path $output 'packages'
New-Item -ItemType Directory -Path $packages | Out-Null

Push-Location -LiteralPath $root
try {
    dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw 'Velopack tool restore failed.' }
    # A fresh build prevents publish from reusing assemblies with development PDB paths.
    dotnet publish OjtAssistant.Desktop -c Release -r win-x64 --self-contained true --artifacts-path $build -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false -p:NuGetAudit=true -p:NuGetAuditMode=all '-p:WarningsAsErrors=NU1900%3BNU1901%3BNU1902%3BNU1903%3BNU1904' -o $publish
    if ($LASTEXITCODE -ne 0) { throw 'Self-contained publish failed.' }

    $notices = Join-Path $publish 'THIRD-PARTY-NOTICES.txt'
    $assets = Join-Path $build 'obj/OjtAssistant.Desktop/project.assets.json'
    & "$PSScriptRoot/New-ThirdPartyNotices.ps1" -AssetsPath $assets -OutputPath $notices

    dotnet vpk pack --packId ScriptoraPony --packTitle $brand.Project.PropertyGroup.Product --packAuthors $brand.Project.PropertyGroup.Authors --packVersion $version --packDir $publish --mainExe OjtAssistant.Desktop.exe --runtime win-x64 --channel alpha --delta None --icon OjtAssistant.Desktop/Assets/AppIcon.ico --outputDir $packages
    if ($LASTEXITCODE -ne 0) { throw 'Velopack packaging failed.' }

    Copy-Item -LiteralPath $notices -Destination $packages
    $deliverables = @(Get-ChildItem -LiteralPath $packages -File | Where-Object {
        $_.Name -match '^(?:ScriptoraPony[\w.-]*(?:Portable\.zip|-full\.nupkg)|releases\.alpha\.json|THIRD-PARTY-NOTICES\.txt)$'
    } | Sort-Object Name)
    if ($deliverables.Count -ne 4) { throw "Unexpected release payload: $($deliverables.Name -join ', ')" }

    $release = Join-Path $output 'release'
    New-Item -ItemType Directory -Path $release | Out-Null
    foreach ($file in $deliverables) {
        $destination = Join-Path $release $file.Name
        if ($file.Name -eq 'ScriptoraPony-alpha-Portable.zip') {
            & "$PSScriptRoot/Wrap-PortableZip.ps1" -Source $file.FullName -Destination $destination
        } else {
            Copy-Item -LiteralPath $file.FullName -Destination $destination
        }
    }
    Get-ChildItem -LiteralPath $release -File | Sort-Object Name | ForEach-Object {
        "{0}  {1}" -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
    } | Set-Content -LiteralPath (Join-Path $release 'SHA256SUMS.txt') -Encoding ascii
    & "$PSScriptRoot/Publish-GitHubRelease.ps1" -Tag "v$version" -Directory $release -VerifyOnly
} finally {
    Pop-Location
}
