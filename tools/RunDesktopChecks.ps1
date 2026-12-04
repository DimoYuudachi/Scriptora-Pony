param([ValidateSet("Debug", "Release")] [string] $Configuration = "Debug")

$ErrorActionPreference = 'Stop'
$taskOutput = [IO.Path]::GetFullPath((Join-Path $env:TEMP 'OjtAssistant.DesktopChecks'))
if ($taskOutput -ne [IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) 'OjtAssistant.DesktopChecks'))) {
    throw 'Unexpected desktop-check output path.'
}
try {
    dotnet build "$PSScriptRoot/../OjtAssistant.Desktop/OjtAssistant.Desktop.csproj" -c $Configuration --no-restore -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Desktop application did not compile.' }
    dotnet build "$PSScriptRoot/DesktopChecks/DesktopChecks.csproj" -c $Configuration -v quiet -p:NuGetAudit=false -p:BuildProjectReferences=false --ignore-failed-sources
    if ($LASTEXITCODE -ne 0) { throw 'Desktop checks did not compile.' }
    & (Join-Path $taskOutput 'bin/DesktopChecks.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Desktop checks failed.' }
}
finally {
    if (Test-Path -LiteralPath $taskOutput) { Remove-Item -LiteralPath $taskOutput -Recurse -Force }
}
