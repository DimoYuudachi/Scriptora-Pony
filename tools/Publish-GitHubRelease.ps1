param(
    [Parameter(Mandatory)] [string] $Tag,
    [Parameter(Mandatory)] [string] $Directory,
    [switch] $VerifyOnly
)

$ErrorActionPreference = 'Stop'
$repo = 'DimoYuudachi/Scriptora-Pony-Releases'

if ($Tag -cnotmatch '^v[0-9]+\.[0-9]+\.[0-9]+-alpha(\.[0-9]+)?$') { throw 'Expected an Alpha release tag.' }
$version = $Tag.Substring(1)
$full = "ScriptoraPony-$version-alpha-full.nupkg"
$expected = @('ScriptoraPony-alpha-Portable.zip', $full, 'releases.alpha.json', 'THIRD-PARTY-NOTICES.txt', 'SHA256SUMS.txt')
$files = @(Get-ChildItem -LiteralPath $Directory -Force)
if ($files.Count -ne $expected.Count -or ($files | Where-Object { $_.PSIsContainer -or $_.Name -cnotin $expected })) {
    throw 'Unexpected public release payload.'
}
$root = (Resolve-Path -LiteralPath $Directory).Path
$hashes = @{}
foreach ($line in (Get-Content -LiteralPath (Join-Path $root 'SHA256SUMS.txt'))) {
    if ($line -cnotmatch '^([0-9a-f]{64})  ([\w.-]+)$') { throw 'Invalid checksum entry.' }
    $hash, $name = $Matches[1], $Matches[2]
    if ($name -cnotin $expected -or $name -eq 'SHA256SUMS.txt' -or $hashes.ContainsKey($name)) {
        throw 'Unexpected checksum entry.'
    }
    if ($hash -ine (Get-FileHash -LiteralPath (Join-Path $root $name)).Hash) { throw "Checksum mismatch: $name" }
    $hashes.Add($name, $hash)
}
if ($hashes.Count -ne ($expected.Count - 1)) { throw 'A release asset is missing its checksum.' }
$feed = (Get-Content -LiteralPath (Join-Path $root 'releases.alpha.json') -Raw | ConvertFrom-Json).Assets
if ($feed.Count -ne 1 -or $feed[0].PackageId -cne 'ScriptoraPony' -or $feed[0].Type -cne 'Full' -or
    $feed[0].Version -cne $version -or $feed[0].FileName -cne $full -or $feed[0].SHA256 -ine $hashes[$full]) {
    throw 'Velopack feed does not match the tested package.'
}

if ($VerifyOnly) {
    Write-Host "Verified files, checksums and Alpha feed for $Tag."
    return
}
if (!$env:GH_TOKEN) { throw 'Configure RELEASES_REPO_TOKEN in the private source repository.' }

function Invoke-GitHub([string[]] $Arguments) {
    $result = & gh @Arguments
    if ($LASTEXITCODE -ne 0) { throw 'GitHub CLI operation failed.' }
    $result
}
$remote = Invoke-GitHub @('api', "repos/$repo") | ConvertFrom-Json
if ($remote.full_name -cne $repo -or $remote.visibility -ne 'public') { throw 'Unexpected distribution repository.' }
$releases = @(Invoke-GitHub @('api', '--paginate', "repos/$repo/releases", '--jq', '.[] | @json') |
    ForEach-Object { $_ | ConvertFrom-Json })
$existing = $releases | Where-Object tag_name -CEQ $Tag
if ($existing -and !$existing.draft) {
    throw 'This version is already public. Published assets are immutable.'
}
foreach ($release in ($releases | Where-Object { !$_.draft -and $_.tag_name -match '^v[0-9]+\.[0-9]+\.[0-9]+-alpha(\.[0-9]+)?$' })) {
    if ([semver]$release.tag_name.Substring(1) -gt [semver]$version) { throw 'A newer Alpha is already public.' }
}
$assetPaths = @($expected | ForEach-Object { Join-Path $root $_ })
if (!$existing) {
    $target = Invoke-GitHub @('api', "repos/$repo/commits/$($remote.default_branch)", '--jq', '.sha')
    $notes = 'Windows x64 Alpha. Extract ScriptoraPony-alpha-Portable.zip, then open Scriptora Pony.exe inside the Scriptora Pony folder. Verify SHA256SUMS.txt. Existing installed copies use the Alpha update channel.'
    Invoke-GitHub (@('release', 'create', $Tag, '--repo', $repo, '--target', $target,
        '--draft', '--prerelease', '--title', "Scriptora Pony $version", '--notes', $notes) + $assetPaths)
} else {
    if ($existing.assets | Where-Object { $_.name -cnotin $expected }) { throw 'The existing draft contains unexpected assets.' }
    Invoke-GitHub (@('release', 'upload', $Tag, '--repo', $repo, '--clobber') + $assetPaths)
}

$assets = @(Invoke-GitHub @('release', 'view', $Tag, '--repo', $repo, '--json', 'assets', '--jq', '.assets[].name'))
if ($assets.Count -ne $expected.Count -or (Compare-Object $expected $assets -CaseSensitive)) {
    throw 'Unexpected assets on the public draft. The release remains unpublished.'
}
Invoke-GitHub @('release', 'edit', $Tag, '--repo', $repo, '--draft=false', '--prerelease', '--latest=false')
