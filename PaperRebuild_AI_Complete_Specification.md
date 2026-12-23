# PaperRebuild AI

## Complete Product, Architecture, Phase 1 Specification, API Contracts, Database Schema, AI Processing Design, UI Plan, and Development Roadmap

**Document purpose:** Master project specification for implementation
using Antigravity.\
**Version:** 1.0\
**Date:** 14 December 2026\
**Status:** Initial engineering specification; algorithm scores and
performance targets are provisional until benchmarked.

------------------------------------------------------------------------

# 1. Executive Summary

PaperRebuild AI is an AI-assisted document reconstruction platform. A
user uploads photographs or scans of paper fragments created by straight
cutting, irregular cutting, tearing, or a mixture of these methods. The
system detects individual pieces, extracts their boundaries and
visual/content features, evaluates which fragments may connect,
estimates their relative rotation and position, and assembles a
reconstructed page or set of pages.

The platform must support:

-   Straight cuts, irregular/torn cuts, and mixed cuts.
-   Individual fragment image uploads and combined photographs
    containing many fragments.
-   Printed text, handwriting, tables, diagrams, photographs,
    illustrations, and mixed-content documents.
-   Pages containing 100 or more fragments as a product goal.
-   Single-page and multi-page projects.
-   Original-pixel reconstruction and a separately generated digitally
    cleaned/enhanced output.
-   Manual placement, rotation, locking, review, and correction.
-   PNG, JPG, and PDF exports.
-   Uncertain or missing areas handled conservatively: preserve original
    pixels and leave gaps by default. Optional AI enhancement/filling is
    a separate derivative and must be clearly identified.

**Core product principle:** the reconstruction engine and enhancement
engine are separate. The original reconstruction must not silently
invent, erase, redraw, or modify document content. If a piece is
missing, the original output should show the missing area as a gap or
transparent/neutral region. Any AI-generated fill or content alteration
must be an optional, separately labeled output.

The first release should prove a reliable end-to-end workflow on
controlled datasets before promising production-grade reconstruction of
hundreds of arbitrary fragments.

# 2. Product Goals and Non-Goals

## 2.1 Goals

1.  Allow users to create reconstruction projects and pages.
2.  Accept individual fragment photographs and combined photographs.
3.  Detect and segment fragments from combined photographs.
4.  Extract fragment crops, masks, contours, dimensions, orientation
    clues, and quality metrics.
5.  Classify edges as straight, irregular/torn, or mixed.
6.  Extract OCR and visual/geometry features.
7.  Rank likely fragment-to-fragment relationships.
8.  Estimate relative rotation and translation.
9.  Assemble a globally consistent page layout.
10. Identify overlaps, gaps, unplaced pieces, ambiguous connections, and
    low-confidence regions.
11. Provide a manual reconstruction workspace.
12. Render a pixel-preserving original reconstruction.
13. Offer optional traditional image cleanup and, later, optional
    generative fill as a distinct derivative.
14. Export PNG, JPG, and PDF.
15. Preserve versions and support undo/history.
16. Process long-running work asynchronously and report actual progress.

## 2.2 Non-goals for Phase 1

-   Training a custom Siamese CNN or transformer from scratch.
-   Production-grade reconstruction for every possible 500+ fragment
    arrangement.
-   Automatic clustering of fragments into unknown pages with high
    reliability.
-   Generative filling as a default operation.
-   Enterprise multi-tenant administration, billing, or complex role
    hierarchies.
-   Kubernetes or a large microservice deployment.
-   Guaranteed recovery of content that is physically missing.
-   Claiming perfect reconstruction when evidence is ambiguous.

# 3. Confirmed Product Requirements

  -----------------------------------------------------------------------
  Area                                Confirmed requirement
  ----------------------------------- -----------------------------------
  Cut types                           Straight and irregular/torn

  Upload                              Individual files and combined
                                      photographs

  Content                             Text, handwriting, tables,
                                      diagrams, images, mixed

  Fragment count                      100+ target

  Output                              Original pixels and optional
                                      enhanced version

  Pages                               Single-page and multi-page

  Uncertain regions                   Preserve original by default;
                                      optional AI enhancement/fill
                                      separately

  Editing                             Manual move, rotate, lock,
                                      undo/redo

  Export                              PNG, JPG, PDF
  -----------------------------------------------------------------------

## 3.1 Functional requirements

-   **FR-001:** Create, view, update, and delete projects.
-   **FR-002:** Upload individual fragment images.
-   **FR-003:** Upload combined images containing multiple pieces.
-   **FR-004:** Detect individual paper pieces in combined images.
-   **FR-005:** Assign stable unique IDs to detected fragments.
-   **FR-006:** Extract boundaries, masks, geometry, dimensions, and
    quality metadata.
-   **FR-007:** Analyze straight and irregular edges.
-   **FR-008:** Run OCR where enabled and technically possible.
-   **FR-009:** Calculate fragment compatibility candidates.
-   **FR-010:** Reconstruct a page using candidate relationships and
    global constraints.
-   **FR-011:** Support multiple pages in a project.
-   **FR-012:** Allow manual fragment placement and correction.
-   **FR-013:** Identify uncertain connections, missing regions,
    overlaps, and unplaced pieces.
-   **FR-014:** Generate a separate digitally cleaned/enhanced output.
-   **FR-015:** Export PNG, JPG, and PDF.
-   **FR-016:** Maintain job, version, and processing history.

## 3.2 Non-functional requirements

-   Handle 100+ fragments as a target workload, with benchmarks defining
    supported operating limits.
-   Use asynchronous jobs for processing.
-   Preserve original uploaded files.
-   Keep original and enhanced outputs separate.
-   Support job resumption/retry and clear failure reporting.
-   Store immutable reconstruction versions.
-   Make algorithm/model versions and processing configuration
    reproducible.
-   Allow AI modules to be replaced independently.
-   Support CPU-first development and future GPU acceleration.
-   Protect uploaded documents and user data.

# 4. Users and Primary Workflow

## 4.1 Primary user journey

1.  User creates a project.
2.  User selects page mode and input method.
3.  User uploads individual fragment photographs, combined photographs,
    or both.
4.  User reviews image quality and page assignment.
5.  For combined images, the system proposes segmentation; user can
    correct missed or merged boundaries.
6.  System extracts fragments and assigns IDs.
7.  System calculates OCR, geometry, edge, visual, and quality features.
8.  User starts reconstruction.
9.  Worker ranks candidates, estimates transformations, and solves a
    page layout.
10. User reviews the proposed layout and confidence indicators.
11. User manually moves, rotates, locks, or rejects placements as
    needed.
12. System saves a new immutable reconstruction version.
13. User previews original-pixel output.
14. User may separately request traditional enhancement.
15. User exports PNG/JPG/PDF.

## 4.2 Multi-page behavior in Phase 1

The user explicitly assigns fragments/uploads to a page. Each page
receives its own reconstruction job. Automatic clustering of unknown
fragments into pages is a later capability. Do not mix fragments from
different pages in the same solver job unless the user explicitly
chooses to do so.

# 5. Technology Stack

  -----------------------------------------------------------------------
  Layer                   Selected technology     Purpose
  ----------------------- ----------------------- -----------------------
  Frontend                React + TypeScript +    Web application
                          Vite                    

  UI styling              Tailwind CSS and        Responsive UI
                          component library       

  Reconstruction editor   React-Konva / Konva.js  Interactive canvas

  Server state            TanStack Query          API state and caching

  Main API                .NET 10 Web API         Auth, projects,
                                                  uploads, jobs, versions

  ORM                     Entity Framework Core   Relational data access

  AI API                  Python + FastAPI        Processing endpoints
                                                  and health

  Image processing        OpenCV + NumPy          Image analysis and
                                                  geometry

  OCR                     PaddleOCR               Printed/handwritten
                                                  text extraction where
                                                  supported

  ML framework later      PyTorch                 Future learned matching
                                                  models

  Database                PostgreSQL              Persistent relational
                                                  metadata

  Queue/cache             Redis                   Background job queue
                                                  and transient state

  Worker                  Python worker using RQ  Long-running AI
                          or Celery               processing

  Object storage          MinIO / S3-compatible   Original images and
                          storage                 derived artifacts

  Local deployment        Docker Compose          Development environment
  -----------------------------------------------------------------------

## 5.1 Architecture decision

Use a modular .NET backend plus a Python AI service and worker. This is
a small, understandable architecture for Phase 1. Do not introduce
Kubernetes, multiple databases, or many independently deployed services
at the beginning.

# 6. High-Level Architecture

``` text
React + TypeScript Web Client
          |
          v
      .NET 10 API
       /   |    \
      v    v     v
PostgreSQL Object  Redis Queue
             Storage    |
                        v
                 Python Worker
                        |
        +---------------+----------------+
        |               |                |
   Preprocessing    Segmentation      Feature Extraction
        |               |                |
        +---------------+----------------+
                        |
              OCR / Edge / Visual Analysis
                        |
                 Candidate Matching
                        |
                Graph / Global Solver
                        |
             Validation and Confidence
                        |
                 Original Renderer
                        |
                Optional Enhancement
                        |
             Object Storage + Database
                        |
                        v
                 React Result Editor
```

## 6.1 Responsibilities

**React client** - Project and page workflows. - Upload interface. -
Fragment library and segmentation review. - Reconstruction canvas and
manual correction. - Job progress and result preview. - Export controls.

**.NET API** - Authentication and authorization. - Project/page/upload
metadata. - File validation and signed upload/download access. - Job
creation and status endpoints. - Versioning, placements, exports, audit
metadata. - Orchestration between database, storage, Redis, and Python.

**Python AI service** - Image processing and reconstruction
algorithms. - Segmentation and feature extraction. - OCR integration. -
Candidate matching and optimization. - Rendering and validation.

**Python worker** - Consumes queued job IDs. - Reads input files from
object storage. - Executes processing stages. - Writes progress,
artifacts, and results. - Handles retries, cancellation, and failure
states.

# 7. Image and Reconstruction Principles

## 7.1 Original-pixel preservation

-   Never overwrite the uploaded original.
-   Keep the source file immutable.
-   Store fragment crops and masks as derived artifacts.
-   During reconstruction, transform and composite source fragment
    pixels using masks.
-   Do not use OCR text to redraw the original page.
-   Do not replace handwriting, fonts, diagrams, or images with
    generated approximations.
-   Keep gaps where physical paper is missing.
-   Store transformations and placements so the composition can be
    regenerated.

## 7.2 Enhanced output

Enhancement is a separate derivative. Phase 1 may include traditional
operations: - Background removal or neutral background compositing. -
Lighting correction. - Noise reduction. - Contrast improvement. - Mild
color normalization.

Generative filling of missing regions is later/optional. It must be
opt-in, separately stored, and clearly labeled as AI-generated. It must
never replace the original-pixel output.

## 7.3 Uncertainty

Every candidate match and placement should carry a confidence score and
evidence metadata. Low-confidence placements should be flagged for
review rather than silently treated as certain. A missing fragment
should be represented as a missing region, not fabricated content.

# 8. Phase 1 Scope and Delivery Strategy

## 8.1 Phase 1A --- Foundation

-   Create repository and project structure.
-   Set up React + TypeScript + Vite.
-   Set up .NET 10 Web API and Swagger.
-   Set up FastAPI health endpoint.
-   Configure PostgreSQL and EF Core.
-   Configure Redis.
-   Configure MinIO/S3-compatible storage.
-   Add Docker Compose.
-   Configure environment variables and local secrets.
-   Implement project and page creation.
-   Implement upload and metadata persistence.
-   Implement asynchronous job creation/status.

## 8.2 Phase 1B --- First reconstruction prototype

-   Image loading and validation.
-   Image quality assessment.
-   Perspective correction where appropriate.
-   Combined-image segmentation.
-   Contour detection and fragment extraction.
-   Masks, crops, IDs, and metadata.
-   Straight/irregular edge classification.
-   Initial OCR.
-   Geometry, edge, and visual features.
-   Basic candidate filtering and pair scoring.
-   Initial layout solver.
-   Original-pixel rendering.
-   Overlap/gap/unplaced validation.
-   Preview, manual correction, and export.

## 8.3 Explicitly defer

-   Custom Siamese CNN training.
-   Advanced transformer-based reconstruction.
-   Production optimization for 500+ arbitrary pieces.
-   Automatic multi-page clustering.
-   Generative missing-content fill.
-   Advanced GPU tuning.
-   Enterprise tenancy, billing, and advanced admin features.

## 8.4 Recommended first vertical slice

Before building every screen, prove the core technical assumption using
5--10 fragments:

1.  Load original fragment images.
2.  Detect/extract pieces.
3.  Analyze edge and content features.
4.  Calculate likely relationships.
5.  Estimate positions and rotations.
6.  Render a page while preserving original pixels.
7.  Compare against the known original.

If this does not work on controlled examples, improve the algorithm
before expanding the product surface.

# 9. Database Design

## 9.1 Entity relationship overview

``` text
Users
  |
  +---- Projects
           |
           +---- DocumentPages
           |       |
           |       +---- Fragments
           |       |       |
           |       |       +---- FragmentFeatures
           |       |
           |       +---- ReconstructionJobs
           |               |
           |               +---- CandidateMatches
           |               |
           |               +---- ReconstructionVersions
           |                         |
           |                         +---- FragmentPlacements
           |
           +---- Uploads
           |       |
           |       +---- Fragments (source upload reference)
           |
           +---- ExportedFiles
```

## 9.2 Tables

### users

-   id UUID primary key
-   email unique
-   password_hash
-   display_name
-   created_at
-   updated_at

### projects

-   id UUID primary key
-   user_id foreign key
-   name
-   description nullable
-   input_mode: individual, combined, mixed
-   output_mode: original, enhanced, both
-   page_mode: single, multiple, both
-   status
-   created_at
-   updated_at

### document_pages

-   id UUID primary key
-   project_id foreign key
-   page_number
-   page_size
-   width
-   height
-   status
-   created_at
-   updated_at

### uploads

-   id UUID primary key
-   project_id foreign key
-   page_id nullable foreign key
-   storage_key
-   original_filename
-   content_type
-   file_size
-   sha256_hash
-   upload_type: individual, combined
-   created_at

### fragments

-   id UUID primary key
-   page_id foreign key
-   upload_id foreign key
-   fragment_code
-   image_storage_key
-   mask_storage_key
-   boundary_json JSONB
-   edge_type: straight, irregular, mixed, unknown
-   width
-   height
-   rotation_hint
-   quality_score
-   detection_status
-   created_at

### fragment_features

-   id UUID primary key
-   fragment_id foreign key
-   ocr_text
-   ocr_data JSONB
-   edge_features JSONB
-   geometry_features JSONB
-   visual_features JSONB
-   feature_version
-   created_at

### reconstruction_jobs

-   id UUID primary key
-   page_id foreign key
-   status: queued, processing, requires_review, completed, failed,
    cancelled
-   progress_percent
-   current_stage
-   config_json JSONB
-   algorithm_version
-   error_code nullable
-   error_message nullable
-   started_at nullable
-   completed_at nullable
-   created_at

### candidate_matches

-   id UUID primary key
-   job_id foreign key
-   fragment_a_id foreign key
-   fragment_b_id foreign key
-   score
-   score_breakdown JSONB
-   transformation_json JSONB
-   status: proposed, accepted, rejected, reviewed
-   created_at

### reconstruction_versions

-   id UUID primary key
-   job_id foreign key
-   version_number
-   original_output_storage_key
-   enhanced_output_storage_key nullable
-   metadata_json JSONB
-   created_at
-   created_by nullable

### fragment_placements

-   id UUID primary key
-   version_id foreign key
-   fragment_id foreign key
-   x
-   y
-   rotation
-   scale
-   confidence
-   is_locked
-   is_verified
-   placement_source: automatic, manual
-   created_at

### exported_files

-   id UUID primary key
-   project_id foreign key
-   version_id foreign key
-   format: png, jpg, pdf
-   output_type: original, enhanced
-   storage_key
-   created_at

## 9.3 SQL starter schema

The following is a starter schema, not a substitute for reviewed EF Core
migrations. Add check constraints, cascade rules, and indexes according
to the final ownership/deletion policy.

``` sql
CREATE EXTENSION IF NOT EXISTS pgcrypto;

CREATE TABLE users (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  email VARCHAR(320) NOT NULL UNIQUE,
  password_hash TEXT NOT NULL,
  display_name VARCHAR(160),
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE projects (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  user_id UUID NOT NULL REFERENCES users(id),
  name VARCHAR(200) NOT NULL,
  description TEXT,
  input_mode VARCHAR(20) NOT NULL,
  output_mode VARCHAR(20) NOT NULL,
  page_mode VARCHAR(20) NOT NULL,
  status VARCHAR(30) NOT NULL DEFAULT 'draft',
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE document_pages (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  project_id UUID NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
  page_number INT NOT NULL,
  page_size VARCHAR(30),
  width INT,
  height INT,
  status VARCHAR(30) NOT NULL DEFAULT 'draft',
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  UNIQUE(project_id, page_number)
);

CREATE TABLE uploads (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  project_id UUID NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
  page_id UUID REFERENCES document_pages(id) ON DELETE SET NULL,
  storage_key TEXT NOT NULL,
  original_filename TEXT NOT NULL,
  content_type VARCHAR(100) NOT NULL,
  file_size BIGINT NOT NULL,
  sha256_hash CHAR(64) NOT NULL,
  upload_type VARCHAR(20) NOT NULL,
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE fragments (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  page_id UUID NOT NULL REFERENCES document_pages(id) ON DELETE CASCADE,
  upload_id UUID NOT NULL REFERENCES uploads(id),
  fragment_code VARCHAR(40) NOT NULL,
  image_storage_key TEXT NOT NULL,
  mask_storage_key TEXT,
  boundary_json JSONB,
  edge_type VARCHAR(20) NOT NULL DEFAULT 'unknown',
  width INT,
  height INT,
  rotation_hint DOUBLE PRECISION,
  quality_score DOUBLE PRECISION,
  detection_status VARCHAR(30) NOT NULL DEFAULT 'detected',
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  UNIQUE(page_id, fragment_code)
);

CREATE TABLE fragment_features (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  fragment_id UUID NOT NULL REFERENCES fragments(id) ON DELETE CASCADE,
  ocr_text TEXT,
  ocr_data JSONB,
  edge_features JSONB,
  geometry_features JSONB,
  visual_features JSONB,
  feature_version VARCHAR(40) NOT NULL,
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  UNIQUE(fragment_id, feature_version)
);

CREATE TABLE reconstruction_jobs (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  page_id UUID NOT NULL REFERENCES document_pages(id) ON DELETE CASCADE,
  status VARCHAR(30) NOT NULL DEFAULT 'queued',
  progress_percent SMALLINT NOT NULL DEFAULT 0,
  current_stage VARCHAR(80),
  config_json JSONB NOT NULL DEFAULT '{}'::jsonb,
  algorithm_version VARCHAR(60),
  error_code VARCHAR(80),
  error_message TEXT,
  started_at TIMESTAMPTZ,
  completed_at TIMESTAMPTZ,
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE candidate_matches (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  job_id UUID NOT NULL REFERENCES reconstruction_jobs(id) ON DELETE CASCADE,
  fragment_a_id UUID NOT NULL REFERENCES fragments(id),
  fragment_b_id UUID NOT NULL REFERENCES fragments(id),
  score DOUBLE PRECISION NOT NULL,
  score_breakdown JSONB NOT NULL DEFAULT '{}'::jsonb,
  transformation_json JSONB,
  status VARCHAR(20) NOT NULL DEFAULT 'proposed',
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  CHECK (fragment_a_id <> fragment_b_id)
);

CREATE TABLE reconstruction_versions (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  job_id UUID NOT NULL REFERENCES reconstruction_jobs(id) ON DELETE CASCADE,
  version_number INT NOT NULL,
  original_output_storage_key TEXT,
  enhanced_output_storage_key TEXT,
  metadata_json JSONB NOT NULL DEFAULT '{}'::jsonb,
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  created_by UUID REFERENCES users(id),
  UNIQUE(job_id, version_number)
);

CREATE TABLE fragment_placements (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  version_id UUID NOT NULL REFERENCES reconstruction_versions(id) ON DELETE CASCADE,
  fragment_id UUID NOT NULL REFERENCES fragments(id),
  x DOUBLE PRECISION NOT NULL,
  y DOUBLE PRECISION NOT NULL,
  rotation DOUBLE PRECISION NOT NULL DEFAULT 0,
  scale DOUBLE PRECISION NOT NULL DEFAULT 1,
  confidence DOUBLE PRECISION,
  is_locked BOOLEAN NOT NULL DEFAULT FALSE,
  is_verified BOOLEAN NOT NULL DEFAULT FALSE,
  placement_source VARCHAR(20) NOT NULL DEFAULT 'automatic',
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  UNIQUE(version_id, fragment_id)
);

CREATE TABLE exported_files (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  project_id UUID NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
  version_id UUID NOT NULL REFERENCES reconstruction_versions(id),
  format VARCHAR(10) NOT NULL,
  output_type VARCHAR(20) NOT NULL,
  storage_key TEXT NOT NULL,
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX ix_projects_user_id ON projects(user_id);
CREATE INDEX ix_pages_project_id ON document_pages(project_id);
CREATE INDEX ix_fragments_page_id ON fragments(page_id);
CREATE INDEX ix_features_fragment_id ON fragment_features(fragment_id);
CREATE INDEX ix_jobs_page_status ON reconstruction_jobs(page_id, status);
CREATE INDEX ix_matches_job_score ON candidate_matches(job_id, score DESC);
CREATE INDEX ix_placements_version ON fragment_placements(version_id);
CREATE INDEX ix_uploads_project_hash ON uploads(project_id, sha256_hash);
```

## 9.4 Database implementation rules

-   Use UUID identifiers across service boundaries.
-   Use EF Core migrations for schema changes.
-   Store structured, evolving feature payloads in JSONB, but keep
    frequently queried fields as typed columns.
-   Store image bytes in object storage, not PostgreSQL.
-   Store object keys, not public permanent URLs.
-   Enforce project ownership on every API operation.
-   Treat reconstruction versions as immutable. A manual edit creates a
    new version.
-   Keep algorithm version and configuration for reproducibility.
-   Decide and test deletion/cascade behavior before production.
-   Add indexes based on query plans and real workloads.

# 10. .NET API Specification

Base path: `/api/v1`

## 10.1 Project endpoints

  -------------------------------------------------------------------------
  Method                  Endpoint                  Purpose
  ----------------------- ------------------------- -----------------------
  POST                    `/projects`               Create project

  GET                     `/projects`               List current user's
                                                    projects

  GET                     `/projects/{projectId}`   Get project details

  PATCH                   `/projects/{projectId}`   Update project metadata

  DELETE                  `/projects/{projectId}`   Delete project and
                                                    associated assets per
                                                    retention policy
  -------------------------------------------------------------------------

### Create project request

``` json
{
  "name": "My Document Reconstruction",
  "description": "Optional project notes",
  "inputMode": "mixed",
  "outputMode": "both",
  "pageMode": "both",
  "pageSize": "A4",
  "contentTypes": ["text", "handwriting", "tables", "images", "diagrams"]
}
```

Response should include project ID, created timestamp, and initial
status.

## 10.2 Page endpoints

  -------------------------------------------------------------------------------
  Method                  Endpoint                        Purpose
  ----------------------- ------------------------------- -----------------------
  POST                    `/projects/{projectId}/pages`   Create a page

  GET                     `/projects/{projectId}/pages`   List pages

  GET                     `/pages/{pageId}`               Get page details

  PATCH                   `/pages/{pageId}`               Update page metadata

  DELETE                  `/pages/{pageId}`               Delete page subject to
                                                          ownership and job rules
  -------------------------------------------------------------------------------

Page number must be unique within a project. A project can contain one
or many pages.

## 10.3 Upload endpoints

  ---------------------------------------------------------------------------------
  Method                  Endpoint                          Purpose
  ----------------------- --------------------------------- -----------------------
  POST                    `/projects/{projectId}/uploads`   Upload one or more
                                                            files

  GET                     `/uploads/{uploadId}`             Get upload
                                                            status/metadata

  DELETE                  `/uploads/{uploadId}`             Delete upload and
                                                            derived assets
                                                            according to policy
  ---------------------------------------------------------------------------------

Upload is multipart/form-data. Fields: - `files`: one or more image
files. - `uploadType`: `individual`, `combined`, or `mixed` as
appropriate to the request. - `pageId`: optional page assignment. -
Optional client-provided checksum/idempotency key.

Validate extension, actual decoded format, MIME type, file size, pixel
dimensions, and image integrity. Do not trust the filename or client
MIME type.

## 10.4 Segmentation and fragment endpoints

  ------------------------------------------------------------------------------
  Method                  Endpoint                      Purpose
  ----------------------- ----------------------------- ------------------------
  POST                    `/pages/{pageId}/detect`      Start
                                                        segmentation/detection
                                                        job

  GET                     `/pages/{pageId}/fragments`   List fragments

  GET                     `/fragments/{fragmentId}`     Fragment details

  PATCH                   `/fragments/{fragmentId}`     Correct fragment
                                                        metadata or segmentation

  DELETE                  `/fragments/{fragmentId}`     Remove a fragment with
                                                        audit/version handling
  ------------------------------------------------------------------------------

### Detection request

``` json
{
  "segmentationMode": "automatic",
  "removeBackground": true,
  "detectOverlappingPieces": true,
  "minimumFragmentArea": 500,
  "qualityCheck": true
}
```

The `minimumFragmentArea` unit and defaults must be documented
consistently (for example, source-image pixels after normalization).
Overlapping pieces may require manual correction; do not assume every
combined photograph can be segmented perfectly.

## 10.5 Reconstruction endpoints

  ------------------------------------------------------------------------------------
  Method                  Endpoint                             Purpose
  ----------------------- ------------------------------------ -----------------------
  POST                    `/pages/{pageId}/reconstruct`        Queue reconstruction

  GET                     `/jobs/{jobId}`                      Job status and progress

  POST                    `/jobs/{jobId}/cancel`               Request cancellation

  GET                     `/jobs/{jobId}/matches`              Ranked candidate
                                                               matches

  GET                     `/versions/{versionId}`              Get reconstruction
                                                               version

  PATCH                   `/versions/{versionId}/placements`   Submit manual placement
                                                               changes

  POST                    `/versions/{versionId}/confirm`      Mark reviewed/confirmed
  ------------------------------------------------------------------------------------

### Reconstruction request

``` json
{
  "matchingMode": "hybrid",
  "ocrEnabled": true,
  "preserveOriginalPixels": true,
  "allowRotation": true,
  "maximumFragments": 500,
  "pageSize": "A4",
  "optimizationLevel": "balanced"
}
```

`maximumFragments` is a safety/configuration ceiling, not a promise that
the solver can reliably solve that many arbitrary fragments. Validate
actual capacity through benchmarks.

### Job status response

``` json
{
  "jobId": "uuid",
  "status": "processing",
  "progressPercent": 42,
  "currentStage": "candidate_matching",
  "message": "Comparing candidate fragment relationships",
  "createdAt": "ISO-8601",
  "startedAt": "ISO-8601",
  "completedAt": null
}
```

Allowed statuses: - `queued` - `processing` - `requires_review` -
`completed` - `failed` - `cancelled`

## 10.6 Placement update contract

``` json
{
  "changes": [
    {
      "fragmentId": "uuid",
      "x": 120.5,
      "y": 240.0,
      "rotation": 90,
      "scale": 1.0,
      "isLocked": true,
      "isVerified": true
    }
  ],
  "createNewVersion": true
}
```

Response should identify the newly created version. Manual changes must
not overwrite an earlier version. Support undo/redo by creating version
history or a well-defined command history.

## 10.7 Enhancement and export endpoints

  ---------------------------------------------------------------------------------
  Method                  Endpoint                          Purpose
  ----------------------- --------------------------------- -----------------------
  POST                    `/versions/{versionId}/enhance`   Create separate
                                                            enhanced derivative

  POST                    `/versions/{versionId}/export`    Create export

  GET                     `/exports/{exportId}`             Export
                                                            metadata/download
                                                            authorization
  ---------------------------------------------------------------------------------

### Enhancement request

``` json
{
  "removeBackground": true,
  "correctLighting": true,
  "reduceNoise": true,
  "improveContrast": true,
  "fillMissingRegions": false
}
```

Generative fill must remain false by default and may be unavailable in
Phase 1.

### Export request

``` json
{
  "format": "pdf",
  "outputType": "original",
  "includeReviewAnnotations": false
}
```

Formats: `png`, `jpg`, `pdf`. Output types: `original`, `enhanced`.

## 10.8 API standards

-   JWT authentication.
-   Resource ownership checks for every
    project/page/upload/fragment/job/version/export.
-   DTOs; never serialize database entities directly.
-   Pagination and filtering on list endpoints.
-   Idempotency keys for upload/job creation where appropriate.
-   Standard error envelope with stable error codes.
-   Signed, short-lived object-storage URLs.
-   Never expose storage credentials or internal filesystem paths.
-   Use cancellation tokens and timeouts.
-   Validate all request fields and enforce server-side limits.
-   Version API contracts and document them in Swagger/OpenAPI.

# 11. Python AI Service and Worker

## 11.1 Suggested directory structure

``` text
ai-service/
  app/
    main.py
    config.py
    api/
      health.py
      processing.py
      segmentation.py
      reconstruction.py
    workers/
      job_worker.py
      task_dispatcher.py
    preprocessing/
      image_loader.py
      image_quality.py
      perspective.py
      background_removal.py
    segmentation/
      combined_image.py
      contour_detection.py
      fragment_extraction.py
      mask_generation.py
    feature_extraction/
      geometry.py
      edge_features.py
      visual_features.py
      texture.py
    ocr/
      paddle_engine.py
      text_detection.py
      text_alignment.py
    matching/
      candidate_filter.py
      edge_matching.py
      pixel_matching.py
      content_matching.py
      scoring.py
    optimization/
      graph_builder.py
      initial_solver.py
      global_solver.py
    reconstruction/
      placement.py
      canvas.py
      renderer.py
    validation/
      overlap_detection.py
      gap_detection.py
      confidence.py
    models/
      fragment.py
      candidate.py
      reconstruction.py
  tests/
  requirements.txt
  Dockerfile
```

## 11.2 Module responsibilities

  -----------------------------------------------------------------------
  Module                              Responsibility
  ----------------------------------- -----------------------------------
  image_loader.py                     Decode, normalize, validate,
                                      preserve source metadata

  image_quality.py                    Blur, exposure, resolution, glare,
                                      and quality checks

  perspective.py                      Estimate/correct perspective when
                                      the source is a photographed page

  background_removal.py               Estimate paper/background
                                      separation

  combined_image.py                   Prepare combined photo for
                                      segmentation

  contour_detection.py                Detect candidate piece boundaries

  fragment_extraction.py              Crop fragments and maintain source
                                      coordinate mapping

  mask_generation.py                  Generate per-fragment masks

  geometry.py                         Area, perimeter, centroid,
                                      dimensions, contour descriptors

  edge_features.py                    Straightness, curvature, edge
                                      profile, local color/texture

  visual_features.py                  Color histograms, local
                                      descriptors, image embeddings later

  texture.py                          Surface and print/texture
                                      descriptors

  paddle_engine.py                    OCR engine wrapper

  text_detection.py                   Text regions and OCR metadata

  text_alignment.py                   Text direction/baseline clues where
                                      useful

  candidate_filter.py                 Reduce possible pairs before
                                      expensive comparison

  edge_matching.py                    Compare complementary boundary
                                      profiles

  pixel_matching.py                   Evaluate seam continuity after
                                      candidate transforms

  content_matching.py                 Evaluate visual/text/diagram
                                      continuity

  scoring.py                          Normalize and combine evidence

  graph_builder.py                    Build fragment relationship graph

  initial_solver.py                   Construct an initial layout

  global_solver.py                    Refine layout under global
                                      consistency constraints

  placement.py                        Store/apply transformations

  canvas.py                           Allocate output coordinate system

  renderer.py                         Composite original fragment pixels
                                      with masks

  overlap_detection.py                Detect impossible/unintended
                                      overlaps

  gap_detection.py                    Detect gaps and missing regions

  confidence.py                       Calculate confidence and review
                                      flags
  -----------------------------------------------------------------------

## 11.3 Core data models

``` python
from dataclasses import dataclass
from typing import Optional, Any

@dataclass
class Fragment:
    fragment_id: str
    image_path: str
    mask_path: Optional[str]
    width: int
    height: int
    contour: Any
    edge_type: str
    ocr_text: Optional[str]
    quality_score: float

@dataclass
class CandidateMatch:
    fragment_a_id: str
    fragment_b_id: str
    edge_a: str
    edge_b: str
    geometric_score: float
    visual_score: float
    text_score: float
    edge_score: float
    total_score: float
    relative_rotation: float
    relative_translation: tuple[float, float]
```

These are illustrative data classes. Production models should also carry
coordinate-frame definitions, mask references, feature/model versions,
score availability, and diagnostic evidence.

# 12. Image Processing Pipeline

## 12.1 Stage 1 --- Input validation

-   Decode with a trusted image library.
-   Verify image dimensions and pixel count.
-   Reject unsupported, corrupt, or suspicious files.
-   Normalize EXIF orientation while retaining original metadata.
-   Record color mode, resolution, and checksum.
-   Preserve the untouched source object.

## 12.2 Stage 2 --- Quality analysis

Measure: - Resolution and effective fragment size. - Blur/sharpness. -
Exposure and contrast. - Glare and shadows. - Background uniformity. -
Perspective distortion. - Occlusion and overlapping paper pieces.

Warn the user if image quality is likely to reduce reconstruction
accuracy. Do not silently discard low-quality inputs.

## 12.3 Stage 3 --- Perspective and background preparation

-   Detect the main capture plane when possible.
-   Estimate page/photo perspective.
-   Apply perspective correction only to a derived working image.
-   Estimate paper/background separation using color and texture cues.
-   Retain a mapping from working-image coordinates back to source
    coordinates.
-   Avoid destructive background removal on the preserved original.

## 12.4 Stage 4 --- Combined-image segmentation

Baseline approach: 1. Convert to suitable color spaces (for example, HSV
and Lab). 2. Estimate background color/texture. 3. Create foreground
masks using thresholding and/or segmentation. 4. Apply carefully
selected morphology to clean noise. 5. Find external contours and
connected components. 6. Filter tiny noise using area and shape
criteria. 7. Split touching/overlapping components only when evidence
supports a split. 8. Generate masks and cropped fragment images. 9. Map
crop coordinates back to the source. 10. Show segmentation preview for
user correction.

No single thresholding approach works for every lighting/background/cut
pattern. Design the segmentation interface so algorithms can be replaced
and users can correct masks.

## 12.5 Stage 5 --- Fragment IDs and metadata

Assign stable human-readable codes such as `P01-F0001`. Store: -
Database UUID. - Project/page ID. - Source upload ID. - Fragment code. -
Source coordinates. - Crop dimensions. - Mask and crop object keys. -
Boundary/contour data. - Edge classification. - Quality score. -
Detection method/version.

IDs should remain stable unless the user explicitly replaces/re-segments
the fragment set. When segmentation changes, maintain lineage/version
metadata.

# 13. Feature Extraction and OCR

## 13.1 Geometry features

-   Area and perimeter.
-   Bounding rectangle.
-   Centroid.
-   Aspect ratio.
-   Convex hull and solidity.
-   Contour curvature.
-   Principal orientation.
-   Approximate straight-edge segments.
-   Irregular boundary profiles.
-   Corner/vertex candidates.

## 13.2 Edge features

For each candidate boundary segment: - Length. - Local tangent
direction. - Curvature profile. - Boundary displacement/profile. - Color
statistics near the edge. - Texture/gradient continuity. - Edge type and
confidence.

Straight edges should be evaluated with geometric alignment and content
continuity; shape alone is not sufficient. Irregular edges may provide
complementary geometric profiles, but torn edges are not always exact
mathematical complements due to missing fibers, blur, and segmentation
error.

## 13.3 Visual features

Phase 1 baseline: - Color histograms. - Local gradient/orientation
descriptors. - Texture descriptors. - Local keypoints/descriptors where
appropriate. - Pixel continuity after a candidate transform.

Later: - Learned image embeddings. - Siamese networks or metric-learning
models. - Transformer-based global context models if benchmarks justify
them.

## 13.4 OCR

Use PaddleOCR as the initial OCR integration. Capture: - Recognized
text. - Bounding boxes. - Confidence values. - Text orientation where
available. - Language/script metadata when configured.

OCR is supporting evidence, not ground truth. It may fail on
handwriting, low-resolution photos, rotated fragments, tables, or
damaged text. Use OCR alignment only when confidence and text continuity
are adequate. Never reconstruct original pixels by re-typesetting OCR
text.

# 14. Candidate Matching and Scoring

## 14.1 Matching pipeline

1.  Filter impossible or unlikely pairs using size, shape, edge length,
    and page constraints.
2.  Compare candidate boundary segments.
3.  Estimate relative rotation and translation.
4.  Evaluate pixel/color/gradient continuity around the seam.
5.  Compare OCR/text continuation where available.
6.  Compare visual/diagram/image features.
7.  Combine evidence into a candidate score.
8.  Keep top candidates for each fragment/edge.
9.  Build a graph of candidate relationships.
10. Pass candidates to a global solver.

## 14.2 Initial scoring model

An initial experimental weighted score:

  Signal                  Initial weight
  --------------------- ----------------
  Geometry                          0.30
  Edge compatibility                0.25
  Visual continuity                 0.20
  Text/OCR continuity               0.15
  Color continuity                  0.10

These weights are **unvalidated starting values**, not scientifically
established constants. Normalize every score to a comparable range.
Handle unavailable signals explicitly; do not treat missing OCR as a
zero-quality match or let a missing signal distort the total. Store each
component score and evidence.

A possible normalized score is:

``` text
total_score =
  sum(weight_i * normalized_score_i for available signals)
  / sum(weight_i for available signals)
```

Only use this formula when the availability and reliability of each
signal are accounted for. Calibration must be based on labeled
validation data.

## 14.3 Candidate filtering

Possible filters: - Fragments must belong to the same page. - Reject
self-pairs. - Reject incompatible scale assumptions. - Compare plausible
edge-length ranges. - Consider paper thickness/edge class only as weak
evidence. - Use OCR/text orientation as a clue, not a hard constraint. -
Preserve multiple plausible candidates when confidence is close.

# 15. Global Reconstruction Solver

Pairwise best matches alone are insufficient. The system needs global
consistency.

## 15.1 Graph model

-   Each fragment is a node.
-   Each candidate relationship is an edge.
-   Edge attributes include score, relative rotation, translation, seam
    evidence, and confidence.
-   The solver chooses a set of relationships that forms a coherent page
    layout.

## 15.2 Solver stages

1.  Select high-confidence anchor relationships.
2.  Construct connected components/partial layouts.
3.  Estimate fragment transforms.
4.  Propagate transforms through the relationship graph.
5.  Detect contradictory cycles and incompatible placements.
6.  Refine global coordinates using an optimization objective.
7.  Penalize unintended overlaps and impossible geometry.
8.  Identify disconnected/unplaced fragments.
9.  Identify uncertain seams and likely missing regions.
10. Produce placement confidence and review flags.

## 15.3 Important constraints

-   Avoid duplicate placement of the same fragment.
-   Preserve each fragment's aspect ratio and scale unless scale
    correction is justified.
-   Keep transformations reproducible.
-   Detect cycles whose relative transforms do not agree.
-   Do not force a complete rectangular page if the evidence does not
    support it.
-   Permit partial reconstruction.
-   Separate page boundary estimation from fragment adjacency.
-   Mark ambiguous or disconnected regions for manual review.

## 15.4 Initial solver options

Start with a deterministic baseline: - Candidate graph construction. -
Greedy/high-confidence seed selection. - Transform propagation. - Local
refinement. - Global consistency checks.

Evaluate alternatives such as beam search, branch-and-bound, integer
programming, or factor-graph optimization only after the baseline
dataset shows where it fails. Avoid implementing a complex optimizer
before defining measurable objective functions and ground truth.

# 16. Rendering, Validation, and Output

## 16.1 Original-pixel renderer

-   Determine canvas bounds from placements and page-size constraints.
-   Transform each fragment image and its mask using the selected rigid
    transform.
-   Composite pixels without repainting the content.
-   Maintain alpha/mask behavior and a clear background policy.
-   Preserve source resolution where possible.
-   Record output dimensions, transforms, and source IDs.
-   Store output as a new immutable artifact.

## 16.2 Validation

Run: - Fragment placement completeness. - Duplicate fragment checks. -
Overlap checks. - Seam/gap checks. - Out-of-bounds checks. -
Low-confidence checks. - Missing/unplaced fragment checks. -
Page-size/aspect-ratio sanity checks.

## 16.3 Enhanced renderer

Apply traditional cleanup to a copy: - Lighting normalization. - Noise
reduction. - Contrast improvement. - Background cleanup. - Optional mild
color normalization.

Store it as a separate output. Do not overwrite the original output.

## 16.4 Export

-   PNG: preserve transparency if required.
-   JPG: choose and document background/compression quality.
-   PDF: embed rendered page images at appropriate resolution;
    multi-page projects produce multi-page PDFs.
-   Include optional review annotations only when requested.
-   Export metadata should identify original vs enhanced output and
    version number.

# 17. Background Jobs and Progress

Do not keep an HTTP request open during reconstruction.

## 17.1 Job lifecycle

1.  API validates request and ownership.
2.  API creates job row.
3.  API enqueues a job ID in Redis.
4.  Worker consumes the ID.
5.  Worker retrieves metadata and files from PostgreSQL/object storage.
6.  Worker executes pipeline stages.
7.  Worker updates status/progress/current stage.
8.  Worker stores artifacts and result metadata.
9.  API exposes status and results to the client.

Queue messages should contain identifiers and minimal configuration, not
large image bytes.

## 17.2 Suggested progress allocation

  Stage                      Indicative progress
  ------------------------ ---------------------
  Validation                                  5%
  Preprocessing                              15%
  Detection/segmentation                     20%
  Feature extraction                         15%
  OCR                                        10%
  Candidate matching                         15%
  Reconstruction                             10%
  Validation/rendering                       10%

These are planning estimates. Progress must reflect actual completed
work and should not be artificially simulated.

## 17.3 Reliability

-   Retry transient storage/network errors.
-   Avoid retrying deterministic invalid-input failures.
-   Make worker tasks idempotent.
-   Support cancellation at safe checkpoints.
-   Configure per-stage timeouts and memory limits.
-   Record structured logs and correlation IDs.
-   Avoid logging document text or sensitive image content.
-   Track attempts and failure reasons.
-   Ensure a restarted worker can safely resume or retry a job.

# 18. React Application Specification

## 18.1 Navigation

-   Dashboard
-   My Projects
-   New Reconstruction
-   Processing History
-   Settings

## 18.2 Screen 1 --- Dashboard

Display: - Total projects. - Completed projects. - Processing jobs. -
Failed jobs. - Recent projects. - Create-new-project action. - Recent
job activity.

## 18.3 Screen 2 --- New Project Wizard

Fields: - Project name and optional description. - Input mode:
individual, combined, mixed. - Cut type: straight, irregular/torn,
mixed. - Content types: text, handwriting, tables, images, diagrams,
mixed. - Page mode: single, multiple. - Output mode: original, enhanced,
both. - Page size or custom dimensions.

Validate required fields and explain that multi-page fragments are
explicitly assigned to pages in Phase 1.

## 18.4 Screen 3 --- Upload Workspace

Tabs: - Individual fragments. - Combined photograph. - Mixed uploads.

Features: - Drag-and-drop. - Multi-file selection. - Thumbnail
preview. - Upload progress. - Duplicate detection using checksum. - File
validation and quality warnings. - Page assignment. - Combined-photo
segmentation preview. - Re-run detection. - Manual correction of
masks/splits/merges. - Continue only when the user confirms the fragment
set.

## 18.5 Screen 4 --- Fragment Library

Show: - Fragment ID. - Thumbnail. - Edge type. - Dimensions. - Quality
score. - OCR preview. - Detection/review status.

Filters: - Straight/irregular/mixed. - Low-quality. - Unplaced. - Needs
review. - OCR available/unavailable.

Use thumbnail virtualization and lazy loading. Do not load hundreds of
full-resolution fragment images into the browser at once.

## 18.6 Screen 5 --- Reconstruction Workspace

Layout: - Left: fragment library. - Center: interactive reconstruction
canvas. - Right: properties, candidate matches, confidence, and review
details.

Canvas features: - Zoom and pan. - Fit to screen. - Drag and drop. -
Rotate. - Lock/unlock. - Undo/redo. - Reset to automatic layout. - Save
as new version. - Show/hide fragment boundaries. - Show uncertain
connections. - Show gaps and unplaced fragments. - Display confidence
indicators.

Use React-Konva/Konva.js. Persist changes through versioned placement
APIs.

## 18.7 Screen 6 --- Result Preview

-   Original output tab.
-   Enhanced output tab.
-   Side-by-side comparison if useful.
-   Page navigation for multi-page projects.
-   Export PNG/JPG/PDF.
-   Version history.
-   Review annotations.
-   Clear labels explaining AI-generated/altered areas, if any.

## 18.8 Frontend folder structure

``` text
src/
  app/
    router/
    providers/
  components/
    layout/
    sidebar/
    header/
    upload/
    fragment/
    canvas/
    confidence/
    export/
  pages/
    Dashboard/
    Projects/
    CreateProject/
    UploadWorkspace/
    FragmentLibrary/
    ReconstructionWorkspace/
    ResultPreview/
  features/
    projects/
    uploads/
    segmentation/
    fragments/
    reconstruction/
    exports/
  services/
    apiClient.ts
    projectApi.ts
    uploadApi.ts
    reconstructionApi.ts
  hooks/
  types/
  utils/
```

Use TanStack Query for API state, typed DTOs, reusable upload
components, and centralized API error handling.

# 19. Testing and Benchmark Plan

## 19.1 Dataset strategy

Build a synthetic dataset from known original documents: 1. Start with a
clean source page. 2. Generate straight, irregular, and mixed cut
patterns. 3. Save each fragment mask and crop. 4. Record original
coordinates, rotation, adjacency, and page identity. 5. Generate
controlled variations: perspective, shadows, blur, noise, lighting
changes, and missing pieces. 6. Keep the source document and all its
variants in only one train/validation/test split to prevent data
leakage.

Suggested dataset growth: - Initial proof: 20--50 source pages. -
Expanded validation: 100--500 source pages. - Later model training:
hundreds or thousands of diverse pages, depending on observed
generalization needs.

The earlier suggested 500-document dataset is a later-stage planning
target, not a Phase 1 prerequisite.

## 19.2 Test scenarios

-   10 straight-cut fragments.
-   10 irregular/torn fragments.
-   50 individual fragment photos.
-   One combined photo containing 50 fragments.
-   100 straight-cut fragments.
-   100 irregular fragments.
-   Mixed text and diagram content.
-   Missing fragments.
-   Blurred/low-light images.
-   Two-page project with explicit page assignment.
-   Duplicate uploads.
-   Touching/overlapping fragments in a combined photo.
-   Incorrect or ambiguous segmentation corrected manually.
-   Cancelled and retried jobs.
-   Manual placement, undo, and version creation.
-   Export original and enhanced separately.

## 19.3 Ground truth

For every synthetic sample store: - Original full page. - Fragment
masks. - Fragment IDs. - Original fragment coordinates. - Rotation. -
Adjacency graph. - Page identity. - Missing-piece metadata, if
applicable.

## 19.4 Metrics

-   Segmentation precision, recall, and intersection-over-union.
-   Fragment detection count accuracy.
-   Pairwise matching precision/recall.
-   Top-k matching recall.
-   Adjacency precision.
-   Placement/rotation error.
-   Seam alignment error.
-   Reconstruction pixel/structural similarity metrics.
-   Missing/unplaced fragment detection.
-   Runtime and peak memory.
-   Human review/correction time.

## 19.5 Provisional engineering targets

Targets previously discussed---such as 98%+ detection, 95% top-5 match
recall, 95% adjacency precision, 90% reconstruction success, and 100
fragments under five minutes---are **provisional targets only**. They
are not proven capabilities or guarantees. Define exact dataset, image
quality, hardware, and success criteria before using them as release
gates.

A realistic release strategy is to first achieve repeatable results on
controlled 20--50-piece samples, then expand to 100+ with measured
performance.

# 20. Security, Privacy, and Reliability

-   Use JWT or an established identity provider.
-   Enforce ownership at every resource boundary.
-   Validate actual image decoding, not only extension/MIME.
-   Limit file size, dimensions, total pixels, and file count.
-   Defend against decompression bombs and malformed image files.
-   Reject executable or unsupported content disguised as an image.
-   Keep object storage private.
-   Use short-lived signed URLs.
-   Store secrets in environment variables or .NET user-secrets for
    development.
-   Never commit credentials or API keys.
-   Apply rate limits and request size limits.
-   Isolate workers and apply CPU/memory/time limits.
-   Use parameterized queries/EF Core.
-   Log metadata and job IDs, not private document contents.
-   Define data retention and deletion behavior.
-   Delete originals and derived files consistently when a project is
    deleted, subject to the user's retention policy.
-   Do not send confidential documents to third-party AI providers
    without explicit user consent and an appropriate privacy design.
-   Label generated/modified regions.
-   Back up PostgreSQL and object storage separately.

# 21. Docker Compose and Local Development

Recommended local services: - `frontend` - `backend` - `ai-service` -
`ai-worker` (same AI image, separate command) - `postgres` - `redis` -
`minio`

Illustrative Compose service map:

``` yaml
services:
  frontend:
    build: ./frontend
    ports:
      - "5173:5173"
    depends_on:
      - backend

  backend:
    build: ./backend
    ports:
      - "5000:8080"
    environment:
      ASPNETCORE_URLS: http://+:8080
      ConnectionStrings__Default: Host=postgres;Port=5432;Database=paperrebuild;Username=app;Password=${POSTGRES_PASSWORD}
      Redis__Connection: redis:6379
      Storage__Endpoint: http://minio:9000
    depends_on:
      - postgres
      - redis
      - minio

  ai-service:
    build: ./ai-service
    ports:
      - "8000:8000"
    environment:
      REDIS_URL: redis://redis:6379/0
      STORAGE_ENDPOINT: http://minio:9000
    depends_on:
      - redis
      - minio

  ai-worker:
    build: ./ai-service
    command: python -m app.workers.job_worker
    environment:
      REDIS_URL: redis://redis:6379/0
      STORAGE_ENDPOINT: http://minio:9000
    depends_on:
      - redis
      - minio
      - postgres

  postgres:
    image: postgres:17
    environment:
      POSTGRES_DB: paperrebuild
      POSTGRES_USER: app
      POSTGRES_PASSWORD: ${POSTGRES_PASSWORD}
    volumes:
      - postgres_data:/var/lib/postgresql/data

  redis:
    image: redis:7-alpine
    volumes:
      - redis_data:/data

  minio:
    image: minio/minio
    command: server /data --console-address ":9001"
    ports:
      - "9000:9000"
      - "9001:9001"
    volumes:
      - minio_data:/data

volumes:
  postgres_data:
  redis_data:
  minio_data:
```

This is a development starting point, not production-ready Compose. Add
health checks, restart policies, private networks, persistent storage,
MinIO credentials, bucket initialization, secure secrets, worker
concurrency limits, and explicit service readiness. Do not use default
credentials in a deployed environment.

For Windows development, Docker Desktop and VS Code are suitable. Use a
Command Prompt terminal if PowerShell's `npm.ps1` execution policy
causes problems; `npm.cmd` is an alternative.

# 22. Development Task Breakdown

## 22.1 Foundation

-   [ ] Create Git repository and solution structure.
-   [ ] Create React + TypeScript + Vite frontend.
-   [ ] Add routing, layout, and base component system.
-   [ ] Create .NET 10 Web API.
-   [ ] Enable Swagger/OpenAPI.
-   [ ] Create FastAPI service and health endpoint.
-   [ ] Configure PostgreSQL.
-   [ ] Add EF Core and first migration.
-   [ ] Configure Redis.
-   [ ] Configure MinIO.
-   [ ] Add Python worker service.
-   [ ] Add Docker Compose.
-   [ ] Add `.env.example` and secret-handling documentation.
-   [ ] Add health checks and structured logging.

## 22.2 Backend

-   [ ] Project CRUD.
-   [ ] Page CRUD.
-   [ ] Upload endpoint.
-   [ ] File validation and checksum.
-   [ ] Object-storage integration.
-   [ ] Upload metadata persistence.
-   [ ] Job creation and Redis enqueue.
-   [ ] Job status/progress APIs.
-   [ ] Python service integration.
-   [ ] Fragment list/detail APIs.
-   [ ] Candidate match APIs.
-   [ ] Reconstruction version APIs.
-   [ ] Manual placement update API.
-   [ ] Enhancement/export APIs.
-   [ ] Ownership and authorization tests.

## 22.3 AI preprocessing and segmentation

-   [ ] Image loader and decoder.
-   [ ] Image quality checks.
-   [ ] Perspective correction.
-   [ ] Background estimation.
-   [ ] Combined-image segmentation baseline.
-   [ ] Contour extraction.
-   [ ] Fragment crop extraction.
-   [ ] Mask generation.
-   [ ] Source-coordinate mapping.
-   [ ] Stable fragment IDs.
-   [ ] Straight/irregular edge classification.
-   [ ] Segmentation review artifacts.

## 22.4 AI feature extraction

-   [ ] Geometry descriptors.
-   [ ] Edge descriptors.
-   [ ] Color/visual features.
-   [ ] Texture features.
-   [ ] PaddleOCR integration.
-   [ ] OCR bounding boxes/confidence.
-   [ ] Feature versioning.
-   [ ] Candidate filtering.
-   [ ] Pairwise edge matching.
-   [ ] Pixel continuity matching.
-   [ ] Content/OCR matching.
-   [ ] Score normalization and calibration.

## 22.5 Reconstruction

-   [ ] Candidate graph builder.
-   [ ] Initial layout solver.
-   [ ] Relative transform estimation.
-   [ ] Global consistency refinement.
-   [ ] Contradiction/cycle detection.
-   [ ] Overlap detection.
-   [ ] Gap/missing region detection.
-   [ ] Confidence calculation.
-   [ ] Original-pixel renderer.
-   [ ] Version persistence.
-   [ ] PNG export.
-   [ ] JPG export.
-   [ ] Multi-page PDF export.

## 22.6 Frontend

-   [ ] Dashboard.
-   [ ] Project list.
-   [ ] New project wizard.
-   [ ] Upload workspace.
-   [ ] Segmentation preview/correction.
-   [ ] Fragment library.
-   [ ] Job progress UI.
-   [ ] Reconstruction canvas.
-   [ ] Drag/rotate/lock controls.
-   [ ] Undo/redo.
-   [ ] Confidence and uncertain-match display.
-   [ ] Result preview.
-   [ ] Original/enhanced tabs.
-   [ ] Export controls.
-   [ ] Version history.

## 22.7 Testing and release

-   [ ] Create synthetic dataset and ground truth.
-   [ ] Test straight cuts.
-   [ ] Test irregular cuts.
-   [ ] Test combined-photo segmentation.
-   [ ] Test 20--50 fragment reconstruction.
-   [ ] Benchmark 100 fragments.
-   [ ] Test missing pieces.
-   [ ] Test blur/shadow/perspective.
-   [ ] Test multi-page assignment.
-   [ ] Test upload security.
-   [ ] Test API authorization.
-   [ ] Test worker retries/cancellation.
-   [ ] Test manual editing/version history.
-   [ ] Test PNG/JPG/PDF exports.
-   [ ] Write local setup and deployment documentation.

# 23. Suggested 10-Week Initial Schedule

This is a planning estimate for one developer familiar with React and
.NET, using existing libraries. Actual timing depends heavily on
segmentation and reconstruction performance.

  -----------------------------------------------------------------------
  Week                    Focus                   Deliverable
  ----------------------- ----------------------- -----------------------
  1                       Foundation              React, .NET, FastAPI,
                                                  PostgreSQL, Redis,
                                                  MinIO, Compose

  2                       Project and uploads     Project/page/upload
                                                  APIs and storage

  3                       Preprocessing           Image validation,
                                                  quality, perspective,
                                                  segmentation baseline

  4                       Fragment extraction     Masks, crops, IDs,
                                                  metadata

  5                       OCR/features            PaddleOCR, geometry,
                                                  edge and visual
                                                  features

  6                       Matching                Candidate filtering,
                                                  scoring, pair matching

  7                       Solver                  Initial graph-based
                                                  arrangement and
                                                  validation

  8                       Rendering               Original-pixel
                                                  renderer, result
                                                  preview, exports

  9                       Manual editor           Canvas
                                                  move/rotate/lock,
                                                  versioning

  10                      Testing                 Dataset, benchmarks,
                                                  bug fixes, local
                                                  release
  -----------------------------------------------------------------------

Custom model training and advanced 100+ fragment optimization should
follow after the baseline is measured.

# 24. Acceptance Criteria for Phase 1

Phase 1 is complete when:

1.  A user can create a project and one or more pages.
2.  A user can upload individual and combined images.
3.  The system validates and stores originals safely.
4.  Combined images can be segmented into reviewable fragment
    candidates.
5.  Fragments receive stable IDs and metadata.
6.  Basic geometry and edge features are extracted.
7.  OCR can run and its uncertainty is visible.
8.  The system produces ranked candidate relationships.
9.  The baseline solver can arrange supported controlled examples.
10. The system flags ambiguous, missing, and unplaced regions.
11. The original-pixel renderer creates an output without silently
    inventing content.
12. The user can manually correct placements.
13. Corrections create new versions.
14. The user can preview and export PNG/JPG/PDF.
15. Jobs run asynchronously with meaningful status and failure messages.
16. Automated tests cover core flows and security boundaries.
17. Performance claims are supported by reproducible benchmark results.

# 25. Risks and Mitigations

  -----------------------------------------------------------------------
  Risk                    Why it matters          Mitigation
  ----------------------- ----------------------- -----------------------
  Similar-looking edges   Many fragments may have Use multiple evidence
                          plausible neighbors     types and global
                                                  constraints

  Low-quality photos      Blur, shadows, glare    Quality warnings and
                          reduce evidence         capture guidance

  Touching pieces         Segmentation may merge  Reviewable segmentation
                          pieces                  and manual split/merge

  Missing fragments       Complete page cannot be Preserve gaps; mark
                          recovered from absent   missing areas
                          paper                   

  OCR errors              Handwriting and damaged Treat OCR as weak
                          text are difficult      evidence with
                                                  confidence

  Large search space      Pair comparisons grow   Candidate filtering,
                          rapidly                 top-k retention, graph
                                                  methods

  Ambiguous layouts       Several arrangements    Show alternatives and
                          may be plausible        request review

  Data leakage in ML      Synthetic variants of   Split by source
                          same page can inflate   document
                          scores                  

  Processing cost         High-resolution images  Resize working copies,
                          and many fragments      lazy loading, worker
                          consume memory          limits

  Privacy                 Documents may contain   Private storage,
                          sensitive information   ownership checks,
                                                  retention policy,
                                                  consent
  -----------------------------------------------------------------------

# 26. Antigravity Implementation Instructions

Use this document as the source of truth for building PaperRebuild AI.
Implement incrementally; do not attempt to generate the entire platform
in one step.

## 26.1 Global instructions for Antigravity

-   Inspect the repository before changing files.
-   If a project already exists, preserve its working structure and
    behavior unless a change is explicitly required.
-   Do not invent APIs, credentials, environment values, or external
    service capabilities.
-   Use the technology stack specified in this document unless a
    documented technical blocker requires a change.
-   Keep frontend, .NET API, Python AI service, and worker boundaries
    clear.
-   Use typed DTOs and validation.
-   Keep original uploads immutable.
-   Keep original and enhanced outputs separate.
-   Use asynchronous processing for long-running jobs.
-   Add tests for every major module.
-   Update README and `.env.example`.
-   Do not claim an algorithm works until it has been tested against
    ground truth.
-   Implement one vertical slice at a time and report changed files,
    commands, tests, and known limitations.

## 26.2 Recommended first Antigravity task prompt

``` text
You are working on PaperRebuild AI, an AI-powered paper-fragment reconstruction platform.

First inspect the current repository and report its structure and existing technologies. Do not overwrite or remove existing working code.

Implement Phase 1A foundation only:
1. React + TypeScript + Vite frontend.
2. .NET 10 Web API with Swagger.
3. Python FastAPI service with a health endpoint.
4. PostgreSQL configuration and EF Core setup.
5. Redis configuration.
6. MinIO/S3-compatible object storage configuration.
7. A separate Python background worker using the same AI-service codebase.
8. Docker Compose for local development.
9. Environment-based configuration and an .env.example file.
10. Health checks, basic structured logging, and README setup instructions.

Keep the architecture modular and simple. Do not implement fragment matching, custom AI models, generative fill, or the full reconstruction editor in this task.

Security requirements:
- Never hardcode secrets.
- Do not commit credentials.
- Keep object storage private.
- Use service-to-service configuration through environment variables.
- Do not expose internal storage paths to the browser.

After implementation:
- List all created/modified files.
- Provide exact commands to run each service on Windows.
- Run available builds/tests and report actual results.
- List unresolved issues and assumptions.
- Stop and wait for approval before starting Phase 1B.
```

## 26.3 Recommended next prompts

After Phase 1A is reviewed and working, proceed in this order: 1.
Project/page/upload APIs and object storage. 2.
Upload-to-fragment-detection vertical slice. 3. Segmentation correction
UI. 4. Feature extraction and OCR. 5. Candidate matching and scoring. 6.
Baseline global solver. 7. Original-pixel rendering. 8. Manual
reconstruction editor and versioning. 9. Enhancement and export. 10.
Benchmarking and hardening.

# 27. Open Engineering Decisions to Resolve During Implementation

These are not reasons to block the foundation, but they must be decided
and documented before the related feature is finalized:

-   Authentication provider and account lifecycle.
-   Maximum upload size, pixel dimensions, and per-project file count.
-   Supported image formats and color profiles.
-   Page-size defaults and custom page dimensions.
-   Background color/transparency policy for original output.
-   Coordinate system and transform convention (origin, units, rotation
    direction).
-   Whether fragments may be scaled; default should be no scaling unless
    justified.
-   Exact segmentation correction interaction.
-   OCR languages/scripts required for the target users.
-   Queue choice: RQ for simplicity or Celery for richer task
    orchestration.
-   Object-storage bucket naming, retention, and deletion policy.
-   Whether PDF exports embed raster pages only or later include
    searchable OCR text as a separate layer.
-   Benchmark hardware and release performance thresholds.
-   Privacy and consent rules for any external AI provider.
-   How to represent uncertain/missing regions in the UI and export
    metadata.

# 28. Final Engineering Guidance

The most difficult and highest-risk part of PaperRebuild AI is not the
dashboard or API. It is reliably determining fragment adjacency and
global placement under real-world image noise, irregular tears, missing
pieces, and ambiguous visual evidence.

Build the system around traceable evidence: - Keep every source image. -
Keep every fragment mask and crop. - Keep candidate score breakdowns. -
Keep transformations and confidence. - Keep solver and model versions. -
Keep immutable output versions. - Allow manual correction at every
uncertain stage.

Start with a small, measurable reconstruction prototype. Prove that the
pipeline can reconstruct known 5--10-piece and then 20--50-piece
examples. Only after that should you invest in custom machine learning
or large-scale optimization. The product should be honest about
uncertainty and should never present generated content as recovered
original evidence.
