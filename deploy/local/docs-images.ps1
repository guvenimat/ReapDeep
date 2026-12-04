param(
    [string]$Only,
    [string]$OutDir
)

$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")

$envValues = Initialize-LocalEnv
$repo = (Resolve-Path (Join-Path (Join-Path $PSScriptRoot "..") "..")).Path
$chrome = if ($env:RD_CHROME) { $env:RD_CHROME } elseif ($env:OS -eq 'Windows_NT') { "$env:ProgramFiles\Google\Chrome\Application\chrome.exe" } else { "/usr/bin/google-chrome" }
if (-not (Get-Command node -ErrorAction SilentlyContinue)) { throw "Node.js 22 or newer is required" }
if (-not (Test-Path $chrome)) { throw "Chrome not found at $chrome (set RD_CHROME)" }
if (-not (Get-Command ffmpeg -ErrorAction SilentlyContinue) -and -not $env:RD_FFMPEG) { throw "ffmpeg is required for the tour GIF (or set RD_FFMPEG)" }

$env:RD_EMAIL = $envValues.ADMIN_EMAIL
$env:RD_PASSWORD = $envValues.ADMIN_PASSWORD
$env:RD_IMAGES = if ($OutDir) { $OutDir } else { Join-Path (Join-Path $repo "docs") "images" }
$env:RD_CHROME = $chrome
$env:RD_ONLY = $Only
try {
    & node (Join-Path (Join-Path $PSScriptRoot "screenshots") "shots.mjs")
    $code = $LASTEXITCODE
}
finally {
    Remove-Item Env:RD_PASSWORD -ErrorAction SilentlyContinue
}

if ($code -eq 0) { Write-Host "`nPASSED: images written to $env:RD_IMAGES; open each one before committing" -ForegroundColor Green }
else { Write-Host "`nFAILED: docs images" -ForegroundColor Red; exit $code }
