# Security, Privacy, Retention & Incident Response Policy

## 1. Transport, Headers & CORS
- **HTTPS & HSTS:** TLS 1.2/1.3 enforced at `proxy`; backend honors `ForwardedHeaders` and sets `Strict-Transport-Security: max-age=31536000; includeSubDomains` (`Security:EnableHsts=true`).
- **Response Security Headers (`SecurityHeadersMiddleware` & Nginx):** `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, `Permissions-Policy`, and strict `Content-Security-Policy`.
- **CORS:** Restricted strictly to configured `Cors:AllowedOrigins` (production domain only).

## 2. Authentication, Ownership & Rate Limits
- JWT bearer authentication (15-min access tokens, rotating hashed 7-day refresh tokens, single-use password reset tokens).
- `ResourceOwnershipService` enforces user ownership on every project, page, upload, fragment, job, match, version, and export (`403 Forbidden` cross-user isolation).
- Fixed-window rate limiting: `auth` endpoints (`20 req/min/IP`), general `api` endpoints (`300 req/min/user`).

## 3. Upload & Resource Abuse Controls
- Image magic-byte & full header decode validation (`ImageInspectorService`, ImageSharp/Pillow), rejecting executable/malformed uploads and decompression bombs (`20,000 px` / `100 MP` / `50 MiB` limits).
- AI Service enforces `MAX_REQUEST_BODY_BYTES` (`413`) and `MAX_FRAGMENTS_PER_JOB` (`400`, `<= 500`).
- Object storage remains private; direct URLs expire in `180s` (prod). No confidential user document is sent to external third-party LLMs.
- AI-generated fills are OFF by default (`enableAiFill=false`), visually bordered, and explicitly labeled `"AI-generated fill derivative"`.

## 4. Data Retention & Deletion
- Soft-deleted uploads/fragments retain audit lineage only until project deletion or retention expiry.
- Deleting a project (`DELETE /api/v1/projects/{projectId}`) cascades PostgreSQL child rows and triggers storage cleanup for originals, working copies, masks, renders, and exports.
- Abandoned multipart/staging artifacts purge after `AbandonedMultipartAgeHours` (`12h` prod).
- Prometheus metrics retain for `30d`; backup archives retain daily (`7d`) and weekly (`30d`) encrypted off-site.

## 5. Incident Response Playbook
1. **Detect:** Prometheus alert fires (`ServiceTargetDown`, `BackendHigh5xxRate`, `AuthRateLimitSpike`, `BackendHighMemoryUsage`).
2. **Triage:** Correlate via `X-Correlation-ID` JSON logs across `proxy` -> `backend` -> `ai-service` -> `ai-worker`.
3. **Contain:** Rotate compromised JWT/S3 credentials immediately via secret manager; tighten rate-limit threshold or cancel runaway jobs (`POST /api/v1/jobs/{jobId}/cancel`).
4. **Recover & Postmortem:** Execute rollback or backup restore (`docs/operations/BACKUP_RESTORE_RUNBOOK.md`) and document root cause + regression test.
