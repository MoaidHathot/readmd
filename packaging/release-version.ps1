param([Parameter(Mandatory)] [string] $Tag)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../src/Readmd.Cli/Readmd.Cli.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($Tag -cnotmatch '\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z') {
    throw 'Use a version tag such as v0.10.0-preview.2 or v0.10.0.'
}
if ($Tag -cne "v$version") { throw "Tag must match v$version from Readmd.Cli.csproj." }
$version
