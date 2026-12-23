#!/usr/bin/env bash
set -euo pipefail

BACKUP_ROOT="${1:-backups}"
COMPOSE_FILE="${2:-docker-compose.yml}"
TS="$(date -u +%Y%m%d_%H%M%S)"
TARGET_DIR="${BACKUP_ROOT}/${TS}"
mkdir -p "${TARGET_DIR}/minio"

if [ -f .env ]; then
  set -a
  source .env
  set +a
fi

PG_USER="${POSTGRES_USER:-paperrebuild_app}"
PG_DB="${POSTGRES_DB:-paperrebuild}"
BUCKET="${MINIO_BUCKET:-paperrebuild-private}"

DUMP_FILE="${TARGET_DIR}/postgres_${PG_DB}.dump"
docker compose -f "${COMPOSE_FILE}" exec -T postgres pg_dump -U "${PG_USER}" -d "${PG_DB}" --format=custom --no-owner > "${DUMP_FILE}"
sha256sum "${DUMP_FILE}" > "${DUMP_FILE}.sha256"

if [ -n "${MINIO_ROOT_USER:-}" ] && [ -n "${MINIO_ROOT_PASSWORD:-}" ]; then
  docker compose -f "${COMPOSE_FILE}" run --rm --no-deps -v "$(pwd)/${TARGET_DIR}/minio:/backup_out" --entrypoint /bin/sh minio-init \
    -c "mc alias set local http://minio:9000 '${MINIO_ROOT_USER}' '${MINIO_ROOT_PASSWORD}' --quiet && mc mirror --quiet local/${BUCKET} /backup_out"
fi

echo "Backup complete: ${TARGET_DIR}"
