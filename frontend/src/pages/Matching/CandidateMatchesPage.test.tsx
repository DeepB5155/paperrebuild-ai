import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { CandidateMatchesPage } from './CandidateMatchesPage';
import * as projectsApi from '../../services/projectsApi';
import * as fragmentsApi from '../../services/fragmentsApi';
import * as matchingApi from '../../services/matchingApi';

describe('CandidateMatchesPage', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    vi.stubGlobal('URL', {
      ...URL,
      createObjectURL: vi.fn(() => 'blob:mock-match-thumb'),
      revokeObjectURL: vi.fn(),
    });
    vi.spyOn(projectsApi, 'fetchProjectById').mockResolvedValue({
      id: 'proj-1',
      userId: 'u1',
      name: 'Pairwise Match Test',
      description: null,
      inputMode: 'Combined',
      outputMode: 'Both',
      pageMode: 'Single',
      cutType: 'Irregular',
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
    vi.spyOn(fragmentsApi, 'fetchAuthorizedImageBlobUrl').mockResolvedValue('blob:mock-match-thumb');
  });

  it('runs matching, renders score breakdown, and accepts a candidate join', async () => {
    const sampleCandidate = {
      id: 'match-1',
      jobId: 'job-1',
      fragmentAId: 'f1',
      fragmentBId: 'f2',
      fragmentACode: 'P01-F0001',
      fragmentBCode: 'P01-F0002',
      rankForA: 1,
      edgeAClass: 'irregular',
      edgeBClass: 'irregular',
      score: 0.88,
      status: 'Proposed' as const,
      scoreBreakdown: {
        geometryScore: 0.92,
        edgeScore: 0.9,
        visualScore: 0.85,
        ocrScore: null,
        colorScore: 0.82,
        availableSignals: ['geometry', 'edge', 'visual', 'color'],
        unavailableSignals: ['ocr'],
        weightsUsed: { geometry: 0.3, edge: 0.25, visual: 0.2, color: 0.1 },
        weightsExperimentalNote: 'Experimental weights only',
        normalizedTotal: 0.88,
        confidenceTier: 'high',
        evidenceNotes: ['complementary_torn_contour'],
      },
      transform: {
        edgeAIndex: 0,
        edgeBIndex: 2,
        relativeRotationDeg: 90,
        translationXy: [120, 10],
        scale: 1,
        anchorAXy: [100, 50],
        anchorBXy: [20, 50],
        seamLengthPx: 140,
        overlapPenaltyRatio: 0.0,
      },
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
    };

    vi.spyOn(matchingApi, 'fetchPageMatches')
      .mockResolvedValueOnce({
        items: [],
        page: 1,
        pageSize: 100,
        totalCount: 0,
        totalPages: 0,
        hasNextPage: false,
        hasPreviousPage: false,
      })
      .mockResolvedValue({
        items: [sampleCandidate],
        page: 1,
        pageSize: 100,
        totalCount: 1,
        totalPages: 1,
        hasNextPage: false,
        hasPreviousPage: false,
      });

    const runSpy = vi.spyOn(matchingApi, 'runPageMatching').mockResolvedValue({
      job: { id: 'job-1', pageId: 'page-1', jobType: 'matching', status: 'Completed', progressPercent: 100, algorithmVersion: '1.0.0' },
      pairsConsidered: 1,
      pairsFilteredOut: 0,
      candidates: [sampleCandidate],
    });

    const reviewSpy = vi.spyOn(matchingApi, 'updateCandidateMatchStatus').mockResolvedValue({
      ...sampleCandidate,
      status: 'Accepted',
    });

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={['/projects/proj-1/matches']}>
          <Routes>
            <Route path="/projects/:projectId/matches" element={<CandidateMatchesPage />} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>,
    );

    const runBtn = await screen.findByRole('button', { name: /Find Candidate Matches/i });
    await waitFor(() => expect(runBtn).toBeEnabled());
    fireEvent.click(runBtn);

    await waitFor(() => expect(runSpy).toHaveBeenCalledTimes(1));
    expect(await screen.findByText(/complementary_torn_contour/)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Accept/i }));
    await waitFor(() => expect(reviewSpy).toHaveBeenCalledWith('match-1', 'Accepted'));
  });
});
