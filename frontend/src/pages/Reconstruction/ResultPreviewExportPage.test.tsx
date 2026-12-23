import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { ResultPreviewExportPage } from './ResultPreviewExportPage';

const mockFetchProjectById = vi.fn();
const mockFetchProjectPages = vi.fn();
const mockFetchPageReconstructions = vi.fn();
const mockFetchReconstructionVersion = vi.fn();
const mockFetchAssemblySteps = vi.fn();
const mockFetchAssemblyStepImageUrl = vi.fn();
const mockFetchAuthorizedImageBlobUrl = vi.fn();
const mockEnhanceReconstructionVersion = vi.fn();
const mockCreateProjectExport = vi.fn();
const mockFetchProjectExports = vi.fn();
const mockRetryProjectExport = vi.fn();
const mockDownloadAuthorizedExportFile = vi.fn();
// Ollama (Option 2) mocks disabled for now:
// const mockFetchLocalLlmStatus = vi.fn();
// const mockRecoverPageText = vi.fn();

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
  fetchAssemblySteps: (...args: unknown[]) => mockFetchAssemblySteps(...args),
  fetchAssemblyStepImageUrl: (...args: unknown[]) => mockFetchAssemblyStepImageUrl(...args),
}));

vi.mock('../../services/enhancementExportApi', () => ({
  enhanceReconstructionVersion: (...args: unknown[]) => mockEnhanceReconstructionVersion(...args),
  createProjectExport: (...args: unknown[]) => mockCreateProjectExport(...args),
  fetchProjectExports: (...args: unknown[]) => mockFetchProjectExports(...args),
  retryProjectExport: (...args: unknown[]) => mockRetryProjectExport(...args),
  downloadAuthorizedExportFile: (...args: unknown[]) => mockDownloadAuthorizedExportFile(...args),
}));

// Ollama (Option 2) module mock disabled for now:
// vi.mock('../../services/documentIntelligenceApi', () => ({
//   fetchLocalLlmStatus: (...args: unknown[]) => mockFetchLocalLlmStatus(...args),
//   recoverPageText: (...args: unknown[]) => mockRecoverPageText(...args),
// }));

function renderExportPage() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={['/projects/proj-1/export']}>
        <Routes>
          <Route path="/projects/:projectId/export" element={<ResultPreviewExportPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe('ResultPreviewExportPage', () => {
  const baseRenderReport = {
    versionId: 'ver-p1-v1',
    renderVersion: '1.0.0',
    outputLabel: 'Original reconstruction',
    outputStorageKey: 'renders/proj-1/page-1/v1.png',
    outputSha256: 'origsha256p1',
    canvasWidth: 800,
    canvasHeight: 1100,
    renderedFragments: 2,
    interpolation: 'bilinear',
    overlaps: [],
    overlapErrorRatio: 0,
    gapRatio: 0.12,
    lowConfidencePlacements: [],
    qualityStatus: 'Pass',
    requiresManualReview: false,
    warnings: [],
    provenance: [],
    processingMs: 18,
  };

  const versionP1V1 = {
    versionId: 'ver-p1-v1',
    jobId: 'job-1',
    pageId: 'page-1',
    versionNumber: 1,
    algorithmVersion: '1.0.0',
    canvasBounds: {
      minX: 0,
      minY: 0,
      maxX: 800,
      maxY: 1100,
      width: 800,
      height: 1100,
      inferredFromPageSettings: false,
      targetPageWidth: 800,
      targetPageHeight: 1100,
      exceedsPageBounds: false,
    },
    diagnostics: {
      nodesTotal: 2,
      edgesTotal: 1,
      acceptedEdgesUsed: 1,
      rejectedEdgesIgnored: 0,
      placedCount: 2,
      unplacedCount: 0,
      componentCount: 1,
      cycleContradictions: 0,
      overlapConflicts: 0,
      lockedAnchorCount: 0,
      globalConsistencyScore: 0.94,
      meanSeamResidualPx: 0.8,
      requiresManualReview: false,
      notes: [],
    },
    placements: [],
    unplacedFragments: [],
    contradictions: [],
    components: [],
    alternatives: [],
    render: baseRenderReport,
    enhancement: null,
    createdAt: new Date().toISOString(),
  };

  beforeEach(() => {
    vi.clearAllMocks();

    mockFetchProjectById.mockResolvedValue({
      id: 'proj-1',
      name: 'Historic Ledger',
      documentType: 'Book',
      languageHint: 'en',
      status: 'Created',
      pageCount: 2,
      createdAt: new Date().toISOString(),
    });

    mockFetchProjectPages.mockResolvedValue([
      { id: 'page-1', projectId: 'proj-1', pageNumber: 1, pageSize: 'A4' },
      { id: 'page-2', projectId: 'proj-1', pageNumber: 2, pageSize: 'A4' },
    ]);

    mockFetchPageReconstructions.mockImplementation((pageId: string) => {
      if (pageId === 'page-2') {
        return Promise.resolve([
          {
            versionId: 'ver-p2-v1',
            jobId: 'job-p2',
            pageId: 'page-2',
            versionNumber: 1,
            algorithmVersion: '1.0.0',
            placedCount: 2,
            unplacedCount: 0,
            componentCount: 1,
            contradictionCount: 0,
            globalConsistencyScore: 0.9,
            requiresManualReview: false,
            createdAt: new Date().toISOString(),
            hasOriginalOutput: true,
            hasEnhancedOutput: false,
            hasAiFillOutput: false,
          },
        ]);
      }
      return Promise.resolve([
        {
          versionId: 'ver-p1-v1',
          jobId: 'job-1',
          pageId: 'page-1',
          versionNumber: 1,
          algorithmVersion: '1.0.0',
          placedCount: 2,
          unplacedCount: 0,
          componentCount: 1,
          contradictionCount: 0,
          globalConsistencyScore: 0.94,
          requiresManualReview: false,
          createdAt: new Date().toISOString(),
          hasOriginalOutput: true,
          hasEnhancedOutput: false,
          hasAiFillOutput: false,
        },
      ]);
    });

    mockFetchReconstructionVersion.mockResolvedValue(versionP1V1);
    mockFetchAssemblySteps.mockResolvedValue([
      {
        stepIndex: 0,
        stage: 'clusters_initial',
        title: 'Initial 2 Piece Clusters',
        description: 'Detected 2 connected piece groups.',
        imageStorageKey: 'renders/proj-1/page-1/assembly_steps/step_00.png',
        metrics: { cluster_count: 2, fragment_count: 4 },
      },
      {
        stepIndex: 1,
        stage: 'final_seamless',
        title: 'Final Seamless Page',
        description: 'Final upright tone-harmonized page image.',
        imageStorageKey: 'renders/proj-1/page-1/assembly_steps/step_01.png',
        metrics: { cluster_count: 1 },
      },
    ]);
    mockFetchAssemblyStepImageUrl.mockImplementation((_vid: string, idx: number) =>
      Promise.resolve(`blob:mock-step-${idx}`),
    );
    mockFetchProjectExports.mockResolvedValue([]);
    mockFetchAuthorizedImageBlobUrl.mockImplementation((path: string) => Promise.resolve(`blob:mock${path}`));
    mockDownloadAuthorizedExportFile.mockResolvedValue(undefined);
    // Ollama (Option 2) mocks disabled for now:
    /*
    mockFetchLocalLlmStatus.mockResolvedValue({
      available: true,
      modelReady: true,
      baseUrl: 'http://host.docker.internal:11434',
      configuredModel: 'qwen2.5vl:3b',
      installedModels: ['qwen2.5vl:3b'],
      setupHint: 'Ready offline',
    });
    mockRecoverPageText.mockResolvedValue({
      available: true,
      modelUsed: 'qwen2.5vl:3b',
      originalOcrText: 'Search Ro',
      recoveredText: 'Search Ro[utes]',
      changes: [
        {
          originalSnippet: 'Search Ro',
          suggestedText: 'Search Ro[utes]',
          reason: 'torn edge',
          confidence: 'high',
        },
      ],
      disclaimer: 'AI-suggested transcript — not original verified text.',
      originalPixelsModified: false,
      errorMessage: null,
      processingMs: 120,
    });
    */
  });

  it('defaults opt-in AI fill to false, creates separate Enhanced derivative, and creates opt-in AI fill derivative when enabled', async () => {
    const enhancementNoAi = {
      sourceVersionId: 'ver-p1-v1',
      enhancementVersion: '1.0.0',
      outputLabel: 'Enhanced derivative',
      enhancedOutputStorageKey: 'renders/proj-1/page-1/v2-enhanced.png',
      sourceOriginalSha256: 'origsha256p1',
      enhancedSha256: 'enhsha256v2',
      aiFillEnabled: false,
      aiFillOutputLabel: null,
      aiFillOutputStorageKey: null,
      aiFillSha256: null,
      generatedRegions: [],
      generatedPixelCount: 0,
      generatedAreaRatio: 0,
      settings: {
        lightingNormalization: true,
        backgroundCleanup: true,
        denoiseStrength: 0.35,
        contrastGain: 1.15,
        colorNormalization: true,
        sharpenAmount: 0.25,
        enableAiFill: false,
      },
      processingMs: 32,
    };

    const versionP1V2 = {
      ...versionP1V1,
      versionId: 'ver-p1-v2',
      versionNumber: 2,
      enhancement: enhancementNoAi,
    };

    mockEnhanceReconstructionVersion.mockResolvedValueOnce({
      sourceVersionId: 'ver-p1-v1',
      enhancedVersion: versionP1V2,
      enhancement: enhancementNoAi,
    });

    renderExportPage();

    await waitFor(() => {
      expect(screen.getByRole('button', { name: /Generate Enhanced Derivative/i })).not.toBeDisabled();
    });

    const aiFillCheckbox = screen.getByLabelText(/Opt-in: Generate labeled AI gap fill derivative/i) as HTMLInputElement;
    expect(aiFillCheckbox.checked).toBe(false);

    // 1. Generate default Enhanced derivative (AI fill strictly OFF)
    mockFetchReconstructionVersion.mockResolvedValue(versionP1V2);
    fireEvent.click(screen.getByRole('button', { name: /Generate Enhanced Derivative/i }));

    await waitFor(() => {
      expect(mockEnhanceReconstructionVersion).toHaveBeenCalledWith(
        'ver-p1-v1',
        expect.objectContaining({ enableAiFill: false }),
      );
    });

    await waitFor(() => {
      expect(screen.getByText(/Authoritative Label: Enhanced derivative/)).toBeInTheDocument();
    });

    // Check AI fill tab explicitly states it is OFF by default
    fireEvent.click(screen.getByRole('button', { name: 'AI-generated fill derivative' }));
    await waitFor(() => {
      expect(screen.getByText(/Opt-in AI Fill is OFF by default/i)).toBeInTheDocument();
    });

    // 2. Enable opt-in AI fill and generate separate annotated AI fill derivative
    const enhancementWithAi = {
      ...enhancementNoAi,
      aiFillEnabled: true,
      aiFillOutputLabel: 'AI-generated fill derivative',
      aiFillOutputStorageKey: 'renders/proj-1/page-1/v3-aifill.png',
      aiFillSha256: 'aifillsha256v3',
      generatedRegions: [{ x: 120, y: 80, width: 64, height: 40, pixelCount: 2560 }],
      generatedPixelCount: 2560,
      generatedAreaRatio: 0.0029,
      settings: { ...enhancementNoAi.settings, enableAiFill: true },
    };

    const versionP1V3 = {
      ...versionP1V1,
      versionId: 'ver-p1-v3',
      versionNumber: 3,
      enhancement: enhancementWithAi,
    };

    mockFetchReconstructionVersion.mockResolvedValue(versionP1V3);
    mockEnhanceReconstructionVersion.mockResolvedValueOnce({
      sourceVersionId: 'ver-p1-v2',
      enhancedVersion: versionP1V3,
      enhancement: enhancementWithAi,
    });

    fireEvent.click(aiFillCheckbox);
    expect(aiFillCheckbox.checked).toBe(true);
    fireEvent.click(screen.getByRole('button', { name: /Generate Enhanced Derivative/i }));

    await waitFor(() => {
      expect(mockEnhanceReconstructionVersion).toHaveBeenLastCalledWith(
        'ver-p1-v2',
        expect.objectContaining({ enableAiFill: true }),
      );
    });

    await waitFor(() => {
      expect(screen.getByText(/Generated regions: 1 \(2,560 synthesized pixels\)/)).toBeInTheDocument();
    });
  });

  it('supports deterministic multi-page PDF ordering, export generation, retry, and authorized download', async () => {
    const exportedRecord = {
      id: 'exp-1',
      projectId: 'proj-1',
      versionId: 'ver-p2-v1',
      jobId: 'job-exp-1',
      format: 'Pdf' as const,
      outputType: 'Original' as const,
      outputLabel: 'Original reconstruction',
      status: 'Completed',
      progressPercent: 100,
      fileName: 'export-original-2pages.pdf',
      contentType: 'application/pdf',
      fileSizeBytes: 18432,
      sha256Hash: 'abcdef1234567890',
      pageCount: 2,
      pages: [
        {
          pageId: 'page-2',
          pageNumber: 2,
          versionId: 'ver-p2-v1',
          versionNumber: 1,
          outputLabel: 'Original reconstruction',
          sourceImageSha256: 'sha2',
          renderedWidth: 800,
          renderedHeight: 1100,
        },
        {
          pageId: 'page-1',
          pageNumber: 1,
          versionId: 'ver-p1-v1',
          versionNumber: 1,
          outputLabel: 'Original reconstruction',
          sourceImageSha256: 'sha1',
          renderedWidth: 800,
          renderedHeight: 1100,
        },
      ],
      errorMessage: null,
      createdAt: new Date().toISOString(),
    };

    mockCreateProjectExport.mockResolvedValueOnce(exportedRecord);
    mockFetchProjectExports
      .mockResolvedValueOnce([])
      .mockResolvedValue([exportedRecord]);
    mockRetryProjectExport.mockResolvedValueOnce(exportedRecord);

    renderExportPage();

    await waitFor(() => {
      expect(screen.getByText(/Deterministic Multi-Page PDF Order/i)).toBeInTheDocument();
    });

    // Move Page 2 above Page 1 via the Move up buttons (2nd "Move up" button belongs to Page 2)
    const moveUpButtons = screen.getAllByTitle('Move up');
    fireEvent.click(moveUpButtons[1]);

    fireEvent.click(screen.getByRole('button', { name: /Export PDF \(Original\)/i }));

    await waitFor(() => {
      expect(mockCreateProjectExport).toHaveBeenCalledWith(
        'proj-1',
        expect.objectContaining({
          format: 'Pdf',
          outputType: 'Original',
          pageVersionIds: ['ver-p2-v1', 'ver-p1-v1'],
        }),
      );
    });

    await waitFor(() => {
      expect(screen.getByText('export-original-2pages.pdf')).toBeInTheDocument();
    });

    fireEvent.click(screen.getByRole('button', { name: /Retry/i }));
    await waitFor(() => {
      expect(mockRetryProjectExport).toHaveBeenCalledWith('exp-1');
    });

    fireEvent.click(screen.getByRole('button', { name: /Download/i }));
    await waitFor(() => {
      expect(mockDownloadAuthorizedExportFile).toHaveBeenCalledWith('exp-1', 'export-original-2pages.pdf');
    });

    fireEvent.click(screen.getByRole('button', { name: /Seamless Clean Result/i }));
    expect(await screen.findByText(/Seamless Clean Result \(Refined Joints/i)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Assembly Steps/i }));
    expect((await screen.findAllByText(/Initial 2 Piece Clusters/i)).length).toBeGreaterThanOrEqual(1);
    fireEvent.click(screen.getByRole('button', { name: /Next step/i }));
    expect((await screen.findAllByText(/Final Seamless Page/i)).length).toBeGreaterThanOrEqual(1);
  });

  it('shows ruled-line restoration toggle under opt-in AI fill', async () => {
    renderExportPage();

    const aiFillToggle = await screen.findByLabelText(/Opt-in: Generate labeled AI gap fill derivative/i);
    fireEvent.click(aiFillToggle);
    expect(screen.getByLabelText(/Restore ruled lines across narrow seam gaps/i)).toBeChecked();
    expect(screen.getByLabelText(/Blend subtle paper grain inside filled gaps/i)).toBeChecked();

    // Ollama (Option 2) assertions disabled for now — uncomment to re-enable:
    /*
    await waitFor(() => {
      expect(screen.getByText(/Ready offline with/i)).toBeInTheDocument();
    });
    const suggestBtn = screen.getByRole('button', { name: /Suggest Missing Text/i });
    await waitFor(() => {
      expect(suggestBtn).toBeEnabled();
    });
    fireEvent.click(suggestBtn);
    await waitFor(() => {
      expect(mockRecoverPageText).toHaveBeenCalledWith('proj-1', 'page-1', 'ver-p1-v1');
    });
    expect(await screen.findByText(/AI-SUGGESTED — REVIEW REQUIRED/i)).toBeInTheDocument();
    expect(screen.getAllByText(/Search Ro\[utes\]/i).length).toBeGreaterThanOrEqual(1);
    */
  });
});
