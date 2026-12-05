$ErrorActionPreference = "Stop"
Set-Location -Path $PSScriptRoot
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$dir = Join-Path $PSScriptRoot "geoip"
New-Item -ItemType Directory -Force $dir | Out-Null
$target = Join-Path $dir "dbip-country-lite.mmdb"
$temp = Join-Path $dir "dbip-country-lite.mmdb.tmp"
$gz = Join-Path $dir "dbip-country-lite.mmdb.gz"

$now = Get-Date
$candidates = @($now, $now.AddMonths(-1))

foreach ($month in $candidates) {
    $url = "https://download.db-ip.com/free/dbip-country-lite-" + $month.ToString("yyyy-MM") + ".mmdb.gz"
    try {
        Write-Host "Downloading $url"
        Invoke-WebRequest -Uri $url -OutFile $gz -UseBasicParsing
        $input = [IO.File]::OpenRead($gz)
        try {
            $gzip = New-Object IO.Compression.GZipStream($input, [IO.Compression.CompressionMode]::Decompress)
            try {
                $output = [IO.File]::Create($temp)
                try { $gzip.CopyTo($output) } finally { $output.Dispose() }
            } finally { $gzip.Dispose() }
        } finally { $input.Dispose() }

        if (-not (Test-Path $temp) -or (Get-Item $temp).Length -lt 1MB) { throw "Downloaded file is too small" }
        Move-Item -Force $temp $target
        Remove-Item $gz -Force -ErrorAction SilentlyContinue
        Write-Host "GeoIP database ready: $target"
        exit 0
    }
    catch {
        Remove-Item $temp -Force -ErrorAction SilentlyContinue
        Remove-Item $gz -Force -ErrorAction SilentlyContinue
        $status = $null
        if ($_.Exception.Response) { $status = [int]$_.Exception.Response.StatusCode }
        if ($status -eq 404 -or "$($_.Exception.Message)" -match "404") { continue }
        throw
    }
}

throw "DB-IP has no country Lite database for $($now.ToString('yyyy-MM')) or $($now.AddMonths(-1).ToString('yyyy-MM'))"
