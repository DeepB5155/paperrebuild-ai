import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { MultiPageOrganizerPage } from './MultiPageOrganizerPage';

const mockFetchProjectById = vi.fn();
const mockFetchProjectPages = vi.fn();
const mockAnalyzeMultiPageProject = vi.fn();
const mockApplyMultiPageGrouping = vi.fn();

vi.mock('../../services/projectsApi', () => ({
  fetchProjectById: (...args: unknown[]) => mockFetchProjectById(...args),
  fetchProjectPages: (...args: unknown[]) => mockFetchProjectPages(...args),
}));

vi.mock('../../services/multiPageApi', () => ({
  analyzeMultiPageProject: (...args: unknown[]) => mockAnalyzeMultiPageProject(...args),
  applyMultiPageGrouping: (...args: unknown[]) => mockApplyMultiPageGrouping(...args),
}));

function renderOrganizer() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={['/projects/proj-1/organize']}>
        <Routes>
          <Route path="/projects/:projectId/organize" element={<MultiPageOrganizerPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe('MultiPageOrganizerPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockFetchProjectById.mockResolvedValue({
      id: 'proj-1',
      name: 'Shuffled Multi-Page Ledger',
      documentType: 'Ledger',
      languageHint: 'en',
      status: 'Created',
      pageCount: 2,
      createdAt: new Date().toISOString(),
    });
    mockFetchProjectPages.mockResolvedValue([
      { id: 'pg-1', projectId: 'proj-1', pageNumber: 1, pageSize: 'A4' },
      { id: 'pg-2', projectId: 'proj-1', pageNumber: 2, pageSize: 'A4' },
    ]);
  });

  it('shows clusters, patterns, front/back links, keeps uncertain fragments unassigned, and applies manual overrides & ordering', async () => {
    mockAnalyzeMultiPageProject.mockResolvedValueOnce({
      algorithmVersion: '1.0.0',
      projectId: 'proj-1',
      pageMode: 'Multiple',
      clusters: [
        {
          clusterId: 'PAGE-01',
          suggestedOrder: 1,
          mappedPageId: 'pg-2',
          pageNumberHint: 1,
          extractedHeader: 'acme ledger',
          extractedFooter: 'page 1',
          templateSignature: 'table+no_diagram+text',
          fragmentIds: ['f-1'],
          meanConfidence: 0.91,
          orderingConfidence: 0.92,
          orderingClues: ['Detected explicit page marker #1'],
        },
        {
          clusterId: 'PAGE-02',
          suggestedOrder: 2,
          mappedPageId: 'pg-1',
          pageNumberHint: 2,
          extractedHeader: 'acme ledger',
          extractedFooter: 'page 2',
          templateSignature: 'table+no_diagram+text',
          fragmentIds: ['f-2'],
          meanConfidence: 0.87,
          orderingConfidence: 0.90,
          orderingClues: ['Detected explicit page marker #2'],
        },
      ],
      assignments: [
        {
          fragmentId: 'f-1',
          fragmentCode: 'F001',
          suggestedClusterId: 'PAGE-01',
          suggestedPageIndex: 1,
          suggestedPageId: 'pg-2',
          status: 'assigned',
          confidence: 0.91,
          runnerUpClusterId: null,
          runnerUpConfidence: null,
          clues: [{ kind: 'paper_color', weight: 0.36, summary: 'Paper color match 0.94' }],
          uncertaintyReason: null,
        },
        {
          fragmentId: 'f-2',
          fragmentCode: 'F002',
          suggestedClusterId: 'PAGE-02',
          suggestedPageIndex: 2,
          suggestedPageId: 'pg-1',
          status: 'assigned',
          confidence: 0.87,
          runnerUpClusterId: null,
          runnerUpConfidence: null,
          clues: [{ kind: 'content_continuity', weight: 0.18, summary: 'Page 2 marker match' }],
          uncertaintyReason: null,
        },
        {
          fragmentId: 'f-uncertain',
          fragmentCode: 'F003',
          suggestedClusterId: null,
          suggestedPageIndex: null,
          suggestedPageId: null,
          status: 'unassigned_uncertain',
          confidence: 0.31,
          runnerUpClusterId: 'PAGE-01',
          runnerUpConfidence: 0.29,
          clues: [{ kind: 'paper_color', weight: 0.36, summary: 'Weak tint match 0.31' }],
          uncertaintyReason: 'Confidence 0.31 below threshold 0.58',
        },
      ],
      unassignedFragments: [
        {
          fragmentId: 'f-uncertain',
          fragmentCode: 'F003',
          suggestedClusterId: null,
          suggestedPageIndex: null,
          suggestedPageId: null,
          status: 'unassigned_uncertain',
          confidence: 0.31,
          runnerUpClusterId: 'PAGE-01',
          runnerUpConfidence: 0.29,
          clues: [{ kind: 'paper_color', weight: 0.36, summary: 'Weak tint match 0.31' }],
          uncertaintyReason: 'Confidence 0.31 below threshold 0.58',
        },
      ],
      detectedPatterns: [
        {
          role: 'header',
          normalizedText: 'acme ledger',
          occurrenceCount: 2,
          clusterIds: ['PAGE-01', 'PAGE-02'],
          fragmentIds: ['f-1', 'f-2'],
          layoutSignature: 'table+no_diagram+text',
        },
      ],
      frontBackLinks: [
        {
          clusterAId: 'PAGE-01',
          clusterBId: 'PAGE-02',
          suggestedFrontClusterId: 'PAGE-01',
          suggestedBackClusterId: 'PAGE-02',
          confidence: 0.78,
          evidence: ['Consecutive recto/verso parity (p.1 -> p.2)'],
        },
      ],
      diagnostics: {
        totalFragments: 3,
        assignedCount: 2,
        unassignedCount: 1,
        clusterCount: 2,
        frontBackPairsFound: 1,
        repeatedPatternsFound: 1,
        singlePagePreserved: false,
        notes: [],
      },
      existingPages: [
        { id: 'pg-1', projectId: 'proj-1', pageNumber: 1, pageSize: 'A4' },
        { id: 'pg-2', projectId: 'proj-1', pageNumber: 2, pageSize: 'A4' },
      ],
      processingMs: 12.5,
    });

    mockApplyMultiPageGrouping.mockResolvedValueOnce({
      projectId: 'proj-1',
      reassignedCount: 1,
      unassignedKeptCount: 1,
      updatedPages: [
        { id: 'pg-2', projectId: 'proj-1', pageNumber: 1, pageSize: 'A4' },
        { id: 'pg-1', projectId: 'proj-1', pageNumber: 2, pageSize: 'A4' },
      ],
    });

    renderOrganizer();

    await waitFor(() => {
      expect(screen.getByText(/Position #1/)).toBeInTheDocument();
    });

    fireEvent.click(screen.getByRole('button', { name: /Analyze Multi-Page Grouping/i }));

    await waitFor(() => {
      expect(screen.getByText(/Unassigned \(Uncertain 31%\)/)).toBeInTheDocument();
    });

    expect(screen.getByText(/"acme ledger"/)).toBeInTheDocument();
    expect(screen.getByText(/Front PAGE-01 ↔ Back PAGE-02/)).toBeInTheDocument();

    // Manually override uncertain F003 to Page 2 ('pg-2')
    const f3Select = screen.getByLabelText('Assign page for F003') as HTMLSelectElement;
    fireEvent.change(f3Select, { target: { value: 'pg-2' } });
    expect(f3Select.value).toBe('pg-2');

    fireEvent.click(screen.getByRole('button', { name: /Apply Grouping & Page Order/i }));

    await waitFor(() => {
      expect(mockApplyMultiPageGrouping).toHaveBeenCalledWith(
        'proj-1',
        expect.objectContaining({
          orderedPageIds: ['pg-2', 'pg-1'],
          assignments: expect.arrayContaining([
            { fragmentId: 'f-uncertain', targetPageId: 'pg-2' },
          ]),
        }),
      );
    });
  });
});
