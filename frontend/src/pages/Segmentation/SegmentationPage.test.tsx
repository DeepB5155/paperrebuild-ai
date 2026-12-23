import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { SegmentationPage } from './SegmentationPage';
import * as projectsApi from '../../services/projectsApi';
import * as uploadsApi from '../../services/uploadsApi';
import * as fragmentsApi from '../../services/fragmentsApi';
import type { FragmentDetailDto } from '../../types/fragments';

const sampleFragment = (id: string, code: string): FragmentDetailDto => ({
  id,
  pageId: 'page-1',
  uploadId: 'up-1',
  fragmentCode: code,
  edgeType: 'Irregular',
  detectionStatus: 'Detected',
  sourceX: 20,
  sourceY: 20,
  sourceWidth: 160,
  sourceHeight: 140,
  width: 176,
  height: 156,
  areaPx: 18500,
  perimeterPx: 610,
  rotationHint: 2.5,
  qualityScore: 86.0,
  isTouchingSplit: false,
  isOverlappingSuspect: false,
  hasMask: true,
  algorithmVersion: '1.0.0',
  sourcePolygon: [
    [20, 20],
    [180, 20],
    [180, 160],
    [20, 160],
  ],
  localPolygon: [
    [8, 8],
    [168, 8],
    [168, 148],
    [8, 148],
  ],
  transform: {
    sourceToFragmentMatrix: [
      [1, 0, -12],
      [0, 1, -12],
      [0, 0, 1],
    ],
    fragmentToSourceMatrix: [
      [1, 0, 12],
      [0, 1, 12],
      [0, 0, 1],
    ],
  },
  lineage: { operation: 'auto_detect', sourceFragmentIds: [], note: null },
  createdAt: new Date().toISOString(),
  updatedAt: new Date().toISOString(),
});

describe('SegmentationPage', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    vi.stubGlobal('URL', {
      ...URL,
      createObjectURL: vi.fn(() => 'blob:mock-image'),
      revokeObjectURL: vi.fn(),
    });
    vi.spyOn(projectsApi, 'fetchProjectById').mockResolvedValue({
      id: 'proj-1',
      userId: 'u1',
      name: 'Combined Photos Project',
      description: null,
      inputMode: 'Combined',
      outputMode: 'Both',
      pageMode: 'Single',
      cutType: 'Mixed',
      contentTypes: ['text'],
      defaultPageSize: 'A4',
      defaultPageWidth: 2480,
      defaultPageHeight: 3508,
      status: 'Uploading',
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
        status: 'Draft',
        createdAt: new Date().toISOString(),
        updatedAt: new Date().toISOString(),
      },
    ]);
    vi.spyOn(uploadsApi, 'fetchProjectUploads').mockResolvedValue({
      items: [
        {
          id: 'up-1',
          projectId: 'proj-1',
          pageId: 'page-1',
          originalFilename: 'combined.png',
          contentType: 'image/png',
          fileSize: 4096,
          sha256Hash: 'a'.repeat(64),
          uploadType: 'Combined',
          width: 800,
          height: 600,
          exifOrientation: 1,
          versionNumber: 1,
          replacedByUploadId: null,
          hasWorkingCopy: true,
          createdAt: new Date().toISOString(),
        },
      ],
      page: 1,
      pageSize: 100,
      totalCount: 1,
      totalPages: 1,
      hasNextPage: false,
      hasPreviousPage: false,
    });
    vi.spyOn(fragmentsApi, 'fetchAuthorizedImageBlobUrl').mockResolvedValue('blob:mock-image');
  });

  it('detects fragments, toggles mask view, merges selected fragments, and confirms set', async () => {
    const f1 = sampleFragment('f1', 'P01-F0001');
    const f2 = sampleFragment('f2', 'P01-F0002');

    vi.spyOn(fragmentsApi, 'fetchPageFragments')
      .mockResolvedValueOnce({
        items: [],
        page: 1,
        pageSize: 200,
        totalCount: 0,
        totalPages: 0,
        hasNextPage: false,
        hasPreviousPage: false,
      })
      .mockResolvedValue({
        items: [f1, f2],
        page: 1,
        pageSize: 200,
        totalCount: 2,
        totalPages: 1,
        hasNextPage: false,
        hasPreviousPage: false,
      });

    const detectSpy = vi.spyOn(fragmentsApi, 'detectPageFragments').mockResolvedValue({
      pageId: 'page-1',
      fragments: [f1, f2],
      totalDetected: 2,
      totalUploadsProcessed: 1,
    });

    const mergeSpy = vi
      .spyOn(fragmentsApi, 'mergePageFragments')
      .mockResolvedValue(sampleFragment('f3', 'P01-F0003'));

    const confirmSpy = vi.spyOn(fragmentsApi, 'confirmPageFragments').mockResolvedValue({
      pageId: 'page-1',
      confirmedCount: 2,
      pageStatus: 'Ready',
    });

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={['/projects/proj-1/segmentation']}>
          <Routes>
            <Route path="/projects/:projectId/segmentation" element={<SegmentationPage />} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>,
    );

    const detectBtn = await screen.findByRole('button', { name: /Detect Fragments/i });
    await waitFor(() => expect(detectBtn).toBeEnabled());
    fireEvent.click(detectBtn);

    await waitFor(() => expect(detectSpy).toHaveBeenCalledTimes(1));
    expect(await screen.findByText('P01-F0001')).toBeInTheDocument();
    expect(screen.getByText('P01-F0002')).toBeInTheDocument();

    fireEvent.click(screen.getByLabelText('Select P01-F0001 for merge'));
    fireEvent.click(screen.getByLabelText('Select P01-F0002 for merge'));
    fireEvent.click(screen.getByRole('button', { name: /Merge \(2\)/i }));

    await waitFor(() => expect(mergeSpy).toHaveBeenCalledWith('page-1', ['f1', 'f2']));

    fireEvent.click(screen.getByRole('button', { name: /Confirm Fragment Set/i }));
    await waitFor(() => expect(confirmSpy).toHaveBeenCalledWith('page-1'));
  });
});
