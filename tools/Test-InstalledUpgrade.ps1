param([Parameter(Mandatory)] [string] $PackageOutput)

$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'The installer smoke test runs on a disposable GitHub-hosted Windows runner.'
}
$root = (Resolve-Path -LiteralPath $PackageOutput).Path
$state = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'OjtAssistant'
if (Test-Path -LiteralPath $state) { throw 'The smoke-test runner already contains application data.' }

$testRoot = Join-Path $env:RUNNER_TEMP "scriptora-upgrade-$([guid]::NewGuid())"
$oldFiles = Join-Path $testRoot 'old-files'
$oldPackages = Join-Path $testRoot 'old-packages'
$install = Join-Path $testRoot 'installed'
New-Item -ItemType Directory -Path $oldFiles | Out-Null
Copy-Item -Path (Join-Path $root 'publish/*') -Destination $oldFiles -Recurse
$marker = 'old-installation-probe.txt'
'old app content' | Set-Content -LiteralPath (Join-Path $oldFiles $marker)
dotnet vpk pack --packId ScriptoraPony --packTitle 'Scriptora Pony' --packVersion 0.0.1-alpha --packDir $oldFiles --mainExe OjtAssistant.Desktop.exe --runtime win-x64 --channel alpha --delta None --outputDir $oldPackages
if ($LASTEXITCODE -ne 0) { throw 'Baseline packaging failed.' }

$setup = Join-Path $oldPackages 'ScriptoraPony-alpha-Setup.exe'
$setupArgs = '--silent --installto "{0}"' -f $install
$installer = Start-Process -FilePath $setup -ArgumentList $setupArgs -WindowStyle Hidden -Wait -PassThru
$installedApp = Join-Path $install 'current/OjtAssistant.Desktop.exe'
if ($installer.ExitCode -ne 0 -or !(Test-Path -LiteralPath $installedApp) -or
    !(Test-Path -LiteralPath (Join-Path $install "current/$marker"))) {
    throw 'Baseline installer did not install the test application.'
}

New-Item -ItemType Directory -Path (Join-Path $state 'Memory') | Out-Null
$probes = @('connection.bin', 'appearance.json', 'Memory/upgrade-probe.txt')
foreach ($probe in $probes) {
    "synthetic upgrade probe: $probe" | Set-Content -LiteralPath (Join-Path $state $probe)
}
$before = @($probes | ForEach-Object { (Get-FileHash -LiteralPath (Join-Path $state $_)).Hash })
$package = @(Get-ChildItem -LiteralPath (Join-Path $root 'release') -File -Filter '*-full.nupkg')
if ($package.Count -ne 1) { throw 'Expected exactly one full update package.' }
$updateArgs = '--silent apply --norestart --package "{0}"' -f $package[0].FullName
$update = Start-Process -FilePath (Join-Path $install 'Update.exe') -ArgumentList $updateArgs -WindowStyle Hidden -Wait -PassThru
$publishedApp = Join-Path $root 'publish/OjtAssistant.Desktop.exe'
if ($update.ExitCode -ne 0 -or !(Test-Path -LiteralPath $installedApp) -or
    (Test-Path -LiteralPath (Join-Path $install "current/$marker")) -or
    (Get-FileHash -LiteralPath $installedApp).Hash -ne (Get-FileHash -LiteralPath $publishedApp).Hash) {
    throw 'The full update did not replace the installed application with the candidate.'
}
$after = @($probes | ForEach-Object { (Get-FileHash -LiteralPath (Join-Path $state $_)).Hash })
if (Compare-Object $before $after -SyncWindow 0) { throw 'The update changed existing user data.' }
Write-Host 'Velopack installation and full update passed. All user-data probes retained their SHA-256.'
