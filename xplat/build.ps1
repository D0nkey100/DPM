# Builds DPM for Linux and macOS (run on Windows, in PowerShell):   .\build.ps1
#   1. runs the console tests
#   2. publishes one self-contained program file per system into  publish\<system>\dpm
#   3. packs them, with their install scripts, into               dist\dpm-<system>.tar.gz
# Needs the .NET 10 SDK and, the first time, the internet to fetch the Avalonia UI packages from nuget.org.
# Nothing here can be RUN on Windows: the results are for Linux and macOS only.
param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$env:AVALONIA_TELEMETRY_OPTOUT = '1'      # no build statistics are sent to Avalonia (see Directory.Build.targets)
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'    # nor to Microsoft
$version = '1.0.0'

if (-not $SkipTests) {
    dotnet run --project "$here\tests\Dpm.Xplat.Tests.csproj" -c Release
    if ($LASTEXITCODE -ne 0) { throw 'The tests failed. Nothing was published.' }
}

foreach ($rid in 'linux-x64', 'linux-arm64', 'osx-arm64', 'osx-x64') {
    $out = "$here\publish\$rid"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    dotnet publish "$here\Dpm.Xplat.csproj" -c Release -r $rid --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
        -p:Version=$version -o $out
    if ($LASTEXITCODE -ne 0) { throw "Publishing $rid failed." }
}

dotnet run --project "$here\packaging\Pack\Pack.csproj" -c Release -- "$here" $version
if ($LASTEXITCODE -ne 0) { throw 'Packing failed.' }

''
'Published program files:'
Get-ChildItem "$here\publish" -Recurse -File | ForEach-Object { '  {0,8:N1} MB  {1}' -f ($_.Length / 1MB), $_.FullName }
'Archives to copy to the other computer:'
Get-ChildItem "$here\dist\*.tar.gz" | ForEach-Object { '  {0,8:N1} MB  {1}' -f ($_.Length / 1MB), $_.FullName }
