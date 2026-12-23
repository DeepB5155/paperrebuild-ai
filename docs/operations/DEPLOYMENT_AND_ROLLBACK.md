# Deployment, Configuration & Rollback Runbook

## 1. Environments & Configuration Separation
- **Local Development:** `docker-compose.yml` + `.env` (from `.env.example`), frontend Vite dev server (`5177`), OpenAPI/Swagger enabled under `ASPNETCORE_ENVIRONMENT=Development`.
- **Production:** `docker-compose.prod.yml` + `backend/PaperRebuild.Api/appsettings.Production.json` + `.env.production.example` populated from the deployment secret manager (Vault, AWS Secrets Manager, Azure Key Vault). Never commit real `.env` or secret files.

## 2. Production Topology & Managed Services
- **TLS Edge (`proxy`):** Nginx 1.27 terminates HTTPS (TLSv1.2/1.3), redirects HTTP -> HTTPS, restricts public `/metrics`, enforces `client_max_body_size 55m`, and forwards `X-Forwarded-*` headers.
- **Frontend SPA (`frontend`):** Immutable multi-stage static Nginx build (`frontend/Dockerfile.prod`), strict CSP/X-Frame-Options/Referrer-Policy headers, gzip assets.
- **.NET 10 API (`backend`):** Non-root (`$APP_UID`), `read_only` rootfs, `cap_drop: ALL`, `appsettings.Production.json` (Swagger off, HSTS on, IP/user rate limits on `auth` & `api`).
- **Python AI API (`ai-service`) & Worker (`ai-worker`):** Non-root (`appuser` UID 10001), `read_only` rootfs with size-bounded `/tmp`, `cap_drop: ALL`, CPU/memory resource caps (`2.0` vCPU, `2 GiB`), body size limit `32 MiB` (`413`), and max `500` fragments/job (`400`).
- **Stateful Backends:** Managed PostgreSQL 17 (TLS `SslMode=Require`), Managed Redis 7 (TLS `rediss://`), and Private S3-compatible object storage (`public` bucket ACL disabled; access exclusively via authorized API downloads or short-lived signed URLs).

## 3. Secrets Handling
Inject `POSTGRES_CONNECTION_STRING`, `REDIS_URL`, `STORAGE_ACCESS_KEY`, `STORAGE_SECRET_KEY`, and `JWT_SIGNING_KEY` (>= 64 chars) strictly via the orchestrator secret store at deploy time. Never log request bodies, image contents, OCR text, or tokens.

## 4. Database Migrations & Zero-Downtime Rollout
1. Generate idempotent SQL or EF Core bundle in CI: `dotnet ef migrations script --idempotent`.
2. Take pre-deploy backup (`scripts/backup_restore/backup.ps1` or `.sh`).
3. Apply additive backward-compatible migrations before rolling out container tag `vX.Y.Z`.
4. Verify `/health/live`, `/health/ready`, and `/metrics`.

## 5. Rollback Procedure
1. **Application Rollback (< 3 min):** Re-deploy previous known-good release tag:
   `RELEASE_TAG=vX.Y.(Z-1) docker compose -f docker-compose.prod.yml up -d --no-build`
2. **Database Rollback (if migration broke backward compatibility):**
   Stop write traffic (`proxy` / `backend` scale 0), restore pre-deploy PostgreSQL dump via `pg_restore`, then re-start previous release tag.

## 6. Known Launch Risks & Mitigations
- **OCR / Heavy Batch Memory Spikes:** `ai-worker` bounded to `worker_max_concurrency = 4` and `2 GiB` container memory; oversized batches return `400 RESOURCE_LIMIT_EXCEEDED` cleanly.
- **Large Straight-Cut Sets (100+ fragments):** Classical geometric/texture matching drops to `0.12–0.26 P@K` on uniform grids (see Phase 14 benchmark); mitigated via Manual Editor overrides, version compare/restore, and job cancellation/retry controls.
- **Single-Region Managed Storage Latency:** Bounded `128 MB` thread-safe LRU object cache reduces repeated MinIO/S3 fetches for matching, rendering, and export workflows.
