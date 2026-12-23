# PaperRebuild AI
## Complete Product Specification, 20-Phase Implementation Roadmap & Antigravity Prompt Pack

**Document purpose:** A practical, implementation-oriented blueprint for building PaperRebuild AI from an initial working prototype through a production-ready document reconstruction platform.

**Core promise:** Reconstruct torn, cut, or fragmented paper documents while preserving the original evidence. AI may recommend relationships and positions, but it must never silently invent, erase, redraw, or replace original content.

---

# 1. Product vision and scope

PaperRebuild AI accepts photographs or scans of paper fragments and helps users reconstruct the original document. It supports individual fragment uploads, photographs containing several fragments, straight cuts, irregular/torn cuts, mixed cuts, printed text, handwriting, tables, diagrams, pictures, and mixed content.

The platform should support:
- 100+ fragments as a planned baseline scale, with later phases targeting 200, 500, and 1,000+ fragments.
- Single-page and multi-page projects.
- Automatic fragment detection, feature extraction, OCR-assisted matching, candidate ranking, and global reconstruction.
- A visual editor for human review and correction.
- Original-pixel reconstruction and a separately generated enhanced derivative.
- PNG, JPG, and PDF exports.
- Explicit uncertainty handling and a clear distinction between observed pixels and AI-generated content.

## Non-negotiable product principles

1. **Originals are immutable.** Keep the exact uploaded file and its checksum. Never overwrite it with a processed image.
2. **Original-pixel output is authoritative.** A reconstruction must be composed from pixels belonging to uploaded fragments, transformed and masked as required.
3. **Missing paper stays missing.** If a region is not present in the supplied fragments, leave a transparent/blank gap in the original reconstruction.
4. **No silent generative fill.** Any AI-created restoration must be opt-in, stored as a derivative, visibly labeled, and never confused with evidence.
5. **Human review remains possible.** Users can move, rotate, lock, reject, or correct placements.
6. **Confidence is not certainty.** Show score breakdowns and uncertain alternatives; avoid presenting model scores as calibrated probabilities until validated.
7. **Reproducibility.** Every reconstruction version records source fragments, transforms, masks, algorithm/configuration versions, and user edits.
8. **Privacy and ownership.** Projects and files are private by default; every resource access is authorized against its owner/team.

---

# 2. Confirmed functional requirements

## 2.1 Input modes
- Upload individual fragment files.
- Upload one or more combined photographs containing multiple fragments.
- Support a mixed project where some fragments are uploaded separately and others are detected from combined photographs.
- Allow batch selection, drag-and-drop, upload progress, retry, and clear validation messages.

## 2.2 Fragment and cut types
- Straight cuts: horizontal, vertical, diagonal, and polygonal boundaries.
- Irregular/torn cuts: natural paper contours, rough edges, curves, missing fibers, and uneven tears.
- Mixed: a document may contain both machine-cut and torn edges.
- Fragments may be rotated, skewed, shadowed, partially occluded, touching, or overlapping in source photographs.

## 2.3 Document content
- Printed text.
- Handwriting.
- Tables and forms.
- Diagrams, charts, and line drawings.
- Photographs and embedded images.
- Mixed text and visual content.
- OCR is a clue for matching and search; it must not be treated as a source for recreating original pixels.

## 2.4 Project and page modes
- Single-page project.
- Multi-page project with fragments assigned or suggested to pages.
- Page ordering may be manual initially and automated in a later phase.
- Support custom canvas dimensions and common page presets such as A4, A3, and Letter.

## 2.5 Output modes
- Original reconstruction: source fragment pixels only; missing regions remain missing.
- Enhanced reconstruction: a derivative with conventional image cleanup.
- Optional AI-generated fill: separate, explicitly opted-in derivative with generated regions annotated.
- Export PNG, JPG, and multi-page PDF.
- Optional overlays showing fragment boundaries, confidence, and uncertain placements.

## 2.6 Manual editing
- Move and rotate fragments.
- Lock/unlock placements.
- Undo/redo.
- Accept/reject candidate matches.
- Mark a placement as reviewed.
- Adjust fragment masks or boundaries where supported.
- Save as a new immutable reconstruction version.
- Compare versions and restore an earlier version.

---

# 3. Recommended technology architecture

## 3.1 Selected stack

| Layer | Technology | Responsibility |
|---|---|---|
| Web frontend | React + TypeScript + Vite | Dashboard, upload, project flow, editor |
| UI styling | Tailwind CSS + component library | Consistent responsive UI |
| Canvas editor | React-Konva / Konva.js | Pan, zoom, drag, rotate, masks, overlays |
| Client data | TanStack Query | API state, caching, retries |
| Main API | .NET 10 Web API | Auth, projects, metadata, orchestration, permissions |
| ORM | EF Core | Relational persistence and migrations |
| AI API | Python + FastAPI | Image processing and reconstruction endpoints |
| Computer vision | OpenCV + NumPy | Preprocessing, contours, masks, geometry, edge features |
| OCR | PaddleOCR | Text boxes, orientation, OCR confidence |
| Later ML | PyTorch | Learned embeddings and edge compatibility after evaluation |
| Database | PostgreSQL | Users, projects, fragments, jobs, versions, placements |
| Queue/cache | Redis | Background job queue, cache, coordination |
| Worker | Python RQ or Celery | Long-running CV/OCR/matching jobs |
| Object storage | MinIO locally; S3-compatible in production | Immutable originals and derived artifacts |
| Local deployment | Docker Compose | Repeatable development environment |

## 3.2 Architecture shape

Start with a **modular monolith for the .NET business API**, one Python AI service, and a separate Python worker process. Do not begin with Kubernetes or many independently deployed microservices.

```text
React + TypeScript
       |
       v
.NET 10 Web API  ---- PostgreSQL
       |                 |
       |                 +-- users, projects, pages, fragments,
       |                     jobs, matches, versions, placements
       |
       +---- Redis queue/cache ---- Python Worker
       |                                  |
       +---- Python FastAPI --------------+
                                          |
                                          +-- OpenCV / NumPy
                                          +-- PaddleOCR
                                          +-- matching / solver
                                          |
                                          v
                                  MinIO / S3 object storage
```

## 3.3 Service boundaries
- **Frontend:** user experience and editor interactions; no trusted business rules.
- **.NET API:** authentication, authorization, validation, project lifecycle, signed upload/download access, job orchestration, version metadata.
- **Python FastAPI:** stateless AI operations and health/status endpoints.
- **Python worker:** CPU/GPU-intensive operations, retries, progress updates, idempotent job processing.
- **PostgreSQL:** source of truth for relational state.
- **Redis:** queue and short-lived cache only; do not make it the only record of a job.
- **Object storage:** immutable original uploads plus versioned intermediate and output artifacts.

## 3.4 Suggested repository structure

```text
PaperRebuildAI/
  frontend/
    src/
      app/ components/ features/ pages/ hooks/ services/
      features/projects/
      features/uploads/
      features/reconstruction/
      features/editor/
  backend/
    PaperRebuild.Api/
    PaperRebuild.Application/
    PaperRebuild.Domain/
    PaperRebuild.Infrastructure/
    PaperRebuild.Tests/
  ai-service/
    app/
      api/ preprocessing/ segmentation/ features/
      ocr/ matching/ reconstruction/ rendering/
    worker/
    tests/
  contracts/
    openapi/
    events/
  infra/
    docker-compose.yml
    postgres/
    minio/
    redis/
  docs/
    PROJECT_SPECIFICATION.md
    IMPLEMENTATION_ROADMAP.md
```

---

# 4. Data model and lifecycle

## 4.1 Core entities

| Entity | Key purpose |
|---|---|
| User | Identity, credentials, profile, account status |
| RefreshToken | Rotating refresh token and revocation metadata |
| Project | Owner, name, settings, status, timestamps |
| DocumentPage | Page index, dimensions, page-specific status |
| Upload | Original object key, checksum, MIME type, dimensions, metadata |
| Fragment | Detected or manually defined paper piece |
| FragmentFeature | Versioned geometry, edge, visual, and OCR features |
| ReconstructionJob | Job type, status, progress, retry count, errors |
| CandidateMatch | Pair of fragments, candidate transform, score breakdown |
| ReconstructionVersion | Immutable reconstruction snapshot and configuration |
| FragmentPlacement | Fragment-to-page transform, mask, confidence, review state |
| ExportedFile | Export format, source version, object key, creation metadata |
| AuditEvent | Security-sensitive and user-visible change history |

## 4.2 Important relationships
- A user owns many projects.
- A project contains one or more pages and uploads.
- An upload may produce many fragments.
- A fragment belongs to a project and optionally a page.
- A fragment may have multiple feature versions.
- A reconstruction job belongs to a project and may target a page or version.
- A reconstruction version contains many placements.
- A placement references exactly one fragment and one page/version.
- Exports reference the exact reconstruction version used to create them.

## 4.3 State lifecycle
Suggested project states: `Draft → Uploading → Processing → ReviewRequired → Reconstructed → Exported`; failures should be represented explicitly and recoverably.

Suggested job states: `Queued → Running → Succeeded | Failed | Cancelled`. Store progress, stage, timestamps, retry count, and safe error details.

## 4.4 Data integrity rules
- Store SHA-256 for every original upload.
- Use unique constraints for project/page identifiers and idempotency keys.
- Keep original object keys immutable.
- Version all AI features and reconstruction configurations.
- Store transforms in a documented coordinate convention (for example, source-image pixel coordinates mapped to page-canvas coordinates).
- Store rotation, translation, scale, and any perspective transform explicitly.
- Keep user edits and automated placements distinguishable in metadata.
- Soft-delete project records if retention policy requires recovery; physically purge objects only through an audited retention workflow.

---

# 5. Implementation roadmap: 20 detailed phases

Each phase is intentionally scoped. Implement one phase at a time. Do not let an AI coding agent silently skip ahead or rewrite unrelated working modules.

## Phase 1 — Project foundation and development environment

**Goal:** Establish a clean, reproducible repository and verify that all services can start and communicate.

**Tasks**
1. Inspect the existing repository before creating or changing files.
2. Create or verify Git repository, `.gitignore`, README, and branch strategy.
3. Scaffold React + TypeScript + Vite frontend.
4. Scaffold .NET 10 Web API with Swagger/OpenAPI and health endpoint.
5. Scaffold Python FastAPI AI service with health endpoint.
6. Add PostgreSQL, Redis, and MinIO to Docker Compose.
7. Add a worker process skeleton.
8. Configure environment variables and `.env.example`; never commit secrets.
9. Add structured logs, correlation IDs, and consistent error responses.
10. Add readiness/liveness health checks and startup documentation.
11. Verify service-to-service networking from containers.

**Deliverables**
- Working repository layout.
- Docker Compose development environment.
- Frontend landing/health page.
- API and AI health endpoints.
- README with exact setup/run commands.
- Basic smoke tests.

**Acceptance criteria**
- A new developer can clone the repository and start the stack using documented commands.
- Frontend can call the .NET API.
- .NET API can connect to PostgreSQL and Redis.
- AI service is reachable by the API/worker.
- MinIO is reachable and credentials are environment-driven.
- No secrets are committed.

**Antigravity prompt**
> Inspect the current repository first. Implement Phase 1 only from the PaperRebuild AI specification. Set up the React + TypeScript + Vite frontend, .NET 10 Web API, Python FastAPI service, PostgreSQL, Redis, MinIO, and a worker skeleton using Docker Compose. Add environment examples, health checks, structured logging, README setup instructions, and smoke tests. Do not implement business features or later phases. Preserve existing working code. Run the available builds and tests, fix errors introduced by this phase, list every changed file, report commands and results, identify limitations, and stop for approval.

## Phase 2 — Database and backend architecture

**Goal:** Build a maintainable domain model and API foundation before implementing product workflows.

**Tasks**
1. Define Domain entities and enums.
2. Add EF Core configurations and migrations.
3. Add repositories only where they add value; avoid unnecessary abstraction.
4. Add Application services and dependency injection.
5. Define request/response DTOs; never expose EF entities directly.
6. Add validation for IDs, strings, dimensions, pagination, and enum values.
7. Add global exception middleware and consistent problem responses.
8. Add pagination, sorting, and filtering conventions.
9. Add indexes, foreign keys, unique constraints, and delete behavior.
10. Add API versioning and OpenAPI documentation.
11. Add integration-test database setup.

**Deliverables:** Domain model, migrations, DTOs, validation, API conventions, database tests.

**Acceptance criteria:** Migrations apply to an empty database; invalid requests return consistent 4xx errors; relational constraints prevent invalid ownership and duplicate records.

**Antigravity prompt**
> Implement Phase 2 only. Review Phase 1 and the project specification, then build the PostgreSQL/EF Core domain model, entity configurations, migrations, DTOs, validation, dependency injection, exception handling, pagination conventions, indexes, and integration tests. Include the entities listed in the specification. Do not add authentication or project UI yet. Preserve Phase 1 and avoid unrelated refactoring. Run migrations and tests, report changed files and results, and stop.

## Phase 3 — Authentication and user management

**Goal:** Secure all user-owned resources.

**Tasks**
1. Registration with normalized email and validation.
2. Secure password hashing using a vetted password hasher.
3. Login and logout/revocation flow.
4. Short-lived access JWT and rotating refresh tokens.
5. Refresh-token reuse detection and revocation.
6. Profile read/update.
7. Password reset flow with expiring, single-use tokens.
8. Rate limiting for authentication endpoints.
9. Frontend auth state and protected routes.
10. Ownership authorization policies and tests.

**Deliverables:** Auth endpoints, token service, frontend login/register, security tests.

**Acceptance criteria:** Users cannot read, edit, or delete another user's projects or files by guessing IDs. Tokens expire and refresh/revoke correctly.

**Antigravity prompt**
> Implement Phase 3 authentication only. Add registration, login, logout/revocation, JWT access tokens, rotating refresh tokens, profile endpoints, and a safe password-reset design. Add frontend auth screens and protected routing. Enforce resource ownership on the backend, not only in the UI. Add rate limiting and tests for expired, revoked, reused, and unauthorized tokens. Do not implement project CRUD or upload workflows. Run tests and stop for approval.

## Phase 4 — Project and page management

**Goal:** Let users create projects and configure the reconstruction job.

**Tasks**
1. Project create/list/detail/update/archive/delete.
2. Search, sort, pagination, and status filters.
3. Single-page and multi-page project creation.
4. Page create/update/delete/reorder/assign.
5. Page size presets A4/A3/Letter/custom dimensions.
6. Settings for input mode: individual, combined, mixed.
7. Cut type: straight, irregular/torn, mixed.
8. Content types: printed text, handwriting, tables, diagrams, images, mixed.
9. Output preference: original, enhanced, or both.
10. Project dashboard, empty states, status badges, and error states.
11. Enforce project ownership and page/project consistency.

**Deliverables:** Project/page APIs, frontend dashboard, project wizard, page settings.

**Acceptance criteria:** Users can create and manage single- and multi-page projects; invalid page assignments are rejected; another user's projects remain inaccessible.

**Antigravity prompt**
> Implement Phase 4 only. Build project and document-page CRUD, pagination/filtering, project settings, single/multi-page workflows, page ordering, and the frontend project dashboard/wizard. Use the existing domain and auth architecture. Enforce ownership and validate page/project relationships. Do not implement file upload or AI processing. Add API and UI tests, run them, report results, and stop.

## Phase 5 — Upload pipeline and immutable storage

**Goal:** Reliably accept large batches of fragment photos while preserving originals.

**Tasks**
1. Individual file and batch upload.
2. Combined photograph upload.
3. Mixed input mode.
4. Drag-and-drop, previews, upload progress, retry, and cancellation.
5. Validate MIME by file signature as well as extension.
6. Configure size, pixel-dimension, and file-count limits.
7. Initially support JPEG/JPG, PNG, WebP, and TIFF where decoder support is verified.
8. Correct EXIF orientation for working copies without altering original bytes.
9. Calculate SHA-256 and detect duplicates.
10. Store originals in private MinIO/S3 buckets.
11. Save upload metadata and page/project assignment.
12. Use short-lived signed URLs and server-side ownership checks.
13. Add upload idempotency and cleanup for abandoned multipart uploads.
14. Support delete/replace through versioned records and audited actions.

**Deliverables:** Upload API, object-storage adapter, upload UI, metadata records, tests.

**Acceptance criteria:** A controlled batch of 100+ files uploads reliably within configured limits; original bytes and checksums remain unchanged; failed uploads can retry safely.

**Antigravity prompt**
> Implement Phase 5 only. Add secure individual, batch, combined-photo, and mixed-mode uploads. Validate actual file content, enforce configurable limits, calculate SHA-256, preserve original bytes, store objects privately in MinIO, and save metadata. Build upload progress, retry, previews, and page assignment UI. Use signed access and ownership checks. Do not implement segmentation or OCR. Test duplicate uploads, invalid files, large batches, interrupted uploads, and original checksum preservation. Stop after reporting results.

## Phase 6 — Image preprocessing and quality assessment

**Goal:** Create stable working copies and report image quality without damaging source images.

**Tasks**
1. Decode image and inspect dimensions/color channels.
2. Apply EXIF orientation to the working representation.
3. Estimate blur, exposure, contrast, glare, shadows, and perspective distortion.
4. Detect likely paper/background separation where feasible.
5. Normalize working color space and record transformations.
6. Create thumbnails and preview images.
7. Maintain a mapping from working-image coordinates back to original coordinates.
8. Produce quality warnings and retake suggestions.
9. Store preprocessing configuration/version and diagnostics.
10. Keep all derived images linked to the immutable original.

**Deliverables:** Python preprocessing module, quality report schema, API/worker integration.

**Acceptance criteria:** Same source plus same config yields reproducible working output; original file checksum never changes; quality warnings are understandable.

**Antigravity prompt**
> Implement Phase 6 only. Build OpenCV/NumPy preprocessing and quality assessment for uploaded photos. Include orientation handling, blur/exposure/shadow/glare/perspective diagnostics, thumbnails, working copies, coordinate mapping, and versioned metadata. Never overwrite original uploads. Add representative image tests and document limitations. Do not implement fragment segmentation, OCR, or matching. Stop for approval.

## Phase 7 — Fragment detection and segmentation

**Goal:** Detect individual paper pieces from both separate files and combined photographs.

**Tasks**
1. For individual uploads, detect paper boundary and create a fragment mask/crop.
2. For combined photos, detect multiple paper regions and separate fragments.
3. Support straight polygon boundaries and irregular contours.
4. Handle touching fragments, overlapping fragments, shadows, textured backgrounds, and partial occlusion.
5. Preserve alpha masks or equivalent binary masks for irregular edges.
6. Record bounding boxes, contour coordinates, source upload, and source-to-fragment transforms.
7. Assign stable fragment IDs such as `P01-F0001`.
8. Provide manual boundary correction, split, and merge operations.
9. Show segmentation preview before accepting results.
10. Keep source-photo coordinates and fragment-local coordinates linked.

**Deliverables:** Segmentation pipeline, fragment records, mask artifacts, correction UI.

**Acceptance criteria:** Controlled test sets for individual and combined images are segmented with measurable detection quality; users can correct common failures; original photos remain unchanged.

**Antigravity prompt**
> Implement Phase 7 only. Build fragment segmentation for individual fragment photos and combined photographs containing multiple pieces. Support straight and irregular/torn boundaries, masks, contours, stable IDs, coordinate transforms, and a manual correction workflow for boundary edit/split/merge. Include preview and tests for touching, overlapping, shadowed, and textured-background cases. Do not implement OCR or fragment matching. Preserve all originals and stop for review.

## Phase 8 — Feature extraction and OCR

**Goal:** Describe each fragment in a structured, versioned way for matching.

**Tasks**
1. Geometry: area, perimeter, dimensions, aspect ratio, centroid, contour, convex hull, corners.
2. Edge descriptors: curvature, tangent direction, roughness, edge class, local shape signatures.
3. Visual descriptors: color histograms, texture, gradients, local keypoints, line continuity.
4. OCR with PaddleOCR: text boxes, recognized text, orientation, confidence.
5. Keep printed-text and handwriting recognition limitations explicit.
6. Detect table lines, diagram strokes, image boundaries, and visual continuity clues where possible.
7. Extract features from masked fragment content, not surrounding background.
8. Version feature algorithms and store feature payloads efficiently.
9. Add feature quality and missing-value indicators.
10. Build visualization/debug tooling for feature inspection.

**Deliverables:** Feature extraction service, OCR pipeline, persisted feature versions, tests.

**Acceptance criteria:** Feature records are reproducible and linked to fragment/algorithm versions; OCR confidence and failures are represented; OCR never changes the source pixels.

**Antigravity prompt**
> Implement Phase 8 only. Add versioned geometry, contour/edge, color, texture, gradient, local-feature, and PaddleOCR extraction for segmented fragments. Persist feature metadata and OCR boxes/confidence. Include diagnostics and tests for printed text, handwriting, tables, diagrams, and image fragments. Treat OCR as evidence only; do not recreate or redraw image content. Do not implement pairwise matching. Stop after test results.

## Phase 9 — Pairwise fragment matching engine

**Goal:** Generate and rank plausible fragment-to-fragment joins.

**Tasks**
1. Generate candidate pairs using page/project constraints and cheap geometric filters.
2. Compare straight edges and irregular torn contours separately.
3. Evaluate shape complementarity, edge tangent/curvature, and geometric alignment.
4. Compare color, texture, gradients, local features, line/diagram continuity, and OCR/text continuation.
5. Estimate candidate rotations/translations and any supported scale correction.
6. Calculate a transparent score breakdown and candidate rank.
7. Filter impossible or contradictory joins.
8. Keep top-K candidates per fragment and avoid all-pairs explosion at scale.
9. Store algorithm version, parameters, evidence, and score.
10. Build a review screen to compare candidate joins.

**Initial experimental score only:** geometry 0.30, edge 0.25, visual 0.20, OCR/text 0.15, color 0.10. These are starting weights for experiments, not validated universal weights. Tune them using a labeled dataset and report precision/recall.

**Deliverables:** Candidate generation, scoring, pairwise transforms, top-K API, benchmark harness.

**Acceptance criteria:** On a labeled controlled dataset, top candidates are useful and measurable; score breakdown explains why a pair was suggested; uncertain pairs remain uncertain.

**Antigravity prompt**
> Implement Phase 9 only. Build candidate filtering and pairwise matching for straight and irregular fragment edges. Combine geometry, contour compatibility, color, texture, visual continuity, OCR clues, and transform estimation. Return top-K ranked candidates with evidence and score breakdown. Treat any suggested weights as configurable experimental parameters and add precision/recall benchmarking on labeled examples. Do not attempt full-page/global reconstruction yet. Stop for approval.

## Phase 10 — Global reconstruction and layout solver

**Goal:** Combine pairwise evidence into globally consistent fragment groups and page layouts.

**Tasks**
1. Build a graph of fragments and candidate relationships.
2. Seed groups from high-confidence compatible matches.
3. Propagate relative transforms while tracking uncertainty.
4. Detect contradictory cycles and overlapping/incompatible placements.
5. Identify disconnected groups and unplaced fragments.
6. Refine positions jointly rather than trusting one greedy match.
7. Support partial reconstruction and multiple plausible layouts.
8. Infer canvas bounds from accepted placements and page settings.
9. Separate automatic placements from manually locked anchors.
10. Produce confidence/review requirements and solver diagnostics.
11. Start with deterministic graph construction, greedy seeding, transform propagation, and local refinement.
12. Evaluate more advanced optimization only after baseline benchmarks.

**Deliverables:** Relationship graph, deterministic baseline solver, placement proposal API, diagnostics.

**Acceptance criteria:** Demonstrate controlled reconstruction with 5–10 pieces, then 20–50 pieces; detect contradictions and leave uncertain pieces unplaced rather than forcing a wrong join.

**Antigravity prompt**
> Implement Phase 10 only. Build a deterministic global reconstruction baseline using a relationship graph, high-confidence anchors, transform propagation, cycle/contradiction detection, partial groups, and local refinement. Respect locked/manual anchors and keep uncertain fragments unplaced or show alternatives. Add reproducible tests for 5–10 and 20–50 fragment datasets. Do not build the full editor or export pipeline. Stop and report benchmark results.

## Phase 11 — Original-pixel renderer and reconstruction validation

**Goal:** Render a faithful composite from original fragment pixels and validate the layout.

**Tasks**
1. Define and document canvas coordinate system and transform convention.
2. Warp/copy source fragment pixels using stored transforms.
3. Apply fragment masks so non-paper background is excluded.
4. Composite overlaps with explicit conflict reporting.
5. Preserve gaps where paper is missing.
6. Validate duplicate placements, out-of-bounds regions, overlaps, and disconnected pieces.
7. Produce a reconstruction preview and diagnostics.
8. Record source upload IDs, checksums, fragment IDs, transforms, masks, and renderer version.
9. Make rendering deterministic and reproducible.
10. Store immutable reconstruction versions.

**Deliverables:** Original-pixel renderer, validation report, versioned preview artifacts.

**Acceptance criteria:** Every visible pixel in the original reconstruction can be traced to a source fragment; missing areas remain blank/transparent; same version/config yields reproducible output.

**Antigravity prompt**
> Implement Phase 11 only. Build the original-pixel reconstruction renderer and validator. Composite only pixels from the uploaded fragment sources using stored transforms and masks. Preserve missing regions as gaps. Detect overlaps, duplicate placements, out-of-bounds fragments, and disconnected pieces. Store immutable versions and complete provenance. Do not apply generative fill, enhancement, or editor changes. Add pixel-provenance and reproducibility tests, then stop.

## Phase 12 — Manual reconstruction editor

**Goal:** Give users precise control over proposed layouts and uncertain joins.

**Tasks**
1. Build React-Konva workspace with pan, zoom, fit-to-screen, and minimap if useful.
2. Show canvas and fragment library.
3. Drag, rotate, nudge, and snap fragments.
4. Lock/unlock accepted placements.
5. Show masks, edges, confidence, candidate joins, and uncertainty.
6. Accept/reject suggestions.
7. Undo/redo and keyboard shortcuts.
8. Boundary edit where supported.
9. Mark fragments reviewed and record reviewer/action.
10. Save edits as a new reconstruction version.
11. Compare and restore prior versions.
12. Support autosave carefully with conflict handling.

**Deliverables:** Interactive editor, edit APIs, history/version UI, keyboard controls.

**Acceptance criteria:** Users can correct a deliberately incorrect automatic layout, save a new version, undo/redo, and restore an earlier version without losing source data.

**Antigravity prompt**
> Implement Phase 12 only. Build the React-Konva manual reconstruction editor with pan/zoom, fragment library, drag, rotate, nudge, lock/unlock, candidate review, confidence overlays, undo/redo, boundary correction where available, and version history. Store user edits separately from automated proposals and save immutable versions. Do not change AI matching logic or original files. Add interaction tests and stop for approval.

## Phase 13 — Enhancement and export

**Goal:** Deliver clear output choices without mixing faithful reconstruction with restoration.

**Tasks**
1. Traditional enhancement: lighting, background cleanup, denoise, contrast, color normalization, sharpening.
2. Keep enhanced output linked to its exact original reconstruction version.
3. Add separate output labels: Original reconstruction, Enhanced derivative, AI-generated fill derivative.
4. AI fill must be opt-in and visibly annotate generated areas.
5. Export PNG/JPG and multi-page PDF.
6. Allow page ordering and page size/resolution settings.
7. Optional overlays for fragment boundaries, confidence, and gaps.
8. Provide export progress, retry, and download authorization.
9. Record export format, settings, source version, and creation time.
10. Ensure PDF export does not silently flatten or replace the authoritative original.

**Deliverables:** Enhancement pipeline, export jobs, download UI, provenance metadata.

**Acceptance criteria:** User can export original and enhanced versions separately; AI-filled regions are never confused with original pixels; multi-page PDF order is deterministic.

**Antigravity prompt**
> Implement Phase 13 only. Add conventional image enhancement as a separate derivative and export PNG, JPG, and multi-page PDF from a selected immutable reconstruction version. Keep original-pixel output unchanged. Make AI fill a separate opt-in future-compatible derivative with visible labeling and generated-region annotations; do not enable it by default. Add export tests, authorization checks, and provenance metadata. Stop after reporting results.

## Phase 14 — Testing, performance, and AI quality improvement

**Goal:** Establish measurable reliability, accuracy, and scale before production launch.

**Tasks**
1. Unit, integration, contract, end-to-end, and security tests.
2. Build labeled datasets covering straight, torn, mixed, rotated, shadowed, blurred, missing, and overlapping pieces.
3. Test content types: printed, handwriting, tables, diagrams, images, mixed.
4. Test project sizes: 5, 10, 20, 50, 100+ fragments.
5. Measure segmentation precision/recall/IoU.
6. Measure matching precision@K, recall@K, false-join rate.
7. Measure reconstruction placement accuracy and manual correction effort.
8. Measure latency, throughput, memory, and queue wait time.
9. Optimize candidate filtering, graph solver, image caching, batch processing, and worker concurrency.
10. Add resource limits and cancellation.
11. Only introduce learned embeddings/Siamese CNN/transformers when the baseline and labeled data justify them.
12. Track model/algorithm versions and regression metrics.

**Deliverables:** Test matrix, benchmark reports, performance improvements, regression suite.

**Acceptance criteria:** Accuracy and performance are measured on repeatable datasets; release thresholds are defined from observed product requirements, not guessed.

**Antigravity prompt**
> Implement Phase 14 only. Expand automated tests and build a repeatable AI evaluation suite for segmentation, matching, reconstruction, and performance. Include the specified fragment counts and difficult image/content cases. Report precision, recall, IoU, precision@K, false joins, latency, throughput, and memory. Optimize only where measurements identify bottlenecks. Do not introduce complex ML without evidence. Preserve existing behavior and stop with a benchmark report.

## Phase 15 — Deployment, security, and production launch

**Goal:** Deploy a reliable, secure, observable production service.

**Tasks**
1. Prepare production environments and configuration separation.
2. Deploy frontend, .NET API, Python AI API, and worker.
3. Use managed PostgreSQL/Redis and private S3-compatible storage where appropriate.
4. Configure HTTPS, domain, CORS, and secure headers.
5. Set secrets through deployment secret manager.
6. Configure CI/CD, migrations, rollback strategy, and release tags.
7. Add authorization, rate limits, upload scanning/validation, and signed URL expiry.
8. Isolate worker processes and limit CPU, memory, file access, and execution time.
9. Add logs, metrics, tracing, alerts, and operational dashboards.
10. Back up PostgreSQL and object storage; test restore.
11. Define retention, deletion, and incident response policies.
12. Run UAT, load, recovery, and security tests.

**Deliverables:** Production deployment, CI/CD, monitoring, backup/restore runbook, release checklist.

**Acceptance criteria:** Production workflow works end-to-end; restore is tested; secrets are not exposed; alerts and rollback procedures are documented.

**Antigravity prompt**
> Implement Phase 15 only. Prepare production deployment, CI/CD, environment-specific configuration, HTTPS/security settings, secrets handling, monitoring, alerts, backups, restore tests, retention, and operational documentation. Do not migrate or expose private user data without an explicit plan. Run deployment smoke tests and security checks. Document rollback and known risks, then stop for release approval.

## Phase 16 — Advanced multi-page document intelligence

**Goal:** Organize fragments into pages and infer document order with explainable suggestions.

**Tasks**
1. Cluster fragments by visual style, paper color, dimensions, typography, and content continuity.
2. Suggest page grouping while allowing manual override.
3. Infer page sequence from headers, footers, page numbers, references, and layout patterns.
4. Detect repeated headers/footers and recurring page templates.
5. Support front/back relationships where evidence exists.
6. Track page assignment confidence and explain clues.
7. Avoid forced assignment when evidence is weak.

**Deliverables:** Page clustering service, ordering suggestions, review UI.

**Acceptance criteria:** Suggestions are measurable on labeled multi-page sets; users can override every assignment; uncertain fragments remain unassigned.

**Antigravity prompt**
> Implement Phase 16 only. Add multi-page fragment clustering and page-order suggestions using visual style, dimensions, text, headers/footers, page numbers, and layout clues. Show evidence and confidence, support manual override, and never force low-confidence assignments. Add labeled multi-page evaluation tests. Preserve existing single-page behavior and stop.

## Phase 17 — Advanced restoration and content understanding

**Goal:** Improve support for damaged documents and complex content while preserving evidentiary integrity.

**Tasks**
1. Improve matching around damaged, folded, stained, or partially missing edges.
2. Add document-type classification as a suggestion, not a hard dependency.
3. Improve table structure and line continuity analysis.
4. Improve diagram and chart stroke continuity.
5. Evaluate multilingual OCR and handwriting models for target languages.
6. Identify uncertain or degraded regions for review.
7. Offer opt-in restoration as a separately labeled derivative.
8. Annotate every generated/restored region and preserve the original reconstruction.

**Deliverables:** Advanced analysis modules, language evaluation, restoration review/annotation UI.

**Acceptance criteria:** No restoration changes the authoritative original output; language and content support are documented with measured results.

**Antigravity prompt**
> Implement Phase 17 only. Improve damaged-edge matching, document-type suggestions, table/diagram understanding, and multilingual/handwriting OCR where evaluation supports it. Add optional restoration only as a separate derivative with generated-region masks and explicit user consent. Preserve the original reconstruction and provenance. Benchmark improvements against Phase 14 datasets and stop.

## Phase 18 — Large-scale reconstruction

**Goal:** Scale reconstruction to hundreds or thousands of fragments.

**Tasks**
1. Build scalable candidate indexing and coarse-to-fine filtering.
2. Use geometric and visual prefilters to avoid exhaustive pairwise comparison.
3. Add hierarchical clustering and staged graph construction.
4. Optimize solver memory and incremental recomputation.
5. Add queue partitioning, bounded concurrency, and cancellation.
6. Evaluate GPU acceleration only for measured bottlenecks.
7. Support 200, 500, and 1,000+ fragment stress tests.
8. Add resumable jobs and checkpointing.
9. Keep deterministic outputs where algorithmically possible.

**Deliverables:** Scalable matching pipeline, worker controls, stress-test reports.

**Acceptance criteria:** Performance and accuracy are reported at each target scale; no silent loss of candidates or source fragments; failed jobs can resume safely.

**Antigravity prompt**
> Implement Phase 18 only. Scale candidate generation, matching, and global solving for 200, 500, and 1,000+ fragments using indexing, coarse-to-fine filtering, hierarchical grouping, bounded worker concurrency, checkpointing, and incremental recomputation. Profile CPU, memory, queue time, and accuracy. Add stress tests and resumability tests. Do not trade away correctness silently. Stop with benchmark results.

## Phase 19 — Document intelligence and search

**Goal:** Make reconstructed documents searchable and useful beyond visual reconstruction.

**Tasks**
1. Create searchable OCR text layer linked to original page coordinates.
2. Extract tables into structured data with confidence and provenance.
3. Add document categorization suggestions.
4. Generate searchable PDFs while preserving original image layer.
5. Add project-level full-text search.
6. Add summaries and document Q&A only with clear source citations to page/region.
7. Distinguish OCR transcription from original pixels and allow corrections.
8. Keep permissions consistent across search indexes and derived data.

**Deliverables:** Search index, structured extraction, searchable PDF, cited Q&A.

**Acceptance criteria:** Search results point to exact pages/regions; Q&A cites source locations; OCR errors can be corrected without modifying the original image.

**Antigravity prompt**
> Implement Phase 19 only. Add searchable OCR text, structured table extraction, document categorization suggestions, searchable PDF, and page/region-grounded summaries or Q&A. Every extracted answer must cite its source page/region and distinguish OCR text from original pixels. Enforce project permissions in indexes and APIs. Add extraction/search tests and stop.

## Phase 20 — Commercial platform and collaboration

**Goal:** Add monetization, team workflows, and platform administration after core product value is proven.

**Tasks**
1. Subscription plans and feature entitlements.
2. Usage metering for storage, processing, exports, and AI operations.
3. Payment gateway integration with verified webhook handling.
4. Admin dashboard for users, projects, jobs, storage, and abuse review.
5. Team workspaces, invitations, roles, and project sharing.
6. Collaboration and review assignments.
7. Audit logs for sensitive operations and billing events.
8. Usage analytics and operational reporting.
9. External API keys, quotas, and developer documentation.
10. Data export, account deletion, and compliance workflows.

**Deliverables:** Billing, admin portal, teams/roles, audit trail, external API.

**Acceptance criteria:** Billing is reconciled against provider events; role permissions are tested; users can export/delete data according to policy; admin actions are audited.

**Antigravity prompt**
> Implement Phase 20 only. Add subscription entitlements, usage metering, payment integration with verified webhooks, admin dashboard, team workspaces, invitations, roles, review assignments, audit logs, analytics, and external API key management. Do not weaken existing privacy or authorization rules. Add billing reconciliation, permissions, and deletion/export tests. Document operational responsibilities and stop.

---

# 6. Milestones and delivery order

| Milestone | Phases | Outcome |
|---|---:|---|
| M1 — Foundation | 1–5 | Services, data model, auth, projects, reliable uploads |
| M2 — Image intelligence | 6–8 | Preprocessing, segmentation, features, OCR |
| M3 — Core reconstruction | 9–11 | Matching, global solver, original-pixel rendering |
| M4 — Usable product | 12–13 | Human editor, enhancement, exports |
| M5 — Production release | 14–15 | Measured quality, security, deployment |
| M6 — Advanced documents | 16–17 | Multi-page intelligence and restoration |
| M7 — Scale and intelligence | 18–19 | Large jobs, search, extraction, Q&A |
| M8 — Commercialization | 20 | Billing, teams, admin, external API |

**Recommended first vertical slice:** Build the smallest complete path for 5–10 fragments: upload → preprocessing → segmentation → features → candidate matching → manual review → original-pixel render. This validates the core product risk before spending time on advanced dashboard polish.

---

# 7. Critical algorithm and engineering decisions

## 7.1 Matching should be evidence fusion
No single signal is reliable for all fragments. Use a weighted, configurable combination of:
- Edge geometry and contour complementarity.
- Local color and texture continuity.
- Printed/handwritten text continuation.
- Diagram and line continuity.
- Relative orientation and transform plausibility.
- Page/project metadata.

Do not assume OCR works on handwriting or damaged text. A fragment with no OCR result must still be matchable.

## 7.2 Global consistency matters
A pairwise best match can be wrong. The solver must consider cycles, overlapping placements, transform consistency, multiple candidate groups, and locked human anchors. Avoid a system that simply places each fragment beside its highest-scoring neighbor.

## 7.3 Coordinate systems must be explicit
Document:
- Original upload pixel coordinates.
- Preprocessed working-image coordinates.
- Fragment-local coordinates.
- Page canvas coordinates.
- Export pixel coordinates.

Every transform must be traceable and tested. Store source dimensions and transform versions.

## 7.4 Confidence design
Until calibrated on representative labeled data, call values **scores** or **confidence estimates**, not probabilities. Show:
- Match score and evidence breakdown.
- Alternative candidates.
- Review status.
- Why a placement is uncertain.
- Whether the placement was AI-proposed or user-confirmed.

## 7.5 Dataset strategy
Create a small ground-truth dataset early:
- Known original documents cut into straight, irregular, and mixed pieces.
- Multiple source-photo conditions: clean scan, phone photo, perspective, shadow, blur, glare, textured background.
- Content diversity: text, handwriting, tables, diagrams, photos.
- Controlled missing pieces and deliberate overlaps.
- Exact ground-truth fragment-to-page transforms.

Record dataset license/consent and avoid using private customer documents for model training without explicit permission.

---

# 8. API surface proposal

Keep endpoints versioned and resource-oriented. Exact names may evolve, but keep contracts stable once frontend integration begins.

| Area | Example endpoints |
|---|---|
| Auth | `POST /api/v1/auth/register`, `/login`, `/refresh`, `/logout` |
| Profile | `GET /api/v1/users/me`, `PATCH /api/v1/users/me` |
| Projects | `GET/POST /api/v1/projects`, `GET/PATCH/DELETE /api/v1/projects/{id}` |
| Pages | `GET/POST /api/v1/projects/{id}/pages`, `PATCH/DELETE /api/v1/pages/{id}` |
| Uploads | `POST /api/v1/projects/{id}/uploads`, `GET /api/v1/uploads/{id}`, `DELETE /api/v1/uploads/{id}` |
| Fragments | `GET /api/v1/projects/{id}/fragments`, `PATCH /api/v1/fragments/{id}` |
| Jobs | `POST /api/v1/projects/{id}/jobs`, `GET /api/v1/jobs/{id}`, `POST /api/v1/jobs/{id}/cancel` |
| Matches | `GET /api/v1/pages/{id}/candidates`, `POST /api/v1/matches/{id}/review` |
| Versions | `GET/POST /api/v1/pages/{id}/versions`, `GET /api/v1/versions/{id}` |
| Placements | `PUT /api/v1/versions/{id}/placements`, `POST /api/v1/versions/{id}/validate` |
| Exports | `POST /api/v1/versions/{id}/exports`, `GET /api/v1/exports/{id}` |

Use idempotency keys for operations that may be retried. Use asynchronous jobs for heavy processing and return job IDs plus progress endpoints or server-sent events. Keep AI service endpoints internal to trusted services; do not expose internal worker credentials to the browser.

---

# 9. Background job design

Suggested job types:
- `PreprocessUpload`
- `SegmentCombinedPhoto`
- `ExtractFragmentFeatures`
- `RunOcr`
- `GenerateCandidateMatches`
- `RunGlobalReconstruction`
- `RenderOriginalVersion`
- `GenerateEnhancedDerivative`
- `ExportPdf`
- `BuildSearchIndex`

Each job should include:
- Unique job ID and idempotency key.
- Project/page/source references.
- Algorithm/configuration version.
- Status, stage, progress, start/end timestamps.
- Retry count and safe error code.
- Cancellation state.
- Correlation ID.
- Output artifact references.

Workers must be idempotent: retrying a job must not create duplicate fragments, versions, or exports. Use bounded concurrency and resource limits. Persist job state in PostgreSQL; Redis is transport/cache, not the only source of truth.

---

# 10. Quality, security, and operational checklist

## Quality
- Unit tests for transforms, masks, geometry, and compositing.
- Integration tests for upload-to-render workflow.
- Contract tests between React, .NET, and Python.
- End-to-end tests for single and multi-page workflows.
- Pixel provenance checks for original output.
- AI metrics for segmentation, matching, and reconstruction.
- Regression dataset for every algorithm change.

## Security and privacy
- Validate MIME from file content, not extension alone.
- Limit file size, pixel dimensions, archive formats, and upload rates.
- Keep buckets private; use expiring signed URLs.
- Enforce project ownership on every API and storage operation.
- Hash originals and preserve immutable object versions.
- Never log tokens, passwords, signed URLs, or document contents unnecessarily.
- Store secrets in environment/secret manager.
- Isolate workers and apply resource/time limits.
- Define retention, account deletion, and backup policies.
- Audit administrative and destructive operations.

## Operations
- Structured logs with correlation IDs.
- Metrics for API latency, job duration, queue wait, failures, retries, storage, CPU, and memory.
- Alerts for repeated job failures, storage pressure, database health, and queue backlog.
- PostgreSQL backup and restore drills.
- Object-storage backup/versioning policy.
- Deployment rollback plan and migration safety.
- Incident response and support runbooks.

---

# 11. Antigravity working rules (use for every phase)

Paste these global rules at the top of every phase prompt:

1. Read the project specification and inspect the repository before editing.
2. Identify the current phase and verify prior phases before making changes.
3. Implement only the requested phase; do not skip ahead.
4. Preserve working business logic, APIs, database contracts, and UI.
5. Do not rewrite the project or replace libraries without a clear technical reason and approval.
6. Follow the established architecture and naming conventions.
7. Add or update tests for every meaningful behavior.
8. Run relevant builds, migrations, lint checks, and tests.
9. Fix errors introduced by your changes; do not hide failing tests.
10. Do not claim completion without showing actual command results.
11. List changed files, new endpoints, migrations, environment variables, tests, and known limitations.
12. If a requirement conflicts with existing code or is ambiguous, stop and explain before making destructive assumptions.
13. Do not commit secrets, sample private documents, or generated user data.
14. At the end, stop and wait for approval before moving to the next phase.

## Phase execution checklist
- [ ] Read specification and inspect current code.
- [ ] Confirm previous phase is stable.
- [ ] Write a short implementation plan.
- [ ] Implement scoped changes only.
- [ ] Add tests and fixtures.
- [ ] Run build, lint, migrations, and tests.
- [ ] Review security, data integrity, and backwards compatibility.
- [ ] Report changed files and evidence of success.
- [ ] Record remaining issues.
- [ ] Wait for approval.

---

# 12. Suggested first 10-week schedule

This is a planning estimate, not a delivery guarantee. Adjust based on team size, data quality, and measured AI performance.

| Week | Focus | Exit result |
|---|---|---|
| 1 | Phase 1–2 foundation/domain | Stack starts; migrations and contracts work |
| 2 | Phase 3–4 auth/projects | Secure project/page workflow |
| 3 | Phase 5 uploads | Reliable immutable upload flow |
| 4 | Phase 6 preprocessing | Quality reports and working images |
| 5 | Phase 7 segmentation | Detect/correct fragments |
| 6 | Phase 8 features/OCR | Versioned fragment descriptors |
| 7 | Phase 9 matching | Candidate matches with evaluation |
| 8 | Phase 10 solver | Small-group global layouts |
| 9 | Phase 11–12 rendering/editor | Human-correctable original reconstruction |
| 10 | Phase 13–14 initial release hardening | Export and initial quality/performance report |

Phase 15 production deployment may require additional time for security review, hosting, UAT, backups, and operational readiness. Phases 16–20 are later roadmap items.

---

# 13. Definition of a successful first release

The first meaningful release should not promise perfect automatic reconstruction. It should reliably:
1. Create a project and one or more pages.
2. Upload individual fragments and combined photographs.
3. Preserve original files and checksums.
4. Detect fragments and allow boundary corrections.
5. Extract geometry, edge, visual, and OCR features.
6. Suggest candidate joins with evidence and alternatives.
7. Produce a partial global layout without forcing uncertain placements.
8. Let a person move/rotate/lock fragments and save a version.
9. Render an original-pixel reconstruction with missing areas left blank.
10. Export PNG/JPG/PDF and distinguish original from enhanced output.

The strongest early product experience is **AI-assisted reconstruction with transparent human control**, not an unsupported claim of fully automatic perfection.

---

# 14. Final implementation priority

Build in this exact core order:

**Upload → Preprocessing → Segmentation → Feature Extraction/OCR → Pairwise Matching → Global Reconstruction → Original-Pixel Rendering → Manual Editor → Enhancement/Export → Production Hardening.**

Validate the pipeline with a small known dataset first. Once the 5–10 fragment workflow is dependable, increase complexity and scale. Do not spend weeks polishing secondary features before proving that the reconstruction engine can join real fragments accurately.
