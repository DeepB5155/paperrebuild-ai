import { fireEvent, render, screen } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { describe, expect, it, vi } from 'vitest';
import { SystemHealthPage } from './SystemHealthPage';
import * as systemApi from '../../services/systemApi';
import * as scaleApi from '../../services/scaleOperationsApi';

describe('SystemHealthPage', () => {
  it('renders healthy dependency cards and Phase 18 large-scale benchmark metrics', async () => {
    vi.spyOn(systemApi, 'fetchSystemStatus').mockResolvedValue({
      service: 'PaperRebuild.Api',
      version: '0.1.0',
      environment: 'Testing',
      status: 'healthy',
      correlationId: 'corr-ui-001',
      timestampUtc: new Date().toISOString(),
      dependencies: [
        { name: 'postgresql', status: 'healthy', durationMs: 1.5 },
        { name: 'redis', status: 'healthy', durationMs: 0.9 },
        { name: 'minio', status: 'healthy', durationMs: 2.1, detail: 'credentials-configured' },
        { name: 'ai-service', status: 'healthy', durationMs: 1.8 },
      ],
    });

    vi.spyOn(scaleApi, 'fetchScaleStressBenchmark').mockResolvedValue({
      algorithmVersion: '1.0.0',
      scalesTested: [200, 500, 1000],
      results: [
        {
          fragmentCount: 200,
          matchingMs: 120,
          solveMs: 35,
          totalMs: 160,
          peakMemoryMb: 4.5,
          pairsConsidered: 1800,
          pairsFilteredOut: 18100,
          candidatesRetained: 390,
          trueNeighborRecall: 1.0,
          placedRatio: 1.0,
          kabschRmsePx: 0.2,
          throughputFragsPerSec: 1250,
        },
        {
          fragmentCount: 1000,
          matchingMs: 850,
          solveMs: 180,
          totalMs: 1050,
          peakMemoryMb: 21.0,
          pairsConsidered: 8000,
          pairsFilteredOut: 491500,
          candidatesRetained: 1960,
          trueNeighborRecall: 0.99,
          placedRatio: 0.99,
          kabschRmsePx: 0.4,
          throughputFragsPerSec: 952,
        },
      ],
      gpuEvaluation: {
        availableOnnxProviders: ['CPUExecutionProvider'],
        cudaAvailable: false,
        cpuMatrixPrefilterMs1000: 2.8,
        gpuRecommendedNow: false,
        engineeringDecision: 'CPU BLAS matrix prefilter sufficient at 1,000 fragments.',
      },
      checkpointResumabilityVerified: true,
      incrementalReuseVerified: true,
      notes: [],
      totalBenchmarkMs: 1210,
    });

    const queryClient = new QueryClient({
      defaultOptions: { queries: { retry: false } },
    });

    render(
      <QueryClientProvider client={queryClient}>
        <SystemHealthPage />
      </QueryClientProvider>,
    );

    expect(await screen.findByText('postgresql')).toBeInTheDocument();
    expect(screen.getByText('redis')).toBeInTheDocument();
    expect(screen.getByText('minio')).toBeInTheDocument();
    expect(screen.getByText('ai-service')).toBeInTheDocument();
    expect(screen.getByText('corr-ui-001')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Run Scale Stress Benchmark/i }));
    expect(await screen.findByText('1000 frags')).toBeInTheDocument();
    expect(screen.getByText(/Checkpoints Resumable: Verified/i)).toBeInTheDocument();
  });
});
