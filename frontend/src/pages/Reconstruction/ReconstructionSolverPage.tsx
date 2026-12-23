import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  AlertTriangle,
  ArrowLeft,
  CheckCircle2,
  GitBranch,
  Image as ImageIcon,
  Layers,
  Lock,
  Play,
  ShieldCheck,
  Sparkles,
  Unlock,
} from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import { fetchAuthorizedImageBlobUrl } from '../../services/fragmentsApi';
import { fetchProjectById, fetchProjectPages } from '../../services/projectsApi';
import {
  applyAlternativeLayout,
  fetchPageReconstructions,
  fetchReconstructionVersion,
  renderOriginalComposite,
  solvePageReconstruction,
} from '../../services/reconstructionApi';
import type {
  LockedPlacementAnchorRequest,
  PlacedFragmentPoseDto,
  ReconstructionVersionDetailDto,
} from '../../types/reconstruction';

const COMPONENT_COLORS = [
  '#38bdf8',
  '#34d399',
  '#c084fc',
  '#f472b6',
  '#fbbf24',
  '#fb7185',
];

function componentStroke(componentId: string): string {
  const num = parseInt(componentId.replace(/\D+/g, ''), 10);
  const idx = Number.isNaN(num) ? 0 : Math.max(0, num - 1);
  return COMPONENT_COLORS[idx % COMPONENT_COLORS.length];
}

export function ReconstructionSolverPage() {
  const { projectId = '' } = useParams();
  const queryClient = useQueryClient();

  const [selectedPageId, setSelectedPageId] = useState<string>('');
  const [selectedVersionId, setSelectedVersionId] = useState<string>('');
  const [previewAltIndex, setPreviewAltIndex] = useState<number>(0);
  const [viewMode, setViewMode] = useState<'svg' | 'original' | 'preview'>('svg');
  const [originalImgUrl, setOriginalImgUrl] = useState<string | null>(null);
  const [previewImgUrl, setPreviewImgUrl] = useState<string | null>(null);
  const [lockedIds, setLockedIds] = useState<Record<string, boolean>>({});
  const [error, setError] = useState<string | null>(null);
  const [feedback, setFeedback] = useState<string | null>(null);

  const projectQuery = useQuery({
    queryKey: ['project', projectId],
    queryFn: () => fetchProjectById(projectId),
    enabled: Boolean(projectId),
  });

  const pagesQuery = useQuery({
    queryKey: ['project-pages', projectId],
    queryFn: () => fetchProjectPages(projectId),
    enabled: Boolean(projectId),
  });

  useEffect(() => {
    if (!selectedPageId && pagesQuery.data && pagesQuery.data.length > 0) {
      setSelectedPageId(pagesQuery.data[0].id);
    }
  }, [pagesQuery.data, selectedPageId]);

  const versionsQuery = useQuery({
    queryKey: ['page-reconstructions', selectedPageId],
    queryFn: () => fetchPageReconstructions(selectedPageId),
    enabled: Boolean(selectedPageId),
  });

  useEffect(() => {
    if (versionsQuery.data && versionsQuery.data.length > 0 && !selectedVersionId) {
      setSelectedVersionId(versionsQuery.data[0].versionId);
    }
  }, [versionsQuery.data, selectedVersionId]);

  const detailQuery = useQuery({
    queryKey: ['reconstruction-version', selectedVersionId],
    queryFn: () => fetchReconstructionVersion(selectedVersionId),
    enabled: Boolean(selectedVersionId),
  });

  useEffect(() => {
    if (detailQuery.data) {
      const next: Record<string, boolean> = {};
      for (const p of detailQuery.data.placements) {
        if (p.isLocked) next[p.fragmentId] = true;
      }
      setLockedIds(next);
      setPreviewAltIndex(0);
      setViewMode(detailQuery.data.render ? 'original' : 'svg');
    }
  }, [detailQuery.data?.versionId]);

  useEffect(() => {
    const versionId = detailQuery.data?.versionId;
    const hasRender = Boolean(detailQuery.data?.render);
    if (!versionId || !hasRender) {
      setOriginalImgUrl(null);
      setPreviewImgUrl(null);
      return;
    }

    let active = true;
    const created: string[] = [];

    Promise.all([
      fetchAuthorizedImageBlobUrl(`/api/v1/reconstructions/${versionId}/original-image`),
      fetchAuthorizedImageBlobUrl(`/api/v1/reconstructions/${versionId}/preview-image`),
    ])
      .then(([origUrl, prevUrl]) => {
        created.push(origUrl, prevUrl);
        if (active) {
          setOriginalImgUrl(origUrl);
          setPreviewImgUrl(prevUrl);
        } else if (typeof URL.revokeObjectURL === 'function') {
          URL.revokeObjectURL(origUrl);
          URL.revokeObjectURL(prevUrl);
        }
      })
      .catch(() => {
        if (active) {
          setOriginalImgUrl(null);
          setPreviewImgUrl(null);
        }
      });

    return () => {
      active = false;
      if (typeof URL.revokeObjectURL === 'function') {
        for (const u of created) URL.revokeObjectURL(u);
      }
    };
  }, [detailQuery.data?.versionId, detailQuery.data?.render?.outputSha256]);

  const solveMutation = useMutation({
    mutationFn: async () => {
      const current = detailQuery.data;
      const anchors: LockedPlacementAnchorRequest[] = current
        ? current.placements
            .filter((p) => lockedIds[p.fragmentId])
            .map((p) => ({
              fragmentId: p.fragmentId,
              x: p.x,
              y: p.y,
              rotation: p.rotation,
              scale: p.scale,
              isVerified: true,
            }))
        : [];
      return solvePageReconstruction(selectedPageId, {
        useLockedAnchorsFromLatestVersion: anchors.length === 0,
        lockedAnchors: anchors.length > 0 ? anchors : undefined,
      });
    },
    onSuccess: async (detail: ReconstructionVersionDetailDto) => {
      setError(null);
      setFeedback(
        `Version ${detail.versionNumber} solved: ${detail.diagnostics.placedCount}/${detail.diagnostics.nodesTotal} fragments placed (${detail.diagnostics.componentCount} group${detail.diagnostics.componentCount === 1 ? '' : 's'}).`,
      );
      setSelectedVersionId(detail.versionId);
      setPreviewAltIndex(0);
      await queryClient.invalidateQueries({ queryKey: ['page-reconstructions', selectedPageId] });
      queryClient.setQueryData(['reconstruction-version', detail.versionId], detail);
    },
    onError: (err) => {
      setFeedback(null);
      setError(err instanceof ApiClientError ? err.message : 'Global reconstruction solve failed.');
    },
  });

  const applyAltMutation = useMutation({
    mutationFn: (layoutIndex: number) => applyAlternativeLayout(selectedVersionId, { layoutIndex }),
    onSuccess: async (detail) => {
      setError(null);
      setFeedback(`Saved alternative layout as immutable Version ${detail.versionNumber}.`);
      setSelectedVersionId(detail.versionId);
      setPreviewAltIndex(0);
      await queryClient.invalidateQueries({ queryKey: ['page-reconstructions', selectedPageId] });
      queryClient.setQueryData(['reconstruction-version', detail.versionId], detail);
    },
    onError: (err) => {
      setFeedback(null);
      setError(err instanceof ApiClientError ? err.message : 'Failed to apply alternative layout.');
    },
  });

  const renderOriginalMutation = useMutation({
    mutationFn: () => renderOriginalComposite(selectedVersionId),
    onSuccess: async (res) => {
      setError(null);
      const v = res.renderedVersion;
      setFeedback(
        `Rendered immutable original-pixel composite Version ${v.versionNumber} (${res.render.pixelProvenanceSummary.traceablePixels.toLocaleString()} traceable pixels).`,
      );
      setSelectedVersionId(v.versionId);
      setViewMode('original');
      await queryClient.invalidateQueries({ queryKey: ['page-reconstructions', selectedPageId] });
      queryClient.setQueryData(['reconstruction-version', v.versionId], v);
    },
    onError: (err) => {
      setFeedback(null);
      setError(err instanceof ApiClientError ? err.message : 'Original-pixel rendering failed.');
    },
  });

  function togglePin(p: PlacedFragmentPoseDto) {
    setLockedIds((prev) => ({
      ...prev,
      [p.fragmentId]: !prev[p.fragmentId],
    }));
  }

  const pages = pagesQuery.data ?? [];
  const versions = versionsQuery.data ?? [];
  const detail = detailQuery.data;

  const activeAlternative =
    detail && detail.alternatives.length > 0
      ? detail.alternatives.find((a) => a.layoutIndex === previewAltIndex) ?? detail.alternatives[0]
      : null;

  const displayedPlacements = activeAlternative ? activeAlternative.placements : detail?.placements ?? [];
  const displayedUnplaced = activeAlternative ? activeAlternative.unplacedFragments : detail?.unplacedFragments ?? [];
  const displayedBounds = activeAlternative ? activeAlternative.canvasBounds : detail?.canvasBounds;

  const vbW = Math.max(displayedBounds?.width ?? 800, 200);
  const vbH = Math.max(displayedBounds?.height ?? 600, 200);
  const vbMinX = displayedBounds?.minX ?? 0;
  const vbMinY = displayedBounds?.minY ?? 0;

  return (
    <div className="max-w-7xl mx-auto space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div className="space-y-1">
          <Link
            to={`/projects/${projectId}`}
            className="inline-flex items-center gap-1.5 text-xs text-indigo-300 hover:text-indigo-200"
          >
            <ArrowLeft className="h-3.5 w-3.5" />
            Back to {projectQuery.data?.name ?? 'Project'}
          </Link>
          <div className="flex items-center gap-2.5">
            <GitBranch className="h-5 w-5 text-cyan-400" />
            <h1 className="text-2xl font-semibold text-slate-100">Global Layout Solver</h1>
          </div>
          <p className="text-xs text-slate-400">
            Assembles pairwise candidates into globally consistent components, detects cycles/overlaps, preserves locked anchors, and leaves uncertain fragments unplaced.
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          <Link
            to={`/projects/${projectId}/matches`}
            className="inline-flex items-center gap-1.5 px-3 py-2 rounded-lg border border-purple-500/40 bg-purple-500/15 hover:bg-purple-500/25 text-xs font-medium text-purple-200 transition"
          >
            <Layers className="h-3.5 w-3.5" />
            Candidate Matches
          </Link>

          <select
            aria-label="Select page"
            value={selectedPageId}
            onChange={(e) => {
              setSelectedPageId(e.target.value);
              setSelectedVersionId('');
            }}
            className="rounded-lg border border-slate-700 bg-slate-900 px-3 py-2 text-xs text-slate-100"
          >
            {pages.map((p) => (
              <option key={p.id} value={p.id}>
                Page {p.pageNumber} ({p.pageSize ?? 'Custom'})
              </option>
            ))}
          </select>

          <button
            type="button"
            disabled={!selectedPageId || solveMutation.isPending}
            onClick={() => solveMutation.mutate()}
            className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-cyan-600 hover:bg-cyan-500 disabled:opacity-50 text-xs font-medium text-white transition cursor-pointer"
          >
            <Play className="h-3.5 w-3.5" />
            {solveMutation.isPending ? 'Solving Layout...' : 'Run Global Solver'}
          </button>

          <button
            type="button"
            disabled={!selectedVersionId || !detail || detail.placements.length === 0 || renderOriginalMutation.isPending}
            onClick={() => renderOriginalMutation.mutate()}
            className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-emerald-600 hover:bg-emerald-500 disabled:opacity-50 text-xs font-medium text-white transition cursor-pointer"
          >
            <ImageIcon className="h-3.5 w-3.5" />
            {renderOriginalMutation.isPending ? 'Rendering Original...' : 'Render Original Composite'}
          </button>

          <Link
            to={`/projects/${projectId}/editor`}
            className="inline-flex items-center gap-1.5 px-3 py-2 rounded-lg border border-amber-500/40 bg-amber-500/15 hover:bg-amber-500/25 text-xs font-medium text-amber-200 transition"
          >
            Open Manual Editor
          </Link>
          <Link
            to={`/projects/${projectId}/export`}
            className="inline-flex items-center gap-1.5 px-3 py-2 rounded-lg border border-emerald-500/40 bg-emerald-500/15 hover:bg-emerald-500/25 text-xs font-medium text-emerald-200 transition"
          >
            Enhance & Export
          </Link>
        </div>
      </div>

      {feedback && (
        <div className="rounded-lg border border-emerald-500/30 bg-emerald-950/30 px-3 py-2 text-sm text-emerald-200">
          {feedback}
        </div>
      )}
      {error && (
        <div className="rounded-lg border border-rose-500/30 bg-rose-950/40 px-3 py-2 text-sm text-rose-200">
          {error}
        </div>
      )}

      {versions.length > 0 && (
        <div className="flex flex-wrap items-center gap-2">
          <span className="text-xs font-medium text-slate-400">Immutable Versions:</span>
          {versions.map((v) => (
            <button
              key={v.versionId}
              type="button"
              onClick={() => setSelectedVersionId(v.versionId)}
              className={`px-3 py-1.5 rounded-lg border text-xs transition cursor-pointer ${
                v.versionId === selectedVersionId
                  ? 'border-cyan-400 bg-cyan-500/20 text-cyan-200 font-medium'
                  : 'border-slate-700 bg-slate-900/70 text-slate-300 hover:border-slate-600'
              }`}
            >
              v{v.versionNumber} ({v.placedCount}/{v.placedCount + v.unplacedCount} placed){v.hasOriginalOutput ? ' • Original PNG' : ''}
            </button>
          ))}
        </div>
      )}

      {!detail && versions.length === 0 && (
        <div className="rounded-xl border border-slate-800 bg-slate-900/40 p-8 text-center text-sm text-slate-400">
          No global reconstruction version yet. Click <span className="text-cyan-300 font-medium">Run Global Solver</span> to assemble fragment poses and inspect diagnostics.
        </div>
      )}

      {detail && (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
          {/* Left 2 Columns: SVG Layout Proposal Map & Alternatives */}
          <div className="lg:col-span-2 space-y-4">
            <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  <Sparkles className="h-4 w-4 text-cyan-400" />
                  <h2 className="text-sm font-semibold text-slate-100">
                    Layout Proposal v{detail.versionNumber}
                  </h2>
                  {displayedBounds?.inferredFromPageSettings && (
                    <span className="text-[11px] px-2 py-0.5 rounded bg-slate-800 text-slate-300">
                      Page Target: {displayedBounds.targetPageWidth}x{displayedBounds.targetPageHeight}
                    </span>
                  )}
                </div>

                {detail.alternatives.length > 1 && (
                  <div className="flex items-center gap-2">
                    <span className="text-xs text-slate-400">Alternatives:</span>
                    {detail.alternatives.map((alt) => (
                      <button
                        key={alt.layoutIndex}
                        type="button"
                        onClick={() => setPreviewAltIndex(alt.layoutIndex)}
                        className={`px-2.5 py-1 rounded text-xs border transition cursor-pointer ${
                          previewAltIndex === alt.layoutIndex
                            ? 'border-indigo-400 bg-indigo-500/20 text-indigo-200'
                            : 'border-slate-700 bg-slate-950 text-slate-400 hover:text-slate-200'
                        }`}
                      >
                        Layout #{alt.layoutIndex + 1} ({Math.round(alt.globalScore * 100)}%)
                      </button>
                    ))}
                    {previewAltIndex !== 0 && (
                      <button
                        type="button"
                        disabled={applyAltMutation.isPending}
                        onClick={() => applyAltMutation.mutate(previewAltIndex)}
                        className="px-2.5 py-1 rounded bg-emerald-600 hover:bg-emerald-500 text-xs font-medium text-white cursor-pointer"
                      >
                        Save as New Version
                      </button>
                    )}
                  </div>
                )}
              </div>

              <div className="flex flex-wrap items-center gap-2">
                {detail.render && (
                  <div className="inline-flex rounded-lg border border-slate-700 bg-slate-950 p-0.5 text-xs">
                    <button
                      type="button"
                      onClick={() => setViewMode('original')}
                      className={`px-2.5 py-1 rounded-md cursor-pointer transition ${
                        viewMode === 'original' ? 'bg-emerald-600 text-white font-medium' : 'text-slate-300 hover:text-white'
                      }`}
                    >
                      Original Composite PNG
                    </button>
                    <button
                      type="button"
                      onClick={() => setViewMode('preview')}
                      className={`px-2.5 py-1 rounded-md cursor-pointer transition ${
                        viewMode === 'preview' ? 'bg-indigo-600 text-white font-medium' : 'text-slate-300 hover:text-white'
                      }`}
                    >
                      Diagnostics Preview PNG
                    </button>
                    <button
                      type="button"
                      onClick={() => setViewMode('svg')}
                      className={`px-2.5 py-1 rounded-md cursor-pointer transition ${
                        viewMode === 'svg' ? 'bg-cyan-600 text-white font-medium' : 'text-slate-300 hover:text-white'
                      }`}
                    >
                      Layout Map SVG
                    </button>
                  </div>
                )}

                {detail.render && viewMode === 'original' && (
                  <div className="w-full rounded-lg border border-slate-800 bg-[radial-gradient(#1e293b_1px,transparent_1px)] [background-size:12px_12px] bg-slate-950 p-3 flex items-center justify-center min-h-80">
                    {originalImgUrl ? (
                      <img
                        src={originalImgUrl}
                        alt={`Original pixel composite v${detail.versionNumber}`}
                        className="max-h-96 object-contain"
                      />
                    ) : (
                      <span className="text-xs text-slate-400">Loading original composite image...</span>
                    )}
                  </div>
                )}

                {detail.render && viewMode === 'preview' && (
                  <div className="w-full rounded-lg border border-slate-800 bg-slate-950 p-3 flex items-center justify-center min-h-80">
                    {previewImgUrl ? (
                      <img
                        src={previewImgUrl}
                        alt={`Diagnostics preview v${detail.versionNumber}`}
                        className="max-h-96 object-contain"
                      />
                    ) : (
                      <span className="text-xs text-slate-400">Loading diagnostics preview...</span>
                    )}
                  </div>
                )}
              </div>

              {(!detail.render || viewMode === 'svg') && (
              <div className="rounded-lg border border-slate-800 bg-slate-950 p-3 overflow-hidden">
                <svg
                  viewBox={`${vbMinX} ${vbMinY} ${vbW} ${vbH}`}
                  className="w-full h-80 bg-slate-950"
                  role="img"
                  aria-label="Global fragment layout map"
                >
                  <rect
                    x={vbMinX}
                    y={vbMinY}
                    width={vbW}
                    height={vbH}
                    fill="none"
                    stroke="#1e293b"
                    strokeWidth={Math.max(2, vbW * 0.004)}
                    strokeDasharray="8 6"
                  />
                  {displayedPlacements.map((p) => {
                    const color = componentStroke(p.componentId);
                    const fontSize = Math.max(12, vbW * 0.022);
                    const boxSize = Math.max(64, vbW * 0.11);
                    return (
                      <g
                        key={p.fragmentId}
                        transform={`translate(${p.x}, ${p.y}) rotate(${p.rotation})`}
                      >
                        <rect
                          x={0}
                          y={0}
                          width={boxSize}
                          height={boxSize * 0.8}
                          rx={4}
                          fill={`${color}22`}
                          stroke={p.isLocked ? '#facc15' : color}
                          strokeWidth={p.isLocked ? 3 : 2}
                        />
                        <text
                          x={6}
                          y={fontSize + 4}
                          fill="#f8fafc"
                          fontSize={fontSize}
                          fontFamily="monospace"
                        >
                          {p.fragmentCode}
                        </text>
                        <text
                          x={6}
                          y={fontSize * 2 + 6}
                          fill="#94a3b8"
                          fontSize={fontSize * 0.78}
                        >
                          {Math.round(p.confidence * 100)}% ({p.placementSource})
                        </text>
                      </g>
                    );
                  })}
                </svg>
              </div>
              )}
              <p className="text-[11px] text-slate-400">
                Canvas bounds: {Math.round(displayedBounds?.width ?? 0)} x {Math.round(displayedBounds?.height ?? 0)} px.
                Toggle lock pins below before clicking <span className="text-slate-200">Run Global Solver</span> to keep manual anchors fixed in the next immutable version.
              </p>
            </div>

            {/* Placed Fragments & Anchor Pinning Table */}
            <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-3">
              <h3 className="text-sm font-semibold text-slate-100">
                Placed Fragments ({displayedPlacements.length})
              </h3>
              <div className="grid grid-cols-1 md:grid-cols-2 gap-2.5">
                {displayedPlacements.map((p) => {
                  const pinned = Boolean(lockedIds[p.fragmentId]);
                  return (
                    <div
                      key={p.fragmentId}
                      className="rounded-lg border border-slate-800 bg-slate-950/70 p-3 flex items-center justify-between gap-2 text-xs"
                    >
                      <div className="space-y-1">
                        <div className="flex items-center gap-2">
                          <span className="font-mono font-semibold text-slate-100">{p.fragmentCode}</span>
                          <span className="px-1.5 py-0.5 rounded bg-slate-800 text-[10px] text-slate-300">
                            {p.componentId}
                          </span>
                          <span className="px-1.5 py-0.5 rounded bg-cyan-500/15 text-[10px] text-cyan-300">
                            {p.placementSource}
                          </span>
                        </div>
                        <div className="text-[11px] text-slate-400">
                          pos ({p.x.toFixed(1)}, {p.y.toFixed(1)}) rot {p.rotation.toFixed(1)}° conf {Math.round(p.confidence * 100)}%
                        </div>
                        {p.needsReview && p.reviewReasons.length > 0 && (
                          <div className="text-[10px] text-amber-300">
                            Review: {p.reviewReasons.join(', ')}
                          </div>
                        )}
                      </div>
                      <button
                        type="button"
                        onClick={() => togglePin(p)}
                        title={pinned ? 'Unpin anchor for next solve' : 'Pin anchor for next solve'}
                        className={`inline-flex items-center gap-1 px-2.5 py-1.5 rounded border text-[11px] transition cursor-pointer ${
                          pinned
                            ? 'border-amber-400/50 bg-amber-500/15 text-amber-200'
                            : 'border-slate-700 bg-slate-900 text-slate-300 hover:border-slate-500'
                        }`}
                      >
                        {pinned ? <Lock className="h-3 w-3" /> : <Unlock className="h-3 w-3" />}
                        {pinned ? 'Pinned' : 'Pin'}
                      </button>
                    </div>
                  );
                })}
              </div>
            </div>
          </div>

          {/* Right Column: Diagnostics, Contradictions & Unplaced Fragments */}
          <div className="space-y-4">
            <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-3 text-xs">
              <div className="flex items-center justify-between">
                <h2 className="text-sm font-semibold text-slate-100">Solver Diagnostics</h2>
                {detail.diagnostics.requiresManualReview ? (
                  <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded bg-amber-500/15 text-amber-300 border border-amber-500/30 text-[11px]">
                    <AlertTriangle className="h-3 w-3" /> Review Recommended
                  </span>
                ) : (
                  <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded bg-emerald-500/15 text-emerald-300 border border-emerald-500/30 text-[11px]">
                    <CheckCircle2 className="h-3 w-3" /> Consistent
                  </span>
                )}
              </div>

              <div className="grid grid-cols-2 gap-2">
                <div className="rounded bg-slate-950 p-2.5 border border-slate-800">
                  <div className="text-[11px] text-slate-400">Placed / Total</div>
                  <div className="text-base font-semibold text-slate-100">
                    {detail.diagnostics.placedCount} / {detail.diagnostics.nodesTotal}
                  </div>
                </div>
                <div className="rounded bg-slate-950 p-2.5 border border-slate-800">
                  <div className="text-[11px] text-slate-400">Consistency</div>
                  <div className="text-base font-semibold text-cyan-300">
                    {Math.round(detail.diagnostics.globalConsistencyScore * 100)}%
                  </div>
                </div>
                <div className="rounded bg-slate-950 p-2.5 border border-slate-800">
                  <div className="text-[11px] text-slate-400">Partial Groups</div>
                  <div className="text-base font-semibold text-slate-100">{detail.diagnostics.componentCount}</div>
                </div>
                <div className="rounded bg-slate-950 p-2.5 border border-slate-800">
                  <div className="text-[11px] text-slate-400">Mean Seam Gap</div>
                  <div className="text-base font-semibold text-slate-100">
                    {detail.diagnostics.meanSeamResidualPx.toFixed(1)} px
                  </div>
                </div>
              </div>

              <div className="text-[11px] text-slate-400 space-y-0.5">
                <div>Cycle contradictions: {detail.diagnostics.cycleContradictions}</div>
                <div>Overlap conflicts prevented: {detail.diagnostics.overlapConflicts}</div>
                <div>Locked manual anchors: {detail.diagnostics.lockedAnchorCount}</div>
                <div>Accepted edges used: {detail.diagnostics.acceptedEdgesUsed}</div>
              </div>
            </div>

            {detail.contradictions.length > 0 && (
              <div className="rounded-xl border border-amber-500/30 bg-amber-950/20 p-4 space-y-2 text-xs">
                <h3 className="text-sm font-semibold text-amber-200">
                  Contradictions Detected ({detail.contradictions.length})
                </h3>
                {detail.contradictions.map((c, idx) => (
                  <div key={`${c.kind}-${idx}`} className="rounded bg-slate-950/80 border border-slate-800 p-2.5 space-y-1">
                    <div className="font-medium text-amber-300">{c.kind}</div>
                    <p className="text-[11px] text-slate-300">{c.details}</p>
                    <div className="text-[10px] text-slate-500">Action: {c.resolutionAction}</div>
                  </div>
                ))}
              </div>
            )}

            <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-2 text-xs">
              <h3 className="text-sm font-semibold text-slate-100">
                Unplaced / Uncertain Fragments ({displayedUnplaced.length})
              </h3>
              {displayedUnplaced.length === 0 ? (
                <p className="text-[11px] text-slate-400">All fragments were placed cleanly.</p>
              ) : (
                displayedUnplaced.map((u) => (
                  <div key={u.fragmentId} className="rounded bg-slate-950/70 border border-slate-800 p-2.5 space-y-0.5">
                    <div className="font-mono font-semibold text-slate-200">{u.fragmentCode}</div>
                    <div className="text-[11px] text-amber-300">Reason: {u.reason}</div>
                    {u.bestCandidateScore !== null && (
                      <div className="text-[10px] text-slate-400">
                        Best candidate score: {Math.round(u.bestCandidateScore * 100)}%
                      </div>
                    )}
                  </div>
                ))
              )}
            </div>

            {detail.render && (
              <div className="rounded-xl border border-emerald-500/30 bg-slate-900/70 p-4 space-y-3 text-xs">
                <div className="flex items-center justify-between">
                  <span className="inline-flex items-center gap-1.5 font-semibold text-slate-100 text-sm">
                    <ShieldCheck className="h-4 w-4 text-emerald-400" />
                    Validation & Pixel Provenance
                  </span>
                  <span
                    className={`px-2 py-0.5 rounded border text-[11px] ${
                      detail.render.validationReport.isValid
                        ? 'border-emerald-500/40 bg-emerald-500/15 text-emerald-300'
                        : 'border-amber-500/40 bg-amber-500/15 text-amber-300'
                    }`}
                  >
                    {detail.render.validationReport.isValid ? 'Valid Composite' : 'Review Flags'}
                  </span>
                </div>

                <div className="grid grid-cols-2 gap-2 text-[11px]">
                  <div className="rounded bg-slate-950 p-2 border border-slate-800">
                    <div className="text-slate-400">Traceable Pixels</div>
                    <div className="font-semibold text-emerald-300">
                      {detail.render.pixelProvenanceSummary.traceablePixels.toLocaleString()} / {detail.render.pixelProvenanceSummary.totalVisiblePixels.toLocaleString()}
                    </div>
                  </div>
                  <div className="rounded bg-slate-950 p-2 border border-slate-800">
                    <div className="text-slate-400">Transparent Gaps</div>
                    <div className="font-semibold text-slate-100">
                      {Math.round(detail.render.validationReport.missingGapRatio * 100)}%
                    </div>
                  </div>
                  <div className="rounded bg-slate-950 p-2 border border-slate-800">
                    <div className="text-slate-400">Overlap Pixels</div>
                    <div className="font-semibold text-slate-100">
                      {detail.render.validationReport.overlapPixelCount.toLocaleString()}
                    </div>
                  </div>
                  <div className="rounded bg-slate-950 p-2 border border-slate-800">
                    <div className="text-slate-400">Raster Size</div>
                    <div className="font-semibold text-slate-100">
                      {detail.render.canvasWidth} x {detail.render.canvasHeight}
                    </div>
                  </div>
                </div>

                <div className="space-y-1">
                  {detail.render.validationReport.checks.map((chk) => (
                    <div key={chk.checkName} className="rounded bg-slate-950/70 border border-slate-800 px-2.5 py-1.5 flex items-start justify-between gap-2">
                      <div>
                        <div className="font-mono text-[11px] text-slate-200">{chk.checkName}</div>
                        <div className="text-[10px] text-slate-400">{chk.details}</div>
                      </div>
                      <span className={`text-[10px] px-1.5 py-0.5 rounded ${chk.passed ? 'bg-emerald-500/15 text-emerald-300' : 'bg-rose-500/15 text-rose-300'}`}>
                        {chk.passed ? 'PASS' : 'FAIL'}
                      </span>
                    </div>
                  ))}
                </div>

                <div className="text-[10px] text-slate-400 space-y-0.5 border-t border-slate-800 pt-2">
                  <div>Output SHA-256: <span className="font-mono text-slate-300">{detail.render.outputSha256.slice(0, 16)}...</span></div>
                  <div>Source Uploads: <span className="font-mono text-slate-300">{detail.render.pixelProvenanceSummary.uniqueSourceChecksums.length} checksum(s) verified</span></div>
                </div>
              </div>
            )}
          </div>
        </div>
      )}
    </div>
  );
}
