param(
    [Parameter(Mandatory = $true)][string]$BackupDir,
    [string]$ComposeFile = "docker-compose.yml"
)

$ErrorActionPreference = "Stop"
$manifestPath = Join-Path $BackupDir "manifest.json"
if (-not (Test-Path $manifestPath)) {
    throw "Backup manifest not found: $manifestPath"
}

$manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
$dumpPath = Join-Path $BackupDir $manifest.dumpFile
$actualHash = (Get-FileHash -Path $dumpPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actualHash -ne $manifest.dumpSha256) {
    throw "Checksum mismatch on $dumpPath (expected $($manifest.dumpSha256), got $actualHash)"
}

$envMap = @{}
if (Test-Path ".env") {
    Get-Content ".env" | Where-Object { $_ -and -not $_.StartsWith("#") } | ForEach-Object {
        $parts = $_ -split "=", 2
        if ($parts.Length -eq 2) { $envMap[$parts[0].Trim()] = $parts[1].Trim() }
    }
}
$pgUser = if ($envMap.ContainsKey("POSTGRES_USER")) { $envMap["POSTGRES_USER"] } else { "paperrebuild_app" }
$srcDb = $manifest.database
$verifyDb = "${srcDb}_restore_verify"
$sw = [System.Diagnostics.Stopwatch]::StartNew()

try {
    Write-Host "[1/4] Creating isolated verification DB '$verifyDb'..."
    docker compose -f $ComposeFile exec -T postgres psql -U $pgUser -d postgres -c "DROP DATABASE IF EXISTS $verifyDb;" | Out-Null
    docker compose -f $ComposeFile exec -T postgres psql -U $pgUser -d postgres -c "CREATE DATABASE $verifyDb;" | Out-Null

    Write-Host "[2/4] Restoring pg_dump archive into '$verifyDb'..."
    docker compose -f $ComposeFile cp $dumpPath postgres:/tmp/paperrebuild_restore.dump
    docker compose -f $ComposeFile exec -T postgres pg_restore -U $pgUser -d $verifyDb --no-owner --exit-on-error /tmp/paperrebuild_restore.dump
    if ($LASTEXITCODE -ne 0) { throw "pg_restore failed with exit code $LASTEXITCODE" }

    Write-Host "[3/4] Comparing core table counts between '$srcDb' and '$verifyDb'..."
    $countQuery = "SELECT (SELECT count(*) FROM projects) AS projects, (SELECT count(*) FROM document_pages) AS pages, (SELECT count(*) FROM uploads) AS uploads, (SELECT count(*) FROM fragments) AS fragments, (SELECT count(*) FROM reconstruction_versions) AS versions, (SELECT count(*) FROM exported_files) AS exports;"
    $srcCounts = (docker compose -f $ComposeFile exec -T postgres psql -U $pgUser -d $srcDb -t -A -c $countQuery).Trim()
    $rstCounts = (docker compose -f $ComposeFile exec -T postgres psql -U $pgUser -d $verifyDb -t -A -c $countQuery).Trim()

    if ($srcCounts -ne $rstCounts) {
        throw "Restore verification mismatch! Source=[$srcCounts] vs Restored=[$rstCounts]"
    }

    $sw.Stop()
    Write-Host "[4/4] RESTORE VERIFICATION PASSED in $([Math]::Round($sw.Elapsed.TotalSeconds, 2))s | Checksum=OK | RowCounts=[$rstCounts] | MinIOObjects=$($manifest.objectFilesCount)"
}
finally {
    Write-Host "Cleaning up temporary verification database '$verifyDb'..."
    docker compose -f $ComposeFile exec -T postgres rm -f /tmp/paperrebuild_restore.dump | Out-Null
    docker compose -f $ComposeFile exec -T postgres psql -U $pgUser -d postgres -c "DROP DATABASE IF EXISTS $verifyDb;" | Out-Null
}
