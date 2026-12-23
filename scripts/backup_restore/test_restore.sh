#!/usr/bin/env bash
set -euo pipefail

BACKUP_DIR="${1:?Usage: test_restore.sh <backup_dir> [compose_file]}"
COMPOSE_FILE="${2:-docker-compose.yml}"

if [ -f .env ]; then
  set -a
  source .env
  set +a
fi

PG_USER="${POSTGRES_USER:-paperrebuild_app}"
PG_DB="${POSTGRES_DB:-paperrebuild}"
VERIFY_DB="${PG_DB}_restore_verify"
DUMP_FILE="${BACKUP_DIR}/postgres_${PG_DB}.dump"

sha256sum -c "${DUMP_FILE}.sha256"

cleanup() {
  docker compose -f "${COMPOSE_FILE}" exec -T postgres psql -U "${PG_USER}" -d postgres -c "DROP DATABASE IF EXISTS ${VERIFY_DB};" >/dev/null 2>&1 || true
}
trap cleanup EXIT

docker compose -f "${COMPOSE_FILE}" exec -T postgres psql -U "${PG_USER}" -d postgres -c "DROP DATABASE IF EXISTS ${VERIFY_DB};"
docker compose -f "${COMPOSE_FILE}" exec -T postgres psql -U "${PG_USER}" -d postgres -c "CREATE DATABASE ${VERIFY_DB};"
docker compose -f "${COMPOSE_FILE}" exec -T postgres pg_restore -U "${PG_USER}" -d "${VERIFY_DB}" --no-owner --exit-on-error < "${DUMP_FILE}"

SRC=$(docker compose -f "${COMPOSE_FILE}" exec -T postgres psql -U "${PG_USER}" -d "${PG_DB}" -t -A -c "SELECT count(*) FROM projects;")
RST=$(docker compose -f "${COMPOSE_FILE}" exec -T postgres psql -U "${PG_USER}" -d "${VERIFY_DB}" -t -A -c "SELECT count(*) FROM projects;")
[ "${SRC}" = "${RST}" ]
echo "RESTORE VERIFIED: projects=${RST}"
