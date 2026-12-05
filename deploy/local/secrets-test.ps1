$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
. (Join-Path $PSScriptRoot "env.ps1")

$envValues = Initialize-LocalEnv
$compose = Join-Path $PSScriptRoot "docker-compose.yml"
$dir = Join-Path $env:TEMP ("reapdeep-secrets-" + [Guid]::NewGuid().ToString("N"))
$secret = Join-Path $dir "pg"
$script:failed = 0

function Check($desc, $cond) {
    if ($cond) { Write-Host "  OK   $desc" -ForegroundColor Green } else { Write-Host "  FAIL $desc" -ForegroundColor Red; $script:failed++ }
}

function Invoke-Compose([string[]]$arguments) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        $lines = @(& docker compose -f $compose @arguments 2>&1 | ForEach-Object { "$_" })
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }
    [pscustomobject]@{ Code = $code; Text = ($lines -join "`n") }
}

try {
    New-Item -ItemType Directory -Force $dir | Out-Null
    $postgres = "Host=postgres;Database=reapdeep;Username=reapdeep;Password=$($envValues.POSTGRES_PASSWORD)"
    [IO.File]::WriteAllText($secret, $postgres + "`n", (New-Object Text.UTF8Encoding $false))

    Write-Host "`n1) Migrations with a file secret"
    $fileRun = Invoke-Compose @("run", "--rm", "--no-deps", "--volume", "${dir}:/run/secrets:ro",
        "-e", "ConnectionStrings__Postgres=", "-e", "ConnectionStrings__Postgres_FILE=/run/secrets/pg", "migrate")
    Check "migrations run with ConnectionStrings__Postgres_FILE" ($fileRun.Code -eq 0 -and $fileRun.Text -match "Migrations are up to date")

    Write-Host "`n2) A value and its file are refused"
    $bothRun = Invoke-Compose @("run", "--rm", "--no-deps", "--volume", "${dir}:/run/secrets:ro",
        "-e", "ConnectionStrings__Postgres=$postgres", "-e", "ConnectionStrings__Postgres_FILE=/run/secrets/pg", "migrate")
    Check "both the value and the file stop startup" ($bothRun.Code -ne 0 -and $bothRun.Text -match "are both set")

    Write-Host "`n3) A missing file is refused without revealing the value"
    $missingRun = Invoke-Compose @("run", "--rm", "--no-deps", "--volume", "${dir}:/run/secrets:ro",
        "-e", "ConnectionStrings__Postgres=", "-e", "ConnectionStrings__Postgres_FILE=/run/secrets/missing", "migrate")
    Check "a missing file stops startup" ($missingRun.Code -ne 0 -and $missingRun.Text -match "cannot read")
    Check "the error does not contain the password" ($missingRun.Text -notmatch [regex]::Escape($envValues.POSTGRES_PASSWORD))
}
finally {
    Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue
}

if ($script:failed -eq 0) { Write-Host "`nPASSED: all secret file checks" -ForegroundColor Green }
else { Write-Host "`nFAILED: $script:failed checks failed" -ForegroundColor Red; exit 1 }
