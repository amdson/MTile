# Publish the web build to amdson.github.io/mtile/.
#
#   .\scripts\publish-web.ps1            # AOT publish -> copy -> commit -> push
#   .\scripts\publish-web.ps1 -NoPush    # stop after the commit (inspect first)
#   .\scripts\publish-web.ps1 -SkipBuild # reuse the last publish output (copy/push only)
#
# AOT is mandatory for playability (2.7 fps interpreted vs ~40 fps AOT - see
# Plans/WEB_PVP.md), so this always publishes with RunAOTCompilation=true; expect
# the build step to take several minutes.
param(
    [switch]$NoPush,
    [switch]$SkipBuild,
    [string]$SiteRepo = "C:\Users\amdic\amdson.github.io"
)

$ErrorActionPreference = "Stop"
$gameRepo = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $gameRepo "MTile.Web\bin\publish-gh"
$target = Join-Path $SiteRepo "mtile"

if (-not (Test-Path (Join-Path $SiteRepo "_config.yml"))) {
    throw "Site repo not found at $SiteRepo"
}

if (-not $SkipBuild) {
    Write-Host "== dotnet publish (AOT - this takes a while) ==" -ForegroundColor Cyan
    dotnet publish (Join-Path $gameRepo "MTile.Web\MTile.Web.csproj") -c Release `
        -p:RunAOTCompilation=true -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "publish failed" }
}

$wwwroot = Join-Path $publishDir "wwwroot"
if (-not (Test-Path (Join-Path $wwwroot "_framework"))) {
    throw "No publish output at $wwwroot - run without -SkipBuild"
}

# Release configs: every file in configs/release/ replaces the same-named file in
# the publish output, so the site never ships whatever configs/*.json happens to
# hold locally (debug overlays, a test stage, an experimental bot). Runs on
# -SkipBuild too. The precompressed siblings go stale, but they are not copied.
$releaseCfg = Join-Path $gameRepo "configs\release"
if (-not (Test-Path (Join-Path $releaseCfg "game_config.json"))) {
    throw "Missing $releaseCfg\game_config.json - refusing to publish the dev config"
}
foreach ($f in Get-ChildItem -Path $releaseCfg -Filter *.json) {
    $dest = Join-Path $wwwroot (Join-Path "configs" $f.Name)
    if (-not (Test-Path $dest)) { throw "configs/release/$($f.Name) has no counterpart in the publish output" }
    Copy-Item $f.FullName $dest -Force
    Write-Host "release config: $($f.Name)"
}

# Mirror into the site repo. Skip .br/.gz (GitHub Pages never serves the
# precompressed variants; it gzips on the fly) and .md (the Pages build's
# jekyll-optional-front-matter plugin turns any markdown into a site page,
# polluting the site nav; the game never fetches markdown at runtime).
Write-Host "== copying to $target ==" -ForegroundColor Cyan
robocopy $wwwroot $target /MIR /XF *.br *.gz *.md | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code $LASTEXITCODE" }

$hash = (git -C $gameRepo rev-parse --short HEAD).Trim()
git -C $SiteRepo add mtile
git -C $SiteRepo diff --cached --quiet
if ($LASTEXITCODE -eq 0) {
    Write-Host "No changes to publish." -ForegroundColor Yellow
    exit 0
}
git -C $SiteRepo commit -m "mtile: update to $hash"
if ($LASTEXITCODE -ne 0) { throw "commit failed" }

if ($NoPush) {
    Write-Host "Committed (push skipped). cd $SiteRepo; git push when ready." -ForegroundColor Yellow
} else {
    git -C $SiteRepo push
    if ($LASTEXITCODE -ne 0) { throw "push failed" }
    Write-Host "Live (after Pages rebuild, ~1 min): https://amdson.github.io/mtile/" -ForegroundColor Green
}

