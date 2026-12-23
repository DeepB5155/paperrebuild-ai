import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { UploadWorkspacePage } from './UploadWorkspacePage';
import * as projectsApi from '../../services/projectsApi';
import * as uploadsApi from '../../services/uploadsApi';

describe('UploadWorkspacePage', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    vi.stubGlobal('URL', {
      ...URL,
      createObjectURL: vi.fn(() => 'blob:mock-preview'),
      revokeObjectURL: vi.fn(),
    });
  });

  it('queues files, shows progress/completion, and supports retry on failure', async () => {
    vi.spyOn(projectsApi, 'fetchProjectById').mockResolvedValue({
      id: 'proj-1',
      userId: 'user-1',
      name: 'Mixed Test',
      description: null,
      inputMode: 'Mixed',
      outputMode: 'Both',
      pageMode: 'Multiple',
      cutType: 'Mixed',
      contentTypes: ['text'],
      defaultPageSize: 'A4',
      defaultPageWidth: 2480,
      defaultPageHeight: 3508,
      status: 'Draft',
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
      items: [],
      page: 1,
      pageSize: 24,
      totalCount: 0,
      totalPages: 0,
      hasNextPage: false,
      hasPreviousPage: false,
    });

    const uploadSpy = vi
      .spyOn(uploadsApi, 'uploadSingleFileWithProgress')
      .mockRejectedValueOnce(new Error('Temporary network error'))
      .mockResolvedValueOnce({
        uploaded: [],
        rejected: [],
        totalSubmitted: 1,
        totalSucceeded: 1,
        totalRejected: 0,
      });

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { container } = render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={['/projects/proj-1/uploads']}>
          <Routes>
            <Route path="/projects/:projectId/uploads" element={<UploadWorkspacePage />} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>,
    );

    await screen.findByText(/Upload Workspace — Mixed Test/i);
    const input = container.querySelector('input[type="file"]') as HTMLInputElement;
    const file = new File([new Uint8Array([0x89, 0x50, 0x4e, 0x47])], 'frag1.png', { type: 'image/png' });

    fireEvent.change(input, { target: { files: [file] } });

    expect(await screen.findByText('Temporary network error')).toBeInTheDocument();
    const retryBtn = screen.getByTitle('Retry upload');
    fireEvent.click(retryBtn);

    await waitFor(() => expect(uploadSpy).toHaveBeenCalledTimes(2));
    expect(await screen.findByText('Uploaded')).toBeInTheDocument();
  });

  it('displays quality status badges and expandable retake warnings diagnostics', async () => {
    vi.spyOn(projectsApi, 'fetchProjectById').mockResolvedValue({
      id: 'proj-1',
      userId: 'user-1',
      name: 'Quality Project',
      description: null,
      inputMode: 'Mixed',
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
    vi.spyOn(projectsApi, 'fetchProjectPages').mockResolvedValue([]);
    vi.spyOn(uploadsApi, 'fetchUploadPreviewUrl').mockResolvedValue('blob:mock-thumb');
    vi.spyOn(uploadsApi, 'fetchProjectUploads').mockResolvedValue({
      items: [
        {
          id: 'up-1',
          projectId: 'proj-1',
          pageId: null,
          originalFilename: 'blurry_page.png',
          contentType: 'image/png',
          fileSize: 2048,
          sha256Hash: 'a'.repeat(64),
          uploadType: 'Individual',
          width: 800,
          height: 600,
          exifOrientation: 1,
          versionNumber: 1,
          replacedByUploadId: null,
          hasWorkingCopy: true,
          createdAt: new Date().toISOString(),
          qualityStatus: 'Warning',
          qualityScore: 58.2,
          hasPreprocessingResult: true,
          warningCount: 1,
        },
      ],
      page: 1,
      pageSize: 24,
      totalCount: 1,
      totalPages: 1,
      hasNextPage: false,
      hasPreviousPage: false,
    });
    vi.spyOn(uploadsApi, 'fetchUploadQualityReport').mockResolvedValue({
      uploadId: 'up-1',
      projectId: 'proj-1',
      algorithmVersion: '1.0.0',
      configHash: 'c'.repeat(64),
      sourceSha256: 'a'.repeat(64),
      workingSha256: 'b'.repeat(64),
      qualityScore: 58.2,
      qualityStatus: 'Warning',
      hasThumbnail: true,
      hasPreview: true,
      metrics: {
        originalWidth: 800,
        originalHeight: 600,
        workingWidth: 800,
        workingHeight: 600,
        channels: 3,
        colorMode: 'RGB',
        exifOrientation: 1,
        blurLaplacianVariance: 32.5,
        sharpnessScore: 0.3,
        meanBrightness: 130.0,
        underexposedRatio: 0,
        overexposedRatio: 0,
        exposureScore: 0.9,
        contrastRms: 34.0,
        dynamicRangeP5P95: 120.0,
        contrastScore: 0.8,
        glareRatio: 0,
        glareScore: 1.0,
        shadowImbalance: 0.1,
        shadowScore: 0.8,
        backgroundUniformity: 0.9,
        estimatedForegroundRatio: 0.4,
        paperBackgroundContrast: 50.0,
        perspectiveSkewDeg: 1.5,
        perspectiveDistortionScore: 0.95,
        perspectiveCorrected: false,
        qualityScore: 58.2,
        qualityStatus: 'warning',
      },
      warnings: [
        {
          code: 'BLURRY_IMAGE',
          severity: 'warning',
          metric: 'blur_laplacian_variance',
          value: 32.5,
          threshold: 80.0,
          message: 'Image appears soft or motion-blurred.',
          retakeSuggestion: 'Steady camera and refocus.',
        },
      ],
      retakeSuggestions: ['Steady camera and refocus.'],
      coordinateTransform: {
        originalWidth: 800,
        originalHeight: 600,
        exifOrientation: 1,
        orientedWidth: 800,
        orientedHeight: 600,
        workingWidth: 800,
        workingHeight: 600,
        originalToWorkingMatrix: [
          [1, 0, 0],
          [0, 1, 0],
          [0, 0, 1],
        ],
        workingToOriginalMatrix: [
          [1, 0, 0],
          [0, 1, 0],
          [0, 0, 1],
        ],
        operations: ['decode:PNG:RGB'],
      },
      processingMs: 21.4,
      updatedAt: new Date().toISOString(),
    });

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={['/projects/proj-1/uploads']}>
          <Routes>
            <Route path="/projects/:projectId/uploads" element={<UploadWorkspacePage />} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>,
    );

    expect(await screen.findByText(/Quality: Warning/i)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Diagnostics \(1\)/i }));
    expect(await screen.findByText(/BLURRY_IMAGE:/)).toBeInTheDocument();
    expect(screen.getByText(/Steady camera and refocus\./)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /1-Click Auto-Assemble Final Image/i })).toBeInTheDocument();
  });
});
