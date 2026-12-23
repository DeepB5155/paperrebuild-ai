import { useMutation } from '@tanstack/react-query';
import { RefreshCw, CheckCircle2, AlertTriangle, Server, Cpu, Gauge } from 'lucide-react';
import { useSystemStatus } from '../../hooks/useSystemStatus';
import { getApiBaseUrl } from '../../services/apiClient';
import { fetchScaleStressBenchmark } from '../../services/scaleOperationsApi';

export function SystemHealthPage() {
  const { data, isLoading, isError, error, refetch, isFetching } = useSystemStatus();
  const stressMutation = useMutation({
    mutationFn: () => fetchScaleStressBenchmark('200,500,1000'),
  });

  return (
    <div className="max-w-5xl mx-auto space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-semibold tracking-tight text-slate-100">
            Platform Foundation &amp; Service Health
          </h1>
          <p className="text-sm text-slate-400 mt-1">
            Verifying live connectivity between React, .NET 10 API, PostgreSQL, Redis, MinIO, and the Python AI service.
          </p>
        </div>

        <button
          type="button"
          onClick={() => void refetch()}
          disabled={isFetching}
          className="inline-flex items-center gap-2 px-4 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-60 text-sm font-medium text-white transition cursor-pointer"
        >
          <RefreshCw className={`h-4 w-4 ${isFetching ? 'animate-spin' : ''}`} />
          Refresh Status
        </button>
      </div>

      <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-5">
        <div className="flex flex-wrap items-center justify-between gap-4">
          <div className="flex items-center gap-3">
            <Server className="h-5 w-5 text-indigo-400" />
            <div>
              <div className="text-sm font-medium text-slate-200">.NET 10 Backend API</div>
              <div className="text-xs text-slate-400">Endpoint: {getApiBaseUrl()}</div>
            </div>
          </div>

          {isLoading ? (
            <span className="text-xs px-3 py-1 rounded-full bg-slate-800 text-slate-300">
              Checking...
            </span>
          ) : isError ? (
            <span className="inline-flex items-center gap-1.5 text-xs px-3 py-1 rounded-full bg-rose-500/15 text-rose-300 border border-rose-500/30">
              <AlertTriangle className="h-3.5 w-3.5" />
              Unreachable
            </span>
          ) : (
            <span
              className={`inline-flex items-center gap-1.5 text-xs px-3 py-1 rounded-full border ${
                data?.status === 'healthy'
                  ? 'bg-emerald-500/15 text-emerald-300 border-emerald-500/30'
                  : 'bg-amber-500/15 text-amber-300 border-amber-500/30'
              }`}
            >
              {data?.status === 'healthy' ? (
                <CheckCircle2 className="h-3.5 w-3.5" />
              ) : (
                <AlertTriangle className="h-3.5 w-3.5" />
              )}
              {data?.status ?? 'unknown'}
            </span>
          )}
        </div>

        {isError && (
          <div className="mt-4 rounded-lg border border-rose-500/30 bg-rose-950/30 p-3 text-sm text-rose-200">
            Could not reach the .NET API: {error instanceof Error ? error.message : 'Unknown error'}
          </div>
        )}

        {data && (
          <div className="mt-4 grid grid-cols-1 sm:grid-cols-3 gap-3 text-xs text-slate-300">
            <div className="rounded-lg bg-slate-950/60 border border-slate-800 px-3 py-2">
              <span className="text-slate-400 block">Environment</span>
              <span className="font-medium">{data.environment}</span>
            </div>
            <div className="rounded-lg bg-slate-950/60 border border-slate-800 px-3 py-2">
              <span className="text-slate-400 block">Correlation ID</span>
              <span className="font-mono text-[11px]">{data.correlationId}</span>
            </div>
            <div className="rounded-lg bg-slate-950/60 border border-slate-800 px-3 py-2">
              <span className="text-slate-400 block">Last Checked (UTC)</span>
              <span className="font-medium">{new Date(data.timestampUtc).toLocaleTimeString()}</span>
            </div>
          </div>
        )}
      </div>

      {data && (
        <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
          {data.dependencies.map((dep) => {
            const healthy = dep.status === 'healthy';
            return (
              <div
                key={dep.name}
                className="rounded-xl border border-slate-800 bg-slate-900/50 p-4 flex flex-col justify-between gap-3"
              >
                <div className="flex items-center justify-between">
                  <span className="text-sm font-medium uppercase tracking-wide text-slate-200">
                    {dep.name}
                  </span>
                  <span
                    className={`h-2.5 w-2.5 rounded-full ${
                      healthy ? 'bg-emerald-400' : 'bg-rose-400'
                    }`}
                  />
                </div>
                <div className="flex items-baseline justify-between text-xs">
                  <span className={healthy ? 'text-emerald-300' : 'text-rose-300'}>
                    {dep.status}
                  </span>
                  <span className="text-slate-400">{dep.durationMs} ms</span>
                </div>
                {dep.detail && (
                  <div className="text-[11px] text-slate-400 truncate" title={dep.detail}>
                    {dep.detail}
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}

      {/* Phase 18 Large-Scale Benchmark & GPU Acceleration Panel */}
      <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div>
            <h2 className="text-base font-semibold text-slate-100 flex items-center gap-2">
              <Gauge className="h-4 w-4 text-cyan-400" />
              Large-Scale Reconstruction Stress Benchmarks (200 / 500 / 1,000 Fragments)
            </h2>
            <p className="text-xs text-slate-400">
              Coarse-to-fine indexing, spatial hashing, hierarchical staging, resumable checkpoints, and GPU vs. CPU evaluation.
            </p>
          </div>
          <button
            type="button"
            disabled={stressMutation.isPending}
            onClick={() => stressMutation.mutate()}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-cyan-500/40 bg-cyan-500/15 hover:bg-cyan-500/25 disabled:opacity-50 text-xs font-medium text-cyan-200 cursor-pointer"
          >
            <Cpu className="h-3.5 w-3.5" />
            {stressMutation.isPending ? 'Running Benchmark…' : 'Run Scale Stress Benchmark'}
          </button>
        </div>

        {stressMutation.isError && (
          <div className="rounded-lg border border-rose-500/30 bg-rose-950/30 p-3 text-xs text-rose-200">
            Unable to load scale benchmark (sign-in may be required).
          </div>
        )}

        {stressMutation.data && (
          <div className="space-y-3">
            <div className="overflow-x-auto">
              <table className="w-full text-left text-xs text-slate-300">
                <thead>
                  <tr className="border-b border-slate-800 text-slate-400">
                    <th className="py-1.5 pr-3">Scale</th>
                    <th className="py-1.5 pr-3">Match (ms)</th>
                    <th className="py-1.5 pr-3">Solve (ms)</th>
                    <th className="py-1.5 pr-3">Total (ms)</th>
                    <th className="py-1.5 pr-3">Peak RAM</th>
                    <th className="py-1.5 pr-3">Recall</th>
                    <th className="py-1.5 pr-3">Placed</th>
                    <th className="py-1.5">RMSE (px)</th>
                  </tr>
                </thead>
                <tbody>
                  {stressMutation.data.results.map((r) => (
                    <tr key={r.fragmentCount} className="border-b border-slate-800/60">
                      <td className="py-1.5 pr-3 font-medium text-slate-100">{r.fragmentCount} frags</td>
                      <td className="py-1.5 pr-3">{r.matchingMs.toFixed(1)}</td>
                      <td className="py-1.5 pr-3">{r.solveMs.toFixed(1)}</td>
                      <td className="py-1.5 pr-3">{r.totalMs.toFixed(1)}</td>
                      <td className="py-1.5 pr-3">{r.peakMemoryMb.toFixed(2)} MB</td>
                      <td className="py-1.5 pr-3 text-emerald-300">{(r.trueNeighborRecall * 100).toFixed(1)}%</td>
                      <td className="py-1.5 pr-3">{(r.placedRatio * 100).toFixed(1)}%</td>
                      <td className="py-1.5 font-mono">{r.kabschRmsePx.toFixed(2)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>

            <div className="rounded-lg border border-slate-800 bg-slate-950/60 p-3 text-xs text-slate-300 space-y-1">
              <div className="font-medium text-cyan-300">
                GPU Evaluation: CUDA={stressMutation.data.gpuEvaluation.cudaAvailable ? 'Yes' : 'No'} · CPU 1k matrix prefilter ={' '}
                {stressMutation.data.gpuEvaluation.cpuMatrixPrefilterMs1000.toFixed(2)} ms
              </div>
              <div className="text-slate-400">{stressMutation.data.gpuEvaluation.engineeringDecision}</div>
              <div className="text-emerald-300 text-[11px]">
                Checkpoints Resumable: {stressMutation.data.checkpointResumabilityVerified ? 'Verified' : 'Pending'} ·
                Incremental Subgraph Reuse: {stressMutation.data.incrementalReuseVerified ? 'Verified' : 'Pending'}
              </div>
            </div>
          </div>
        )}
      </div>
    </div>
  );
}
