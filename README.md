# PaperRebuild AI

End-to-end document reconstruction system built with React, ASP.NET Core, FastAPI, OpenCV, RapidOCR, PostgreSQL, MinIO & Redis. Handles arbitrary N fragments with adaptive Beam Search, Union-Find, 2-opt repair, seamless compositing, live SSE streaming, and multi-format export.

> **PaperRebuild AI** turns scattered, rotated, or torn paper fragments back into a clean, readable page—preserving every original pixel with verifiable provenance while showing you how the system puts each piece together in real time.

## Key Features

- **Flexible Multi-Mode Uploads:** Upload one combined photograph containing multiple fragments, individual fragment photos, or a mix of both.
- **Automated Segmentation & Cutout Isolation:** Detects and separates paper pieces (including touching fragments via geodesic watershed checks) with clean alpha masks.
- **Multi-Signal Pairwise Matching:** Combines torn-edge contour geometry, across-corner sub-curve matching, seam-strip LAB paper tone, ruled-line phase alignment, ink/stroke continuity, enhanced handwriting OCR (RapidOCR), and offline split-word/language matching.
- **Adaptive `N`-Piece Global Solver (`v2.0.0`):** Dynamically scales across any fragment count with zero hardcoded piece limits:
  - `N <= 1`: direct placement
  - `2 <= N <= 12`: wide **Beam Search (`w=8`) + Rigid Union-Find (`RigidDSU`)**
  - `13 <= N <= 50`: focused **Beam Search (`w=4`) + Rigid Union-Find**
  - `N > 50`: **Kruskal DSU** fast path with spatial hashing & time budget
  - **2-opt detach-and-reinsert repair**, damped Gauss-Seidel loop refinement, and unified global energy scoring (coverage, seam confidence, rectangularity, cycle support, rotation coherence, and conflict penalties).
- **Live Assembly Visibility & Replay:**
  - Real-time **Server-Sent Events (SSE)** progress streaming across `preprocess → segment → features_ocr → matching → solve → render_and_blend`.
  - Interactive **Assembly Steps** replay viewer (Play / Pause / Back / Next / speed selector / timeline scrubber / per-step metrics).
- **Seamless Blending & Immutable Evidence:** Produces both an untouched **Original reconstruction** (with pixel provenance & SHA-256 checksums) and a **Seamless Clean Result** derivative with exposure harmonization, opt-in enhancement, and opt-in OpenCV ruled-line & paper-grain restoration.
- **Manual Editor & Multi-Format Export:** Drag/rotate/lock pieces, review alternatives, compare versions, and export PNG, JPG, or ordered multi-page PDF.

## Tech Stack

| Layer | Technologies |
|---|---|
| **Frontend** | React, TypeScript, Vite, Tailwind CSS, TanStack Query, Vitest |
| **Backend API** | .NET 10 (ASP.NET Core Web API, EF Core, JWT Auth, SSE streaming) |
| **AI Service & Worker** | Python 3.12, FastAPI, OpenCV, Shapely, RapidOCR (ONNX Runtime), Pillow |
| **Infrastructure** | PostgreSQL 17, Redis 7, MinIO (private S3-compatible storage), Docker Compose |

## Repository Structure

```text
.
├── frontend/          # React + TypeScript + Vite web workspace
├── backend/           # .NET 10 modular Web API (Api, Application, Domain, Infrastructure, Tests)
├── ai-service/        # Python FastAPI CV/OCR/Solver service & Redis worker
├── contracts/         # OpenAPI and event contract definitions
├── deploy/            # Production deployment configs
├── docs/              # Architecture, API & operations docs
├── scripts/           # Helper automation scripts
├── docker-compose.yml
├── docker-compose.prod.yml
├── .env.example
└── .env.production.example
```

## Quick Start (Docker Compose)

1. **Copy the environment template** and set local passwords (never commit `.env`):

```powershell
Copy-Item .env.example .env
```

Replace `POSTGRES_PASSWORD`, `MINIO_ROOT_USER` (≥ 3 chars), `MINIO_ROOT_PASSWORD` (≥ 8 chars), and `JWT_SIGNING_KEY` (≥ 32 chars) in `.env`.

2. **Build and launch the full stack:**

```powershell
docker compose up -d --build
```

3. **Open & verify services:**

- **Frontend Workspace:** http://localhost:5177
- **.NET 10 API Swagger UI:** http://localhost:5000/swagger
- **.NET 10 API Readiness:** http://localhost:5000/health/ready
- **Python AI Service Readiness:** http://localhost:8000/health/ready
- **MinIO Console:** http://localhost:9001

4. **Stop the stack:**

```powershell
docker compose down
```

## Running Tests Locally

### Python AI Service
```powershell
Set-Location ai-service
python -m venv .venv
.\.venv\Scripts\Activate.ps1
pip install -r requirements.txt
python -m pytest -v --ignore=tests/test_large_scale.py tests
```

### .NET 10 Backend
```powershell
dotnet test backend/PaperRebuild.Tests/PaperRebuild.Tests.csproj
```

### React Frontend
```powershell
Set-Location frontend
npm install
npm test -- --run
```

## Security Notes

- Original uploads and derived artifacts live in a private MinIO bucket (`paperrebuild-private`) with anonymous access disabled.
- All credentials, signing keys, and connection strings are injected via environment variables (`.env` is gitignored).
- Authenticated SSE streaming uses `fetch` + `ReadableStream` with standard `Authorization: Bearer` headers (never tokens in URL query parameters).
- Internal storage endpoints and raw credentials are never exposed to the browser.
