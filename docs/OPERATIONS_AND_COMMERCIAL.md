# PaperRebuild AI — Commercial Operations & Governance Runbook (Phase 20)

This runbook documents operational responsibilities for billing reconciliation, multi-tenant team authorization, abuse review, external API quota enforcement, and user compliance requests.

## 1. Billing & Webhook Reconciliation
- **Signature Verification:** `POST /api/v1/billing/webhook` validates `X-Billing-Signature` (`t=<unix_ts>,v1=<hmac_sha256_hex>`) using constant-time HMAC-SHA256 verification against `Billing:WebhookSecret` (`BILLING_WEBHOOK_SECRET` in production) with a 300-second replay tolerance window.
- **Secret Rotation:** Generate a new secret in the payment gateway dashboard, roll `BILLING_WEBHOOK_SECRET` in runtime secrets, and verify signed test delivery returns HTTP `200` with `signatureVerified=true`.
- **Idempotency & Reconciliation:** Every webhook stores its unique `provider_event_id` in `billing_webhook_events`. Replays return `ignored_duplicate=true` without double-applying upgrades or double-marking invoices. Run `GET /api/v1/admin/billing-reconciliation` daily and alert if `isBalanced == false` or `unreconciledPaidInvoices > 0`.

## 2. Teams, Roles & Access Control
- **Strict Ownership vs. Workspace Sharing:** Unshared projects remain private to their creating `UserId`. Projects shared via `project_shares` grant workspace members access strictly bounded by role:
  - `Viewer`: read-only access (list/view/search); write mutations, edits, and review state changes return HTTP `403`.
  - `Reviewer` / `Editor`: collaborative intelligence extraction, region corrections, and review assignments.
  - `Admin` / `Owner`: invite members (`Owner`/`Admin`), modify workspace member roles (`Owner`/`Admin`), and manage shares (`StrictProjectOwner`).
- **Destructive Actions:** Deleting an entire project remains restricted exclusively to the strict project creator (`EnsureStrictProjectOwnerAsync`).

## 3. Platform Administration & Abuse Review
- **Access Isolation:** All `/api/v1/admin/*` endpoints require both `ClaimTypes.Role == "Admin"` (`[Authorize(Roles = "Admin")]`) and live database verification that `users.platform_role == 'Admin'` and `is_active == true`.
- **Abuse Handling:** Users submit abuse reports via `POST /api/v1/abuse-reports`. Administrators triage `GET /api/v1/admin/abuse-reports` and execute `PATCH /api/v1/admin/abuse-reports/{reportId}` (with optional `suspendTargetUser: true`, immediately disabling login and active API key authentication). Every moderation decision emits an immutable record in `audit_events`.

## 4. External API Keys & Quotas
- **Storage & Rotation:** External keys use the `prb_live_` prefix and store only the SHA-256 hash (`key_hash`) in `external_api_keys`. The plaintext key is displayed once upon creation and never retrievable afterward.
- **Per-Key Quotas:** `ApiKeyAuthMiddleware` enforces per-minute request windows (`RateLimitPerMinute`, returning HTTP `429`), plan maximum active key counts, expiration timestamps, and instant revocation (`DELETE /api/v1/api-keys/{keyId}`). All authenticated API calls increment metered `api_requests` events in `usage_meter_events`.

## 5. Data Portability Export & Account Deletion (Compliance)
- **Data Export (`GET /api/v1/compliance/data-export`):** Produces a user-scoped JSON bundle covering profile, subscription, metered usage, projects, workspaces, billing invoices, non-secret API key metadata, and audit history.
- **Right to Erasure (`POST /api/v1/compliance/delete-account`):** Requires matching email + password verification, deletes owned MinIO objects (uploads, fragments, composite renders, exports), revokes all refresh tokens and API keys, cascade-removes owned projects and the user account, and writes an anonymized SHA-256 deletion receipt in `audit_events` (`user_id = null`).
