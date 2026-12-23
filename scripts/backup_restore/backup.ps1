param(
    [string]$BackupRoot = "backups",
    [string]$ComposeFile = "docker-compose.yml"
)

$ErrorActionPreference = "Stop"
$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$targetDir = Join-Path $BackupRoot $timestamp
New-Item -ItemType Directory -Force -Path $targetDir | Out-Null

# Load .env cleanly without printing secret values
$envMap = @{}
if (Test-Path ".env") {
    Get-Content ".env" | Where-Object { $_ -and -not $_.StartsWith("#") } | ForEach-Object {
        $parts = $_ -split "=", 2
        if ($parts.Length -eq 2) { $envMap[$parts[0].Trim()] = $parts[1].Trim() }
    }
}

$pgUser = if ($envMap.ContainsKey("POSTGRES_USER")) { $envMap["POSTGRES_USER"] } else { "paperrebuild_app" }
$pgDb = if ($envMap.ContainsKey("POSTGRES_DB")) { $envMap["POSTGRES_DB"] } else { "paperrebuild" }
$minioUser = $envMap["MINIO_ROOT_USER"]
$minioPass = $envMap["MINIO_ROOT_PASSWORD"]
$minioBucket = if ($envMap.ContainsKey("MINIO_BUCKET")) { $envMap["MINIO_BUCKET"] } else { "paperrebuild-private" }

$pgDumpPath = Join-Path $targetDir "postgres_$pgDb.dump"
Write-Host "[1/3] Creating PostgreSQL custom dump -> $pgDumpPath"
docker compose -f $ComposeFile exec -T postgres pg_dump -U $pgUser -d $pgDb --format=custom --no-owner -f /tmp/paperrebuild_backup.dump
if ($LASTEXITCODE -ne 0) { throw "pg_dump failed with exit code $LASTEXITCODE" }
docker compose -f $ComposeFile cp postgres:/tmp/paperrebuild_backup.dump $pgDumpPath
docker compose -f $ComposeFile exec -T postgres rm -f /tmp/paperrebuild_backup.dump | Out-Null

$minioDir = Join-Path $targetDir "minio_$minioBucket"
New-Item -ItemType Directory -Force -Path $minioDir | Out-Null
Write-Host "[2/3] Mirroring MinIO private bucket '$minioBucket' -> $minioDir"
if ($minioUser -and $minioPass) {
    $absMinioDir = (Resolve-Path $minioDir).Path
    docker compose -f $ComposeFile run --rm --no-deps -v "${absMinioDir}:/backup_out" --entrypoint /bin/sh minio-init -c "mc alias set local http://minio:9000 '$minioUser' '$minioPass' --quiet && mc mirror --quiet local/$minioBucket /backup_out"
}

Write-Host "[3/3] Recording SHA-256 backup manifest..."
$dumpHash = (Get-FileHash -Path $pgDumpPath -Algorithm SHA256).Hash.ToLowerInvariant()
$dumpSize = (Get-Item $pgDumpPath).Length
$absMinioPath = (Resolve-Path $minioDir).Path
$longPath = if ($absMinioPath.StartsWith("\\?\")) { $absMinioPath } else { "\\?\$absMinioPath" }
$objectCount = ([System.IO.Directory]::GetFiles($longPath, "*", [System.IO.SearchOption]::AllDirectories)).Length

$manifest = [ordered]@{
    timestampUtc = (Get-Date).ToUniversalTime().ToString("o")
    database = $pgDb
    dumpFile = "postgres_$pgDb.dump"
    dumpSizeBytes = $dumpSize
    dumpSha256 = $dumpHash
    bucket = $minioBucket
    objectFilesCount = $objectCount
}
$manifestPath = Join-Path $targetDir "manifest.json"
$manifest | ConvertTo-Json -Depth 4 | Set-Content -Path $manifestPath -Encoding UTF8

Write-Host "Backup complete: $targetDir (dumpSize=${dumpSize}B, objects=$objectCount)"
