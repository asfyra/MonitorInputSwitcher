<#
Builds both release exes and writes the release notes. Used by .github/workflows/release.yml;
runs the same way on a developer PC (pwsh 7, .NET 10 SDK, full git history).

Version = <major>.<minor> from the csproj + number of commits on HEAD, so each commit on main
gets its own, always increasing version without a version bump commit.
#>
param(
    [string]$OutDir = "dist"
)

$ErrorActionPreference = "Stop"
$root = Resolve-Path "$PSScriptRoot/../.."
$project = Join-Path $root "MonitorInputSwitcher/MonitorInputSwitcher.csproj"

[xml]$csproj = Get-Content $project
$baseVersion = ($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1).Trim()
$major, $minor = $baseVersion.Split('.')[0..1]
$commitCount = (git -C $root rev-list --count HEAD).Trim()
$version = "$major.$minor.$commitCount"
$tag = "v$version"

if (Test-Path $OutDir) { Remove-Item $OutDir -Recurse -Force }
New-Item -ItemType Directory $OutDir | Out-Null
$work = Join-Path ([IO.Path]::GetTempPath()) "mis-build-$([guid]::NewGuid().ToString('N'))"

Write-Host "Building $tag"
dotnet publish $project -c Release -o "$work/fd" -p:Version=$version
if ($LASTEXITCODE -ne 0) { throw "Framework-dependent build failed" }
dotnet publish $project -c Release -o "$work/sc" -p:Version=$version --self-contained true `
    -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
if ($LASTEXITCODE -ne 0) { throw "Standalone build failed" }

Copy-Item "$work/fd/MonitorInputSwitcher.exe" "$OutDir/MonitorInputSwitcher.exe"
Copy-Item "$work/sc/MonitorInputSwitcher.exe" "$OutDir/MonitorInputSwitcher-standalone.exe"
Remove-Item $work -Recurse -Force

$hashes = Get-ChildItem $OutDir -Filter *.exe | Sort-Object Name | ForEach-Object {
    "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)"
}
# LF line endings: with CRLF, `sha256sum -c` on Linux/macOS reads "\r" as part of the file name.
[IO.File]::WriteAllText((Join-Path (Resolve-Path $OutDir) "SHA256SUMS.txt"), ($hashes -join "`n") + "`n", [Text.Encoding]::ASCII)

# Notes list every commit since the last release tag, newest first, with its full message.
$previousTag = git -C $root describe --tags --abbrev=0 --match "v*" HEAD 2>$null
$range = if ($LASTEXITCODE -eq 0 -and $previousTag) { "$previousTag..HEAD" } else { "HEAD" }
$separator = "@@END-OF-COMMIT@@"
$log = git -C $root log $range --no-merges --pretty=format:"%h%n%s%n%b$separator"
$changes = foreach ($entry in ($log -join "`n") -split [regex]::Escape($separator)) {
    $lines = $entry.Trim() -split "`n"
    if ($lines.Count -lt 2) { continue }
    $sha, $subject = $lines[0].Trim(), $lines[1].Trim()
    $body = ($lines | Select-Object -Skip 2 | Where-Object { $_ -notmatch '^\s*Co-Authored-By:' }) -join "`n"
    "### $subject ($sha)"
    if ($body.Trim()) { ""; $body.Trim() }
    ""
}

$sizeFd = [math]::Round((Get-Item "$OutDir/MonitorInputSwitcher.exe").Length / 1KB)
$sizeSc = [math]::Round((Get-Item "$OutDir/MonitorInputSwitcher-standalone.exe").Length / 1MB, 1)
$sinceText = if ($range -eq "HEAD") { "first release" } else { "since $previousTag" }

$notes = @"
## What's new ($sinceText)

$($changes -join "`n")
## Downloads

| File | Size | Use it when |
|---|---|---|
| ``MonitorInputSwitcher.exe`` | $sizeFd KB | The PC has the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Windows Update keeps .NET patched. |
| ``MonitorInputSwitcher-standalone.exe`` | $sizeSc MB | The PC has no .NET 10. Includes its own .NET; get a new release for .NET security fixes. |

Run the exe and answer **Yes** to install it for your user (no admin rights needed). To run it from a folder of your own, start it with ``--portable``.

## SHA-256 checksums

``````
$($hashes -join "`n")
``````
"@
$notes | Set-Content "$OutDir/release-notes.md" -Encoding utf8

if ($env:GITHUB_OUTPUT) {
    "version=$version" >> $env:GITHUB_OUTPUT
    "tag=$tag" >> $env:GITHUB_OUTPUT
}
Write-Host "Done: $tag in $OutDir"
