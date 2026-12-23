import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { RestorationIntelligencePage } from './RestorationIntelligencePage';
import * as projectsApi from '../../services/projectsApi';
import * as reconApi from '../../services/reconstructionApi';
import * as restorationApi from '../../services/restorationContentApi';
import * as fragApi from '../../services/fragmentsApi';

vi.mock('../../services/projectsApi');
vi.mock('../../services/reconstructionApi');
vi.mock('../../services/restorationContentApi');
vi.mock('../../services/fragmentsApi');

describe('RestorationIntelligencePage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(projectsApi.fetchProjectById).mockResolvedValue({
      id: 'p1',
      userId: 'u1',
      name: 'Ledger Archive',
      description: null,
      status: 'Draft',
      inputMode: 'Combined',
      outputMode: 'Both',
      pageMode: 'Single',
      cutType: 'Irregular',
      contentTypes: ['tabular'],
      defaultPageSize: 'A4',
      defaultPageWidth: 2480,
      defaultPageHeight: 3508,
      isArchived: false,
      pageCount: 1,
      createdAt: '2026-12-16T00:00:00Z',
      updatedAt: '2026-12-16T00:00:00Z',
    });
    vi.mocked(projectsApi.fetchProjectPages).mockResolvedValue([
      {
        id: 'pg1',
        projectId: 'p1',
        pageNumber: 1,
        pageSize: 'A4',
        width: 1200,
        height: 1600,
        status: 'Ready',
        createdAt: '2026-12-16T00:00:00Z',
        updatedAt: '2026-12-16T00:00:00Z',
      },
    ]);
    vi.mocked(reconApi.fetchPageReconstructions).mockResolvedValue([
      {
        versionId: 'v1',
        jobId: 'j1',
        pageId: 'pg1',
        versionNumber: 1,
        algorithmVersion: '1.0.0',
        placedCount: 2,
        unplacedCount: 0,
        componentCount: 1,
        contradictionCount: 0,
        globalConsistencyScore: 0.94,
        requiresManualReview: false,
        createdAt: '2026-12-16T00:00:00Z',
        hasOriginalOutput: true,
      },
    ]);
    vi.mocked(reconApi.fetchReconstructionVersion).mockResolvedValue({
      versionId: 'v1',
      jobId: 'j1',
      pageId: 'pg1',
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
        acceptedEdgesUsed: 1,
        rejectedEdgesIgnored: 0,
        placedCount: 2,
        unplacedCount: 0,
        componentCount: 1,
        cycleContradictions: 0,
        overlapConflicts: 0,
        lockedAnchorCount: 0,
        globalConsistencyScore: 0.94,
        meanSeamResidualPx: 0.5,
        requiresManualReview: false,
        notes: [],
      },
      placements: [],
      unplacedFragments: [],
      components: [],
      contradictions: [],
      alternatives: [],
      createdAt: '2026-12-16T00:00:00Z',
    });
    vi.mocked(restorationApi.fetchOcrLanguageEvaluation).mockResolvedValue({
      algorithmVersion: '1.0.0',
      activeBackend: 'paddleocr_onnx_ppocrv4',
      evaluatedScripts: [
        {
          scriptId: 'latin',
          label: 'Latin / English (Printed & Faded)',
          modelSupportStatus: 'supported_measured',
          engineBackend: 'paddleocr_onnx_ppocrv4',
          samplesTested: 2,
          detectionRate: 1.0,
          charAccuracy: 0.95,
          meanConfidence: 0.91,
          latencyMs: 32,
          notes: 'Measured offline.',
        },
      ],
      summaryNotes: ['OCR is advisory'],
      processingMs: 35,
    });
    vi.mocked(restorationApi.analyzePageContentIntelligence).mockResolvedValue({
      algorithmVersion: '1.0.0',
      projectId: 'p1',
      pageId: 'pg1',
      documentTypeSuggestion: {
        suggestedType: 'tabular_ledger',
        confidence: 0.89,
        isAdvisoryOnly: true,
        hardDependency: false,
        scoresByType: { tabular_ledger: 0.89 },
        clues: ['detected_table_grid:3H_2V'],
      },
      tableStructure: {
        hasTableStructure: true,
        horizontalLines: 3,
        verticalLines: 2,
        estimatedRows: 2,
        estimatedCols: 1,
        gridRegularityScore: 0.9,
        continuityVectors: [],
      },
      diagramContinuity: {
        hasDiagramStructure: false,
        strokeDensity: 0.02,
        dominantStrokeOrientationsDeg: [0],
        borderExitStrokes: 1,
        continuityReadinessScore: 0.3,
      },
      degradedRegions: [
        {
          regionId: 'deg-1',
          fragmentId: 'f1',
          fragmentCode: 'F001',
          kind: 'stain_discoloration',
          x: 20,
          y: 30,
          width: 45,
          height: 35,
          severity: 0.6,
          confidence: 0.8,
          requiresReview: true,
          summary: 'Localized discoloration',
        },
      ],
      reviewRecommended: true,
      ocrScriptSummary: { latin: 2 },
      processingMs: 12,
    });
    vi.mocked(restorationApi.applyOptInRestorationDerivative).mockResolvedValue({
      sourceVersionId: 'v1',
      restoredVersion: {
        versionId: 'v2',
        jobId: 'j2',
        pageId: 'pg1',
        versionNumber: 2,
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
          acceptedEdgesUsed: 1,
          rejectedEdgesIgnored: 0,
          placedCount: 2,
          unplacedCount: 0,
          componentCount: 1,
          cycleContradictions: 0,
          overlapConflicts: 0,
          lockedAnchorCount: 0,
          globalConsistencyScore: 0.94,
          meanSeamResidualPx: 0.5,
          requiresManualReview: false,
          notes: [],
        },
        placements: [],
        unplacedFragments: [],
        components: [],
        contradictions: [],
        alternatives: [],
        createdAt: '2026-12-16T00:00:00Z',
      },
      restoration: {
        sourceVersionId: 'v1',
        algorithmVersion: '1.0.0',
        outputLabel: 'Restored derivative (opt-in)',
        restorationOutputStorageKey: 'rest.png',
        restorationMaskStorageKey: 'mask.png',
        sourceOriginalSha256: 'abc',
        restoredSha256: 'def',
        maskSha256: 'ghi',
        explicitConsentRecorded: true,
        preservedOriginalUnmodified: true,
        generatedRegions: [
          {
            regionId: 'rest-1',
            kind: 'stain_normalization',
            x: 20,
            y: 30,
            width: 45,
            height: 35,
            pixelCount: 750,
            confidence: 0.8,
            annotationLabel: 'STAIN NORMALIZED',
          },
        ],
        generatedPixelCount: 750,
        generatedAreaRatio: 0.02,
        settings: {
          enableRestoration: true,
          explicitUserConsent: true,
          restoreMissingGaps: true,
          normalizeStains: true,
          smoothFoldCreases: true,
          recoverFadedText: true,
        },
        processingMs: 18,
      },
    });
    vi.mocked(fragApi.fetchAuthorizedImageBlobUrl).mockResolvedValue('blob:mock-url');
  });

  it('requires explicit consent checkbox before restoration and displays advisory content + OCR evaluation', async () => {
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={qc}>
        <MemoryRouter initialEntries={['/projects/p1/restoration']}>
          <Routes>
            <Route path="/projects/:projectId/restoration" element={<RestorationIntelligencePage />} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>,
    );

    await waitFor(() => {
      expect(screen.getByText(/Latin \/ English/i)).toBeInTheDocument();
    });

    const restoreBtn = screen.getByRole('button', { name: /Create Opt-In Restored Derivative/i });
    expect(restoreBtn).toBeDisabled();

    fireEvent.click(screen.getByRole('button', { name: /Analyze Content & Regions/i }));
    await waitFor(() => {
      expect(screen.getByText('tabular_ledger')).toBeInTheDocument();
      expect(screen.getByText('Advisory Only')).toBeInTheDocument();
    });

    fireEvent.click(screen.getByLabelText(/I explicitly consent/i));
    expect(restoreBtn).not.toBeDisabled();

    fireEvent.click(restoreBtn);
    await waitFor(() => {
      expect(screen.getByText('STAIN NORMALIZED')).toBeInTheDocument();
      expect(screen.getAllByText(/Restored derivative \(opt-in\)/i).length).toBeGreaterThanOrEqual(1);
    });
  });
});
