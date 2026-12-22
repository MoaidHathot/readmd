param([Parameter(Mandatory)] [string] $Feed)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../src/Readmd.Cli/Readmd.Cli.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$packages = @(Get-ChildItem -LiteralPath $Feed -File -Filter '*.nupkg')
if ($packages.Count -ne 1 -or $packages[0].Name -cne "readmd.$version.nupkg") { throw 'Expected exactly one versioned readmd tool.' }
$zip = [IO.Compression.ZipFile]::OpenRead($packages[0].FullName)
try {
    foreach ($name in 'DotnetToolSettings.xml','readmd.dll','Readmd.Terminal.dll','Masrah.dll','Masrah.Markdown.dll','Masrah.Imaging.Stb.dll','Masrah.Hosting.dll','Masrah.Media.dll') {
        if (!$zip.GetEntry("tools/net10.0/any/$name")) { throw "Tool is missing $name" }
    }
    foreach ($name in 'Masrah.Documents.dll','Masrah.Clipboard.dll') {
        if ($zip.GetEntry("tools/net10.0/any/$name")) { throw "Unexpected obsolete assembly: $name" }
    }
} finally { $zip.Dispose() }

$dir = [IO.Directory]::CreateTempSubdirectory('readmd-package-')
try {
    dotnet tool install readmd --version $version --source $Feed --tool-path $dir.FullName --no-http-cache
    if ($LASTEXITCODE) { throw 'Package installation failed' }
    $exe = Join-Path $dir.FullName $(if ($IsWindows) { 'readmd.exe' } else { 'readmd' })
    $label = & $exe --version
    if ($LASTEXITCODE -or $label -cne "readmd $version") { throw "Unexpected version: $label" }
    $file = Join-Path $dir.FullName 'check.md'
    Set-Content -LiteralPath $file -Value '# Packaged reader'
    $result = & $exe --masrah --offline --print --color never $file
    if ($LASTEXITCODE -or ($result -join "`n") -notmatch 'Packaged reader') { throw 'Installed reader failed' }
    Write-Host "Validated $label with Masrah."
} finally { $dir.Delete($true) }
