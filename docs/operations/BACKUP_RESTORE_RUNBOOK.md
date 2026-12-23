# Backup & Restore Runbook

## 1. Automated Backup Procedure
- **PostgreSQL:** `pg_dump --format=custom --no-owner` captures full schema, migrations history, users, projects, versions, and audit logs.
- **Object Storage (MinIO / S3):** `mc mirror` copies the private bucket (`originals/`, `working/`, `fragments/`, `renders/`, `exports/`) with server-side encryption enabled in production.
- **Verification Manifest:** Every backup records `manifest.json` containing timestamp UTC, dump size bytes, dump `SHA-256` checksum, and mirrored object file count.

Run locally or in CI/cron:
```powershell
.\scripts\backup_restore\backup.ps1 -BackupRoot backups
```
(Linux/CI: `./scripts/backup_restore/backup.sh backups`)

## 2. Non-Destructive Restore Verification Procedure
Never test backups by overwriting the live database. Always restore into an isolated database (`paperrebuild_restore_verify`) and verify integrity:
```powershell
.\scripts\backup_restore\test_restore.ps1 -BackupDir backups\<timestamp>
```
The script verifies:
1. SHA-256 checksum matches `manifest.json`.
2. `pg_restore --exit-on-error` restores into `paperrebuild_restore_verify`.
3. Row counts across `projects`, `document_pages`, `uploads`, `fragments`, `reconstruction_versions`, and `exported_files` match live source counts.
4. Drops temporary `paperrebuild_restore_verify` automatically in `finally`.

## 3. Target Recovery Objectives
- **RPO:** <= 24 hours (daily automated snapshots; <= 5 min with managed Postgres PITR WAL archiving).
- **RTO:** <= 15 minutes for database + application re-deployment.
