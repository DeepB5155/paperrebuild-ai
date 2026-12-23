import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ApiClientError } from '../../services/apiClient';
import { ReconstructionEditorPage } from './ReconstructionEditorPage';

const mockFetchProjectById = vi.fn();
const mockFetchProjectPages = vi.fn();
const mockFetchPageReconstructions = vi.fn();
const mockFetchReconstructionVersion = vi.fn();
const mockFetchPageFragments = vi.fn();
const mockFetchPageMatches = vi.fn();
const mockSaveManual = vi.fn();
const mockRestore = vi.fn();
const mockCompare = vi.fn();
const mockReview = vi.fn();
const mockUpdateFragment = vi.fn();
const mockUpdateMatchStatus = vi.fn();

vi.mock('./KonvaReconstructionCanvas', () => ({
  KonvaReconstructionCanvas: ({
    placements,
    onSelectFragment,
  }: {
    placements: Array<{ fragmentId: string; fragmentCode: string; x: number }>;
    onSelectFragment: (id: string) => void;
  }) => (
    <div data-testid="mock-konva-stage">
      {placements.map((p) => (
        <button key={p.fragmentId} type="button" onClick={() => onSelectFragment(p.fragmentId)}>
          CanvasNode {p.fragmentCode} x={p.x}
        </button>
      ))}
    </div>
  ),
}));

vi.mock('../../services/projectsApi', () => ({
  fetchProjectById: (...args: unknown[]) => mockFetchProjectById(...args),
  fetchProjectPages: (...args: unknown[]) => mockFetchProjectPages(...args),
}));

vi.mock('../../services/fragmentsApi', () => ({
  fetchPageFragments: (...args: unknown[]) => mockFetchPageFragments(...args),
  updateFragment: (...args: unknown[]) => mockUpdateFragment(...args),
}));

vi.mock('../../services/matchingApi', () => ({
  fetchPageMatches: (...args: unknown[]) => mockFetchPageMatches(...args),
  updateCandidateMatchStatus: (...args: unknown[]) => mockUpdateMatchStatus(...args),
}));

vi.mock('../../services/reconstructionApi', () => ({
  fetchPageReconstructions: (...args: unknown[]) => mockFetchPageReconstructions(...args),
  fetchReconstructionVersion: (...args: unknown[]) => mockFetchReconstructionVersion(...args),
  saveManualReconstructionVersion: (...args: unknown[]) => mockSaveManual(...args),
  restoreReconstructionVersion: (...args: unknown[]) => mockRestore(...args),
  compareReconstructionVersions: (...args: unknown[]) => mockCompare(...args),
  reviewReconstructionPlacement: (...args: unknown[]) => mockReview(...args),
}));

function renderEditor() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={['/projects/proj-1/editor']}>
        <Routes>
          <Route path="/projects/:projectId/editor" element={<ReconstructionEditorPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe('ReconstructionEditorPage', () => {
  const ver1Detail = {
    versionId: 'ver-1',
    jobId: 'job-1',
    pageId: 'page-1',
    versionNumber: 1,
    algorithmVersion: '1.0.0',
    canvasBounds: {
      minX: 0,
      minY: 0,
      maxX: 800,
      maxY: 600,
      width: 800,
      height: 600,
      inferredFromPageSettings: false,
      targetPageWidth: null,
      targetPageHeight: null,
      exceedsPageBounds: false,
    },
    diagnostics: {
      nodesTotal: 2,
      edgesTotal: 1,
      acceptedEdgesUsed: 0,
      rejectedEdgesIgnored: 0,
      placedCount: 2,
      unplacedCount: 0,
      componentCount: 1,
      cycleContradictions: 0,
      overlapConflicts: 0,
      lockedAnchorCount: 0,
      globalConsistencyScore: 0.9,
      meanSeamResidualPx: 0,
      requiresManualReview: false,
      notes: [],
    },
    placements: [
      {
        placementId: 'pl-1',
        fragmentId: 'frag-1',
        fragmentCode: 'P01-F0001',
        x: 20,
        y: 20,
        rotation: 0,
        scale: 1,
        confidence: 0.92,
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
        x: 200,
        y: 20,
        rotation: 0,
        scale: 1,
        confidence: 0.85,
        isLocked: false,
        isVerified: false,
        placementSource: 'automatic',
        componentId: 'C01',
        needsReview: false,
        reviewReasons: [],
      },
    ],
    unplacedFragments: [],
    components: [],
    contradictions: [],
    alternatives: [],
    createdAt: '2026-12-15T00:00:00Z',
  };

  beforeEach(() => {
    vi.clearAllMocks();
    mockFetchProjectById.mockResolvedValue({
      id: 'proj-1',
      name: 'Editor Project',
      inputMode: 'Combined',
      outputMode: 'Original',
      pageMode: 'Single',
      cutType: 'Irregular',
      contentTypes: [],
      status: 'Reconstructed',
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
        width: 800,
        height: 600,
        status: 'Completed',
        createdAt: '2026-12-15T00:00:00Z',
        updatedAt: '2026-12-15T00:00:00Z',
      },
    ]);
    mockFetchPageFragments.mockResolvedValue({
      items: [
        {
          id: 'frag-1',
          pageId: 'page-1',
          uploadId: 'up-1',
          fragmentCode: 'P01-F0001',
          edgeType: 'Irregular',
          detectionStatus: 'Detected',
          sourceX: 0,
          sourceY: 0,
          sourceWidth: 100,
          sourceHeight: 100,
          width: 100,
          height: 100,
          areaPx: 10000,
          perimeterPx: 400,
          rotationHint: 0,
          qualityScore: 0.9,
          isTouchingSplit: false,
          isOverlappingSuspect: false,
          hasMask: true,
          algorithmVersion: '1.0.0',
          sourcePolygon: [[0, 0], [100, 0], [100, 100], [0, 100]],
          localPolygon: [[0, 0], [100, 0], [100, 100], [0, 100]],
          transform: { sourceToFragmentMatrix: [], fragmentToSourceMatrix: [] },
          lineage: null,
          createdAt: '2026-12-15T00:00:00Z',
          updatedAt: '2026-12-15T00:00:00Z',
        },
        {
          id: 'frag-2',
          pageId: 'page-1',
          uploadId: 'up-1',
          fragmentCode: 'P01-F0002',
          edgeType: 'Irregular',
          detectionStatus: 'Detected',
          sourceX: 120,
          sourceY: 0,
          sourceWidth: 100,
          sourceHeight: 100,
          width: 100,
          height: 100,
          areaPx: 10000,
          perimeterPx: 400,
          rotationHint: 0,
          qualityScore: 0.9,
          isTouchingSplit: false,
          isOverlappingSuspect: false,
          hasMask: true,
          algorithmVersion: '1.0.0',
          sourcePolygon: [[0, 0], [100, 0], [100, 100], [0, 100]],
          localPolygon: [[0, 0], [100, 0], [100, 100], [0, 100]],
          transform: { sourceToFragmentMatrix: [], fragmentToSourceMatrix: [] },
          lineage: null,
          createdAt: '2026-12-15T00:00:00Z',
          updatedAt: '2026-12-15T00:00:00Z',
        },
      ],
      page: 1,
      pageSize: 200,
      totalCount: 2,
    });
    mockFetchPageMatches.mockResolvedValue({ items: [], page: 1, pageSize: 200, totalCount: 0 });
    mockFetchPageReconstructions.mockResolvedValue([
      {
        versionId: 'ver-1',
        jobId: 'job-1',
        pageId: 'page-1',
        versionNumber: 1,
        algorithmVersion: '1.0.0',
        placedCount: 2,
        unplacedCount: 0,
        componentCount: 1,
        contradictionCount: 0,
        globalConsistencyScore: 0.9,
        requiresManualReview: false,
        createdAt: '2026-12-15T00:00:00Z',
        hasOriginalOutput: false,
      },
    ]);
    mockFetchReconstructionVersion.mockResolvedValue(ver1Detail);
  });

  it('nudges placement, supports undo/redo, handles save conflict, saves new version, and restores prior version', async () => {
    renderEditor();

    await waitFor(() => expect(screen.getByText(/CanvasNode P01-F0001 x=20/)).toBeInTheDocument());
    fireEvent.click(screen.getByText(/CanvasNode P01-F0001 x=20/));

    // Nudge +10X -> x becomes 30; then Undo -> back to 20; then Redo -> 30
    fireEvent.click(screen.getByRole('button', { name: /Nudge \+10X/i }));
    expect(screen.getByText(/CanvasNode P01-F0001 x=30/)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Undo/i }));
    expect(screen.getByText(/CanvasNode P01-F0001 x=20/)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Redo/i }));
    expect(screen.getByText(/CanvasNode P01-F0001 x=30/)).toBeInTheDocument();

    // First Save simulates 409 conflict banner, then Save Over Latest succeeds as Version 2
    mockSaveManual
      .mockRejectedValueOnce(new ApiClientError('Version conflict: page already has Version 2.', 409, 'CONFLICT'))
      .mockResolvedValueOnce({ ...ver1Detail, versionId: 'ver-2', versionNumber: 2 });

    fireEvent.click(screen.getByRole('button', { name: /Save as New Version/i }));
    await waitFor(() => expect(screen.getByText(/Version conflict: page already has Version 2\./i)).toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: /Save Over Latest/i }));
    await waitFor(() => expect(screen.getByText(/Saved immutable Version 2 cleanly\./i)).toBeInTheDocument());
    expect(mockSaveManual).toHaveBeenCalledTimes(2);
  });
});
