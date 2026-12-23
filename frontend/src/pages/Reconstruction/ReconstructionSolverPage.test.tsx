import { describe, expect, it, vi, beforeEach } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ReconstructionSolverPage } from './ReconstructionSolverPage';

const mockFetchProjectById = vi.fn();
const mockFetchProjectPages = vi.fn();
const mockFetchPageReconstructions = vi.fn();
const mockFetchReconstructionVersion = vi.fn();
const mockSolvePageReconstruction = vi.fn();
const mockApplyAlternativeLayout = vi.fn();
const mockRenderOriginalComposite = vi.fn();
const mockFetchAuthorizedImageBlobUrl = vi.fn();

vi.mock('../../services/projectsApi', () => ({
  fetchProjectById: (...args: unknown[]) => mockFetchProjectById(...args),
  fetchProjectPages: (...args: unknown[]) => mockFetchProjectPages(...args),
}));

vi.mock('../../services/fragmentsApi', () => ({
  fetchAuthorizedImageBlobUrl: (...args: unknown[]) => mockFetchAuthorizedImageBlobUrl(...args),
}));

vi.mock('../../services/reconstructionApi', () => ({
  fetchPageReconstructions: (...args: unknown[]) => mockFetchPageReconstructions(...args),
  fetchReconstructionVersion: (...args: unknown[]) => mockFetchReconstructionVersion(...args),
  solvePageReconstruction: (...args: unknown[]) => mockSolvePageReconstruction(...args),
  applyAlternativeLayout: (...args: unknown[]) => mockApplyAlternativeLayout(...args),
  renderOriginalComposite: (...args: unknown[]) => mockRenderOriginalComposite(...args),
}));

function renderSolverPage() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={['/projects/proj-1/reconstruct']}>
        <Routes>
          <Route path="/projects/:projectId/reconstruct" element={<ReconstructionSolverPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe('ReconstructionSolverPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockFetchProjectById.mockResolvedValue({
      id: 'proj-1',
      name: 'Global Solver Project',
      inputMode: 'Combined',
      outputMode: 'Both',
      pageMode: 'Single',
      cutType: 'Irregular',
      contentTypes: [],
      status: 'Processing',
      isArchived: false,
      pageCount: 1,
      createdAt: '2026-12-15T00:00:00Z',
      updatedAt: '2026-12-15T00:00:00Z',
    });
    mockFetchProjectPages.mockResolvedValue([
      {
        id: 'page-1',
        projectId: 'proj-1',
        pageNumber: 1,
        pageSize: 'A4',
        width: 2480,
        height: 3508,
        status: 'Processing',
        createdAt: '2026-12-15T00:00:00Z',
        updatedAt: '2026-12-15T00:00:00Z',
      },
    ]);
    mockFetchPageReconstructions.mockResolvedValue([]);
    mockFetchAuthorizedImageBlobUrl.mockResolvedValue('blob:mock-render-image');
  });

  it('runs global solver, renders SVG layout + diagnostics + contradictions + unplaced, and saves alternative version', async () => {
    const solvedV1 = {
      versionId: 'ver-1',
      jobId: 'job-1',
      pageId: 'page-1',
      versionNumber: 1,
      algorithmVersion: '1.0.0',
      canvasBounds: {
        minX: 0,
        minY: 0,
        maxX: 2480,
        maxY: 3508,
        width: 2480,
        height: 3508,
        inferredFromPageSettings: true,
        targetPageWidth: 2480,
        targetPageHeight: 3508,
        exceedsPageBounds: false,
      },
      diagnostics: {
        nodesTotal: 3,
        edgesTotal: 2,
        acceptedEdgesUsed: 1,
        rejectedEdgesIgnored: 0,
        placedCount: 2,
        unplacedCount: 1,
        componentCount: 1,
        cycleContradictions: 1,
        overlapConflicts: 0,
        lockedAnchorCount: 0,
        globalConsistencyScore: 0.78,
        meanSeamResidualPx: 1.4,
        requiresManualReview: true,
        notes: ['unplaced_fragments:1_retained_for_review'],
      },
      placements: [
        {
          placementId: 'pl-1',
          fragmentId: 'frag-1',
          fragmentCode: 'P01-F0001',
          x: 24,
          y: 24,
          rotation: 0,
          scale: 1,
          confidence: 0.91,
          isLocked: false,
          isVerified: false,
          placementSource: 'automatic',
          componentId: 'C01',
          needsReview: false,
          reviewReasons: [],
        },
        {
          placementId: 'pl-2',
          fragmentId: 'frag-2',
          fragmentCode: 'P01-F0002',
          x: 224,
          y: 24,
          rotation: 0,
          scale: 1,
          confidence: 0.88,
          isLocked: false,
          isVerified: false,
          placementSource: 'automatic',
          componentId: 'C01',
          needsReview: true,
          reviewReasons: ['cycle_closure_mismatch:m-bad'],
        },
      ],
      unplacedFragments: [
        {
          fragmentId: 'frag-3',
          fragmentCode: 'P01-F0003',
          reason: 'no_viable_candidates',
          bestCandidateScore: 0.14,
          candidateMatchIds: ['m-weak'],
        },
      ],
      components: [],
      contradictions: [
        {
          kind: 'cycle_closure_mismatch',
          severity: 'warning',
          fragmentIds: ['frag-1', 'frag-2'],
          matchIds: ['m-bad'],
          translationErrorPx: 41.2,
          rotationErrorDeg: 14.0,
          overlapRatio: null,
          resolutionAction: 'ignored_conflicting_cycle_edge',
          details: 'Cycle closure exceeded tolerance.',
        },
      ],
      alternatives: [
        {
          layoutIndex: 0,
          placedCount: 2,
          unplacedCount: 1,
          globalScore: 0.78,
          contradictionCount: 1,
          reason: 'Primary solve',
          placements: [
            {
              placementId: 'pl-1',
              fragmentId: 'frag-1',
              fragmentCode: 'P01-F0001',
              x: 24,
              y: 24,
              rotation: 0,
              scale: 1,
              confidence: 0.91,
              isLocked: false,
              isVerified: false,
              placementSource: 'automatic',
              componentId: 'C01',
              needsReview: false,
              reviewReasons: [],
            },
          ],
          unplacedFragments: [
            {
              fragmentId: 'frag-3',
              fragmentCode: 'P01-F0003',
              reason: 'no_viable_candidates',
              bestCandidateScore: 0.14,
              candidateMatchIds: ['m-weak'],
            },
          ],
          canvasBounds: {
            minX: 0,
            minY: 0,
            maxX: 2480,
            maxY: 3508,
            width: 2480,
            height: 3508,
            inferredFromPageSettings: true,
            targetPageWidth: 2480,
            targetPageHeight: 3508,
            exceedsPageBounds: false,
          },
        },
        {
          layoutIndex: 1,
          placedCount: 1,
          unplacedCount: 2,
          globalScore: 0.65,
          contradictionCount: 0,
          reason: 'Alternative excluding contested edge',
          placements: [
            {
              placementId: null,
              fragmentId: 'frag-1',
              fragmentCode: 'P01-F0001',
              x: 24,
              y: 24,
              rotation: 0,
              scale: 1,
              confidence: 0.91,
              isLocked: false,
              isVerified: false,
              placementSource: 'automatic',
              componentId: 'C01',
              needsReview: false,
              reviewReasons: [],
            },
          ],
          unplacedFragments: [],
          canvasBounds: {
            minX: 0,
            minY: 0,
            maxX: 2480,
            maxY: 3508,
            width: 2480,
            height: 3508,
            inferredFromPageSettings: true,
            targetPageWidth: 2480,
            targetPageHeight: 3508,
            exceedsPageBounds: false,
          },
        },
      ],
      createdAt: '2026-12-15T00:00:00Z',
    };

    mockSolvePageReconstruction.mockResolvedValue(solvedV1);
    mockFetchReconstructionVersion.mockResolvedValue(solvedV1);
    mockApplyAlternativeLayout.mockResolvedValue({
      ...solvedV1,
      versionId: 'ver-2',
      versionNumber: 2,
    });
    const renderPayload = {
      sourceVersionId: 'ver-2',
      rendererVersion: '1.0.0',
      coordinateConvention: 'top_left_origin',
      renderScale: 1,
      canvasWidth: 640,
      canvasHeight: 480,
      originalOutputStorageKey: 'k/orig.png',
      previewOutputStorageKey: 'k/prev.png',
      outputSha256: 'abc123def4567890abc123def4567890',
      previewSha256: 'def456',
      validationReport: {
        isValid: true,
        hasDuplicates: false,
        duplicateFragmentIds: [],
        overlapPixelCount: 0,
        overlapAreaRatio: 0,
        overlapConflicts: [],
        outOfBoundsFragmentIds: [],
        outOfBoundsPixelCount: 0,
        disconnectedComponentCount: 1,
        unplacedFragmentCount: 0,
        lowConfidenceFragmentIds: [],
        visibleFragmentPixels: 18500,
        missingGapPixels: 5000,
        missingGapRatio: 0.21,
        checks: [
          {
            checkName: 'pixel_provenance',
            passed: true,
            severity: 'info',
            count: 18500,
            details: 'All 18500 visible pixels traced cleanly.',
          },
        ],
      },
      fragmentProvenance: [],
      pixelProvenanceSummary: {
        totalVisiblePixels: 18500,
        traceablePixels: 18500,
        untraceablePixels: 0,
        uniqueSourceUploads: ['up-1'],
        uniqueSourceChecksums: ['sha-up-1'],
        interpolation: 'nearest',
      },
      processingMs: 12.3,
    };
    const renderedV3 = {
      ...solvedV1,
      versionId: 'ver-3',
      versionNumber: 3,
      render: renderPayload,
    };
    mockRenderOriginalComposite.mockResolvedValue({
      sourceVersionId: 'ver-2',
      renderedVersion: renderedV3,
      render: renderPayload,
    });
    mockFetchReconstructionVersion.mockImplementation((vid: string) =>
      Promise.resolve(vid === 'ver-3' ? renderedV3 : solvedV1),
    );

    renderSolverPage();

    await waitFor(() => expect(screen.getByRole('button', { name: /Run Global Solver/i })).not.toBeDisabled());
    fireEvent.click(screen.getByRole('button', { name: /Run Global Solver/i }));

    await waitFor(() => expect(screen.getByText(/Version 1 solved/i)).toBeInTheDocument());
    expect(screen.getByRole('img', { name: /Global fragment layout map/i })).toBeInTheDocument();
    expect(screen.getByText(/Contradictions Detected \(1\)/i)).toBeInTheDocument();
    expect(screen.getByText(/P01-F0003/)).toBeInTheDocument();
    expect(screen.getByText(/Reason: no_viable_candidates/i)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Layout #2/i }));
    fireEvent.click(screen.getByRole('button', { name: /Save as New Version/i }));

    await waitFor(() => expect(mockApplyAlternativeLayout).toHaveBeenCalledWith('ver-1', { layoutIndex: 1 }));
    expect(screen.getByText(/Saved alternative layout as immutable Version 2/i)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Render Original Composite/i }));
    await waitFor(() => expect(mockRenderOriginalComposite).toHaveBeenCalledWith('ver-2'));
    await waitFor(() => expect(screen.getByText(/Validation & Pixel Provenance/i)).toBeInTheDocument());
    expect(screen.getByText(/Valid Composite/i)).toBeInTheDocument();
    expect(screen.getByRole('img', { name: /Original pixel composite v3/i })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Diagnostics Preview PNG/i }));
    await waitFor(() => expect(screen.getByRole('img', { name: /Diagnostics preview v3/i })).toBeInTheDocument());
  });
});
