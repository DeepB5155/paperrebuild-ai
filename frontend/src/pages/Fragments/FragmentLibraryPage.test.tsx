import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { FragmentLibraryPage } from './FragmentLibraryPage';
import * as projectsApi from '../../services/projectsApi';
import * as fragmentsApi from '../../services/fragmentsApi';

describe('FragmentLibraryPage', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    vi.stubGlobal('URL', {
      ...URL,
      createObjectURL: vi.fn(() => 'blob:mock-fragment'),
      revokeObjectURL: vi.fn(),
    });
    vi.spyOn(projectsApi, 'fetchProjectById').mockResolvedValue({
      id: 'proj-1',
      userId: 'u1',
      name: 'OCR Project',
      description: null,
      inputMode: 'Individual',
      outputMode: 'Both',
      pageMode: 'Single',
      cutType: 'Straight',
      contentTypes: ['text'],
      defaultPageSize: 'A4',
      defaultPageWidth: 2480,
      defaultPageHeight: 3508,
      status: 'Processing',
      isArchived: false,
      pageCount: 1,
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
    });
    vi.spyOn(projectsApi, 'fetchProjectPages').mockResolvedValue([
      {
        id: 'page-1',
        projectId: 'proj-1',
        pageNumber: 1,
        pageSize: 'A4',
        width: 2480,
        height: 3508,
        status: 'Ready',
        createdAt: new Date().toISOString(),
        updatedAt: new Date().toISOString(),
      },
    ]);
    vi.spyOn(fragmentsApi, 'fetchAuthorizedImageBlobUrl').mockResolvedValue('blob:mock-fragment');
  });

  it('extracts page features, shows OCR preview, and opens debug inspector', async () => {
    vi.spyOn(fragmentsApi, 'fetchPageFragments').mockResolvedValue({
      items: [
        {
          id: 'frag-1',
          pageId: 'page-1',
          uploadId: 'up-1',
          fragmentCode: 'P01-F0001',
          edgeType: 'Straight',
          detectionStatus: 'Reviewed',
          sourceX: 0,
          sourceY: 0,
          sourceWidth: 240,
          sourceHeight: 160,
          width: 240,
          height: 160,
          areaPx: 38400,
          perimeterPx: 800,
          rotationHint: 0,
          qualityScore: 91,
          isTouchingSplit: false,
          isOverlappingSuspect: false,
          hasMask: true,
          algorithmVersion: '1.0.0',
          sourcePolygon: [[0, 0], [240, 0], [240, 160], [0, 160]],
          localPolygon: [[0, 0], [240, 0], [240, 160], [0, 160]],
          transform: {
            sourceToFragmentMatrix: [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
            fragmentToSourceMatrix: [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
          },
          lineage: null,
          createdAt: new Date().toISOString(),
          updatedAt: new Date().toISOString(),
          hasFeatures: true,
          ocrPreview: 'INVOICE TOTAL 4820',
          ocrConfidence: 0.94,
          featureQualityScore: 88.5,
        },
      ],
      page: 1,
      pageSize: 200,
      totalCount: 1,
      totalPages: 1,
      hasNextPage: false,
      hasPreviousPage: false,
    });

    const extractSpy = vi.spyOn(fragmentsApi, 'extractPageFeatures').mockResolvedValue({
      pageId: 'page-1',
      features: [],
      totalFragments: 1,
      totalExtracted: 1,
    });

    vi.spyOn(fragmentsApi, 'fetchFragmentFeatures').mockResolvedValue({
      id: 'feat-1',
      fragmentId: 'frag-1',
      fragmentCode: 'P01-F0001',
      featureVersion: '1.0.0',
      featureHash: 'h'.repeat(64),
      hasDebugOverlay: true,
      ocrText: 'INVOICE TOTAL 4820',
      geometry: {
        areaPx: 38400,
        perimeterPx: 800,
        width: 240,
        height: 160,
        aspectRatio: 1.5,
        centroid: [120, 80],
        boundingBox: [0, 0, 240, 160],
        convexHullArea: 38400,
        solidity: 1.0,
        principalOrientationDeg: 0,
        cornerCount: 4,
        corners: [[0, 0]],
        contourPointsCount: 4,
        curvatureMean: 0,
        curvatureStd: 0,
        approxStraightSegmentsCount: 4,
      },
      edges: {
        overallEdgeClass: 'straight',
        straightEdgeRatio: 1,
        irregularEdgeRatio: 0,
        dominantSidesCount: 4,
        segments: [],
      },
      visual: {
        rgbHistogram24: [],
        labMean: [220, 128, 128],
        labStd: [10, 1, 1],
        dominantColorsRgb: [[240, 240, 240]],
        gradientOrientationHist8: [],
        textureHistogram8: [],
        textureContrast: 15,
        textureEntropy: 2,
        keypointCount: 12,
        keypointSpatialQuadrants: [0.25, 0.25, 0.25, 0.25],
        tableLineCount: 3,
        horizontalLineCount: 2,
        verticalLineCount: 1,
        diagramStrokeDensity: 0.03,
        inkCoverageRatio: 0.06,
        photographicRegionRatio: 0.02,
        lineContinuityAnchors: [],
        contentTypeHints: ['tabular', 'text_or_handwriting_candidate'],
      },
      ocr: {
        ocrAvailable: true,
        engineBackend: 'paddleocr_onnx_ppocrv4',
        script: 'latin',
        recognizedText: 'INVOICE TOTAL 4820',
        meanConfidence: 0.94,
        boxCount: 1,
        dominantOrientationDeg: 0,
        boxes: [],
        status: 'completed',
        limitations: 'OCR is supporting evidence only.',
        failureReason: null,
      },
      qualityIndicators: {
        featureQualityScore: 88.5,
        missingSignals: [],
        maskCoverageRatio: 1.0,
        backgroundLeakPrevented: true,
        isLowResolutionForOcr: false,
      },
      processingMs: 14.0,
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
    });

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={['/projects/proj-1/fragments']}>
          <Routes>
            <Route path="/projects/:projectId/fragments" element={<FragmentLibraryPage />} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>,
    );

    expect(await screen.findByText('INVOICE TOTAL 4820')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Extract Features & OCR/i }));
    await waitFor(() => expect(extractSpy).toHaveBeenCalledTimes(1));

    fireEvent.click(screen.getByRole('button', { name: /Inspect Features & Debug/i }));
    expect(await screen.findByText(/tabular, text_or_handwriting_candidate/i)).toBeInTheDocument();
    expect(screen.getByText(/OCR is supporting evidence only\./)).toBeInTheDocument();
  });
});
