# Production Release Checklist (Phase 15)

- [ ] **Configuration & Secrets:** `.env.production` / Vault secrets verified (`JWT_SIGNING_KEY` >= 64 chars, `POSTGRES_PASSWORD`, `STORAGE_*` keys); `ASPNETCORE_ENVIRONMENT=Production`; Swagger disabled in production.
- [ ] **CI/CD & Artifacts:** GitHub Actions `.github/workflows/ci-cd.yml` green (`pytest`, `dotnet test`, `vitest + vite build`, Docker image builds, EF idempotent migration script, secret scan clean).
- [ ] **Database & Migrations:** Idempotent EF migrations reviewed and applied; no destructive schema drop on live user data.
- [ ] **Backup & Restore Verified:** Pre-release backup captured and isolated `test_restore.ps1` passed with matching row counts & SHA-256.
- [ ] **Security Hardening:** HTTPS/TLSv1.2+ active, HSTS + `X-Content-Type-Options` + `X-Frame-Options` + `CSP` verified, `/metrics` blocked on public proxy, rate limits (`429`) and ownership (`403`) verified, workers isolated (`read_only`, non-root, memory/CPU caps).
- [ ] **Observability:** Prometheus scraping `backend:8080/metrics` and `ai-service:8000/metrics`; alert rules loaded (`deploy/monitoring/alerts.yml`).
- [ ] **Rollback Ready:** Previous release tag `vX.Y.(Z-1)` available in registry and rollback command verified.
