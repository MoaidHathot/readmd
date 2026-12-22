param(
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $Feed,
    [string] $CompareArchive
)

$ErrorActionPreference = 'Stop'
$version = & (Join-Path $PSScriptRoot 'release-version.ps1') -Tag "v$Version"

function Read-Contents([string] $Path) {
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        foreach ($entry in $zip.Entries | Sort-Object FullName) {
            # NuGet.org adds its repository signature and may rewrite the ZIP container.
            if ($entry.FullName -ceq '.signature.p7s') { continue }
            $stream = $entry.Open()
            try {
                $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))
                "$hash $($entry.FullName)"
            } finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }
}

$expected = @(Read-Contents (Join-Path $Feed "readmd.$version.nupkg"))
$remote = if ($CompareArchive) { $CompareArchive } else { [IO.Path]::GetTempFileName() }
try {
    if (!$CompareArchive) {
        $v = $version.ToLowerInvariant()
        $url = "https://api.nuget.org/v3-flatcontainer/readmd/$v/readmd.$v.nupkg"
        # NuGet validation can take tens of minutes after a successful 201 Created.
        $deadline = [DateTime]::UtcNow.AddMinutes(60)
        $interval = 15
        do {
            $status = 0
            try {
                $response = Invoke-WebRequest -Uri $url -TimeoutSec 60 -OutFile $remote -PassThru -SkipHttpErrorCheck
                $status = $response.StatusCode
            } catch [System.Net.Http.HttpRequestException], [System.OperationCanceledException] { Write-Warning 'NuGet.org request failed; retrying.' }
            if ($status -eq 200) { break }
            if ($status -notin 0,404,429 -and $status -lt 500) { throw "Unexpected NuGet response: $status" }
            Write-Host "Waiting for readmd $version to be indexed; checking again in $interval seconds."
            Start-Sleep -Seconds $interval
            $interval = [Math]::Min(60, $interval * 2)
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($status -ne 200) { throw "readmd $version was not indexed within the verification window." }
    }
    $actual = @(Read-Contents $remote)
    if (Compare-Object $expected $actual -CaseSensitive) { throw 'Public package contents differ from the tested archive.' }
    Write-Host "Verified all $($expected.Count) files in readmd $version."
} finally {
    if (!$CompareArchive) { Remove-Item -LiteralPath $remote -Force -ErrorAction SilentlyContinue }
}
