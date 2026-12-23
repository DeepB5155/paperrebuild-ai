import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { DocumentIntelligencePage } from './DocumentIntelligencePage';
import * as intelApi from '../../services/documentIntelligenceApi';
import * as exportApi from '../../services/enhancementExportApi';
import * as projectsApi from '../../services/projectsApi';

vi.mock('../../services/projectsApi');
vi.mock('../../services/documentIntelligenceApi');
vi.mock('../../services/enhancementExportApi');

describe('DocumentIntelligencePage', () => {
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
      pageMode: 'Multiple',
      cutType: 'Straight',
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
    vi.mocked(intelApi.fetchPageIntelligence).mockResolvedValue({
      intelligenceId: 'intel-1',
      algorithmVersion: '1.0.0',
      projectId: 'p1',
      pageId: 'pg1',
      pageNumber: 1,
      versionId: 'v1',
      textRegions: [
        {
          id: 'reg-db-1',
          regionId: 'f001-b4',
          fragmentId: 'f1',
          fragmentCode: 'F001',
          pageId: 'pg1',
          pageNumber: 1,
          ocrText: '$420.00',
          displayText: '$420.00',
          confidence: 0.91,
          pageX: 280,
          pageY: 60,
          pageWidth: 100,
          pageHeight: 24,
          isUserCorrected: false,
          correctionNote: null,
          correctedAt: null,
          sourceLayer: 'ocr_transcription_derived',
          originalPixelsPreserved: true,
        },
      ],
      extractedTables: [
        {
          tableId: 'tbl-1-1',
          pageId: 'pg1',
          pageNumber: 1,
          rowCount: 2,
          colCount: 2,
          confidence: 0.9,
          pageX: 10,
          pageY: 10,
          pageWidth: 380,
          pageHeight: 80,
          cells: [],
          csvPreview: 'Item,Total\nKit,$420.00',
          provenanceFragmentIds: ['f1'],
        },
      ],
      categorization: {
        category: 'invoice_financial',
        confidence: 0.92,
        isAdvisoryOnly: true,
        keywordsMatched: ['invoice', 'total'],
        explanation: 'Advisory classification based on financial keywords.',
      },
      fullPageText: '$420.00',
      originalPixelsNote: 'Derived text only; original pixels unchanged.',
      processingMs: 12.4,
      updatedAt: '2026-12-16T00:00:00Z',
    });
  });

  function renderPage() {
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={qc}>
        <MemoryRouter initialEntries={['/projects/p1/intelligence']}>
          <Routes>
            <Route path="/projects/:projectId/intelligence" element={<DocumentIntelligencePage />} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>,
    );
  }

  it('renders advisory category, table CSV, supports OCR correction, search, Q&A, and searchable PDF', async () => {
    vi.mocked(intelApi.correctTextRegion).mockResolvedValue({
      id: 'reg-db-1',
      regionId: 'f001-b4',
      fragmentId: 'f1',
      fragmentCode: 'F001',
      pageId: 'pg1',
      pageNumber: 1,
      ocrText: '$420.00',
      displayText: '$425.00',
      confidence: 0.91,
      pageX: 280,
      pageY: 60,
      pageWidth: 100,
      pageHeight: 24,
      isUserCorrected: true,
      correctionNote: 'Verified',
      correctedAt: '2026-12-16T00:01:00Z',
      sourceLayer: 'ocr_transcription_derived',
      originalPixelsPreserved: true,
    });
    vi.mocked(intelApi.searchProjectIntelligence).mockResolvedValue({
      algorithmVersion: '1.0.0',
      projectId: 'p1',
      query: '425',
      totalHits: 1,
      hits: [
        {
          hitId: 'hit-1',
          projectId: 'p1',
          pageId: 'pg1',
          pageNumber: 1,
          regionRecordId: 'reg-db-1',
          regionId: 'f001-b4',
          fragmentId: 'f1',
          fragmentCode: 'F001',
          snippet: '$425.00',
          matchedText: '$425.00',
          isUserCorrected: true,
          sourceLayer: 'ocr_transcription_derived',
          pageX: 280,
          pageY: 60,
          pageWidth: 100,
          pageHeight: 24,
          score: 0.96,
        },
      ],
      processingMs: 3.1,
    });
    vi.mocked(intelApi.askProjectQuestion).mockResolvedValue({
      algorithmVersion: '1.0.0',
      projectId: 'p1',
      question: 'What is the total?',
      answer: 'Grounded match [Page 1, F001/f001-b4]: "$425.00"',
      summaryLines: ['[Page 1] $425.00'],
      grounded: true,
      noUngroundedGeneration: true,
      ocrVsPixelDisclaimer: 'Answer derived strictly from indexed OCR text; original pixels preserved.',
      citations: [
        {
          citationId: 'cit-1',
          pageId: 'pg1',
          pageNumber: 1,
          regionId: 'f001-b4',
          fragmentId: 'f1',
          fragmentCode: 'F001',
          quotedText: '$425.00',
          pageX: 280,
          pageY: 60,
          pageWidth: 100,
          pageHeight: 24,
          confidence: 0.91,
          isUserCorrected: true,
        },
      ],
      processingMs: 4.0,
    });
    vi.mocked(intelApi.generateSearchablePdf).mockResolvedValue({
      exportId: 'exp-1',
      projectId: 'p1',
      versionId: 'v1',
      fileName: 'searchable.pdf',
      contentType: 'application/pdf',
      fileSizeBytes: 4096,
      sha256Hash: 'abc123def456',
      pageCount: 1,
      indexedRegionCount: 1,
      originalImageLayerPreserved: true,
      processingMs: 11.2,
      createdAt: '2026-12-16T00:02:00Z',
    });
    vi.mocked(exportApi.downloadAuthorizedExportFile).mockResolvedValue(undefined);

    renderPage();

    expect(await screen.findByText('invoice_financial')).toBeInTheDocument();
    expect(screen.getByText(/Kit,\$420\.00/)).toBeInTheDocument();

    // Edit OCR region without mutating raw OCR
    fireEvent.click(screen.getByText('Correct Text'));
    const input = screen.getByLabelText('Corrected text for f001-b4');
    fireEvent.change(input, { target: { value: '$425.00' } });
    fireEvent.click(screen.getByText('Save Correction'));

    await waitFor(() =>
      expect(intelApi.correctTextRegion).toHaveBeenCalledWith('p1', 'reg-db-1', '$425.00', ''),
    );

    // Search
    fireEvent.change(screen.getByPlaceholderText(/Search indexed OCR/i), { target: { value: '425' } });
    fireEvent.click(screen.getByRole('button', { name: 'Search' }));
    expect(await screen.findByText('User Corrected')).toBeInTheDocument();

    // Grounded Q&A
    fireEvent.change(screen.getByPlaceholderText(/Ask a question grounded/i), {
      target: { value: 'What is the total?' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Ask' }));
    expect(await screen.findByText(/Strictly Grounded/)).toBeInTheDocument();
    expect(screen.getAllByText(/\[Page 1, F001\/f001-b4\]/).length).toBeGreaterThanOrEqual(2);

    // Searchable PDF + download
    fireEvent.click(screen.getByRole('button', { name: 'Generate Searchable PDF' }));
    expect(await screen.findByText('searchable.pdf')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Download Searchable PDF' }));
    await waitFor(() =>
      expect(exportApi.downloadAuthorizedExportFile).toHaveBeenCalledWith('exp-1', 'searchable.pdf'),
    );
  });
});
