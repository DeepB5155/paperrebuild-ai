import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { CreateProjectPage } from '../CreateProject/CreateProjectPage';
import { DashboardPage } from '../Dashboard/DashboardPage';
import * as projectsApi from '../../services/projectsApi';
import * as systemApi from '../../services/systemApi';

describe('Projects dashboard and wizard UI', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    vi.spyOn(systemApi, 'fetchSystemStatus').mockResolvedValue({
      service: 'PaperRebuild.Api',
      version: '0.1.0',
      environment: 'Testing',
      status: 'healthy',
      correlationId: 'corr-1',
      timestampUtc: new Date().toISOString(),
      dependencies: [],
    });
  });

  it('renders empty state on Dashboard when user has no projects', async () => {
    vi.spyOn(projectsApi, 'fetchProjectSummary').mockResolvedValue({
      totalProjects: 0,
      activeProjects: 0,
      reconstructedProjects: 0,
      archivedProjects: 0,
    });
    vi.spyOn(projectsApi, 'fetchProjects').mockResolvedValue({
      items: [],
      page: 1,
      pageSize: 5,
      totalCount: 0,
      totalPages: 0,
      hasNextPage: false,
      hasPreviousPage: false,
    });

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter>
          <DashboardPage />
        </MemoryRouter>
      </QueryClientProvider>,
    );

    expect(await screen.findByText('No reconstruction projects yet')).toBeInTheDocument();
  });

  it('submits CreateProjectPage with multi-page settings and navigates to project detail', async () => {
    const createSpy = vi.spyOn(projectsApi, 'createProject').mockResolvedValue({
      id: 'proj-123',
      userId: 'user-1',
      name: 'Binder Pages',
      description: null,
      inputMode: 'Mixed',
      outputMode: 'Both',
      pageMode: 'Multiple',
      cutType: 'Mixed',
      contentTypes: ['text', 'tables'],
      defaultPageSize: 'A4',
      defaultPageWidth: 2480,
      defaultPageHeight: 3508,
      status: 'Draft',
      isArchived: false,
      pageCount: 3,
      createdAt: new Date().toISOString(),
      updatedAt: new Date().toISOString(),
    });

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={['/new']}>
          <Routes>
            <Route path="/new" element={<CreateProjectPage />} />
            <Route path="/projects/:projectId" element={<div>Project Detail View</div>} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>,
    );

    fireEvent.change(screen.getByLabelText('Project Name'), { target: { value: 'Binder Pages' } });
    fireEvent.change(screen.getByLabelText('Page Mode'), { target: { value: 'Multiple' } });
    fireEvent.change(screen.getByLabelText('Initial Pages'), { target: { value: '3' } });
    fireEvent.click(screen.getByRole('button', { name: 'tables' }));
    fireEvent.click(screen.getByRole('button', { name: /create project/i }));

    await waitFor(() => expect(createSpy).toHaveBeenCalledTimes(1));
    expect(createSpy.mock.calls[0][0]).toEqual(
      expect.objectContaining({
        name: 'Binder Pages',
        pageMode: 'Multiple',
        initialPageCount: 3,
        contentTypes: ['text', 'tables'],
      }),
    );
    expect(await screen.findByText('Project Detail View')).toBeInTheDocument();
  });
});
