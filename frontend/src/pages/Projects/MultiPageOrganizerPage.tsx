import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  AlertTriangle,
  ArrowDown,
  ArrowLeft,
  ArrowUp,
  BookOpenCheck,
  CheckCircle2,
  FlipHorizontal2,
  Layers,
  Sparkles,
} from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import { analyzeMultiPageProject, applyMultiPageGrouping } from '../../services/multiPageApi';
import { fetchProjectById, fetchProjectPages } from '../../services/projectsApi';
import type { MultiPageIntelligenceDto } from '../../types/multiPage';

export function MultiPageOrganizerPage() {
  const { projectId = '' } = useParams();
  const queryClient = useQueryClient();

  const [minConfidence, setMinConfidence] = useState<number>(0.58);
  const [allowFrontBack, setAllowFrontBack] = useState<boolean>(true);
  const [analysis, setAnalysis] = useState<MultiPageIntelligenceDto | null>(null);
  const [manualTargets, setManualTargets] = useState<Record<string, string | null>>({});
  const [orderedPageIds, setOrderedPageIds] = useState<string[]>([]);
  const [feedback, setFeedback] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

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
    if (pagesQuery.data && orderedPageIds.length === 0) {
      setOrderedPageIds(pagesQuery.data.map((p) => p.id));
    }
  }, [pagesQuery.data, orderedPageIds.length]);

  const analyzeMutation = useMutation({
    mutationFn: () =>
      analyzeMultiPageProject(projectId, {
        minAssignmentConfidence: minConfidence,
        allowFrontBackDetection: allowFrontBack,
      }),
    onSuccess: (res) => {
      setError(null);
      setAnalysis(res);
      const nextMap: Record<string, string | null> = {};
      for (const a of res.assignments) {
        nextMap[a.fragmentId] = a.status === 'assigned' ? a.suggestedPageId : null;
      }
      setManualTargets(nextMap);

      // Reorder existing project pages according to inferred suggested cluster sequence where mapped
      if (res.clusters.length > 0 && res.existingPages.length > 0) {
        const mappedOrder = res.clusters
          .map((c) => c.mappedPageId)
          .filter((id): id is string => Boolean(id));
        const remaining = res.existingPages
          .map((p) => p.id)
          .filter((id) => !mappedOrder.includes(id));
        const combined = [...mappedOrder, ...remaining];
        if (combined.length === res.existingPages.length) {
          setOrderedPageIds(combined);
        }
      } else {
        setOrderedPageIds(res.existingPages.map((p) => p.id));
      }

      setFeedback(
        `Analyzed ${res.diagnostics.totalFragments} fragments into ${res.diagnostics.clusterCount} cluster(s); kept ${res.diagnostics.unassignedCount} uncertain fragment(s) unassigned.`,
      );
    },
    onError: (err) => {
      setFeedback(null);
      setError(err instanceof ApiClientError ? err.message : 'Multi-page analysis failed.');
    },
  });

  const applyMutation = useMutation({
    mutationFn: () => {
      const overrides = Object.entries(manualTargets).map(([fragmentId, targetPageId]) => ({
        fragmentId,
        targetPageId,
      }));
      return applyMultiPageGrouping(projectId, {
        assignments: overrides,
        orderedPageIds: orderedPageIds.length > 1 ? orderedPageIds : undefined,
      });
    },
    onSuccess: async (res) => {
      setError(null);
      setFeedback(
        `Applied manual grouping: ${res.reassignedCount} fragment(s) moved, ${res.unassignedKeptCount} kept unassigned, ${res.updatedPages.length} page(s) ordered.`,
      );
      await queryClient.invalidateQueries({ queryKey: ['project-pages', projectId] });
      await queryClient.invalidateQueries({ queryKey: ['project', projectId] });
    },
    onError: (err) => {
      setFeedback(null);
      setError(err instanceof ApiClientError ? err.message : 'Failed to apply multi-page grouping.');
    },
  });

  function movePageOrder(idx: number, delta: number) {
    const target = idx + delta;
    if (target < 0 || target >= orderedPageIds.length) return;
    const copy = [...orderedPageIds];
    [copy[idx], copy[target]] = [copy[target], copy[idx]];
    setOrderedPageIds(copy);
  }

  const pages = pagesQuery.data ?? [];

  return (
    <div className="max-w-7xl mx-auto space-y-6">
      {/* Header */}
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div className="space-y-1">
          <Link to={`/projects/${projectId}`} className="inline-flex items-center gap-1 text-xs text-indigo-300 hover:text-indigo-200">
            <ArrowLeft className="h-3.5 w-3.5" />
            {projectQuery.data?.name ?? 'Back to Project'}
          </Link>
          <div className="flex items-center gap-2">
            <Layers className="h-5 w-5 text-violet-400" />
            <h1 className="text-2xl font-semibold text-slate-100">Multi-Page Clustering & Sequence Review</h1>
          </div>
          <p className="text-xs text-slate-400">
            Group fragments across pages using paper tone, visual style, dimensions, headers/footers, and content clues. Uncertain fragments remain unassigned unless manually overridden.
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-3 text-xs">
          <label className="flex items-center gap-2 text-slate-300">
            <span>Min Confidence ({minConfidence.toFixed(2)})</span>
            <input
              type="range"
              aria-label="Minimum assignment confidence"
              min={0.3}
              max={0.9}
              step={0.05}
              value={minConfidence}
              onChange={(e) => setMinConfidence(Number(e.target.value))}
            />
          </label>
          <label className="inline-flex items-center gap-1.5 text-slate-300 cursor-pointer">
            <input
              type="checkbox"
              checked={allowFrontBack}
              onChange={(e) => setAllowFrontBack(e.target.checked)}
            />
            Front/Back clues
          </label>
          <button
            type="button"
            disabled={analyzeMutation.isPending}
            onClick={() => analyzeMutation.mutate()}
            className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-violet-600 hover:bg-violet-500 disabled:opacity-50 font-medium text-white cursor-pointer"
          >
            <Sparkles className="h-3.5 w-3.5" />
            {analyzeMutation.isPending ? 'Analyzing Pages...' : 'Analyze Multi-Page Grouping'}
          </button>
        </div>
      </div>

      {feedback && (
        <div className="rounded-lg border border-emerald-500/30 bg-emerald-950/30 px-3 py-2 text-xs text-emerald-200">
          {feedback}
        </div>
      )}
      {error && (
        <div className="rounded-lg border border-rose-500/30 bg-rose-950/40 px-3 py-2 text-xs text-rose-200">
          {error}
        </div>
      )}

      <div className="grid grid-cols-1 lg:grid-cols-12 gap-6">
        {/* Left: Clusters, Templates, Front/Back & Page Order */}
        <div className="lg:col-span-5 space-y-4 text-xs">
          {/* Page Sequence Controls */}
          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-3">
            <div className="flex items-center gap-2">
              <BookOpenCheck className="h-4 w-4 text-cyan-400" />
              <h2 className="text-sm font-semibold text-slate-100">Document Page Sequence ({orderedPageIds.length})</h2>
            </div>
            {orderedPageIds.length === 0 ? (
              <p className="text-slate-400">No pages loaded yet.</p>
            ) : (
              <div className="space-y-1.5">
                {orderedPageIds.map((pid, idx) => {
                  const pg = pages.find((x) => x.id === pid);
                  const cl = analysis?.clusters.find((c) => c.mappedPageId === pid);
                  return (
                    <div key={pid} className="flex items-center justify-between rounded-lg border border-slate-800 bg-slate-950 px-3 py-2">
                      <div className="space-y-0.5">
                        <div className="font-medium text-slate-100">
                          Position #{idx + 1} — Original Page {pg?.pageNumber ?? idx + 1}
                          {cl && (
                            <span className="ml-2 text-[10px] px-1.5 py-0.5 rounded bg-violet-500/20 text-violet-200">
                              {cl.clusterId} ({Math.round(cl.orderingConfidence * 100)}% ord conf)
                            </span>
                          )}
                        </div>
                        {cl && cl.orderingClues.length > 0 && (
                          <div className="text-[11px] text-slate-400">{cl.orderingClues.join(' • ')}</div>
                        )}
                      </div>
                      <div className="flex items-center gap-1">
                        <button type="button" onClick={() => movePageOrder(idx, -1)} className="p-1 text-slate-400 hover:text-white cursor-pointer" title="Move page up">
                          <ArrowUp className="h-3.5 w-3.5" />
                        </button>
                        <button type="button" onClick={() => movePageOrder(idx, 1)} className="p-1 text-slate-400 hover:text-white cursor-pointer" title="Move page down">
                          <ArrowDown className="h-3.5 w-3.5" />
                        </button>
                      </div>
                    </div>
                  );
                })}
              </div>
            )}

            <button
              type="button"
              disabled={!analysis || applyMutation.isPending}
              onClick={() => applyMutation.mutate()}
              className="w-full inline-flex items-center justify-center gap-1.5 px-4 py-2 rounded-lg bg-emerald-600 hover:bg-emerald-500 disabled:opacity-50 font-medium text-white cursor-pointer"
            >
              <CheckCircle2 className="h-3.5 w-3.5" />
              {applyMutation.isPending ? 'Saving Overrides...' : 'Apply Grouping & Page Order'}
            </button>
          </div>

          {/* Recurring Headers, Footers & Front/Back Clues */}
          {analysis && (
            <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-3">
              <h2 className="text-sm font-semibold text-slate-100">Detected Templates & Front/Back Evidence</h2>
              {analysis.detectedPatterns.length === 0 ? (
                <p className="text-slate-400">No repeated headers or footers detected across pages.</p>
              ) : (
                <div className="space-y-1.5">
                  {analysis.detectedPatterns.map((p, idx) => (
                    <div key={`${p.role}-${idx}`} className="rounded border border-slate-800 bg-slate-950 px-2.5 py-1.5">
                      <span className="uppercase text-[10px] font-semibold text-indigo-300 mr-2">{p.role}</span>
                      <span className="text-slate-200">"{p.normalizedText}"</span>
                      <span className="ml-2 text-[11px] text-slate-400">({p.occurrenceCount}x across {p.clusterIds.join(', ')})</span>
                    </div>
                  ))}
                </div>
              )}

              {analysis.frontBackLinks.length > 0 && (
                <div className="space-y-1.5 border-t border-slate-800 pt-2">
                  <div className="inline-flex items-center gap-1 text-amber-300 font-medium">
                    <FlipHorizontal2 className="h-3.5 w-3.5" /> Front/Back Candidates
                  </div>
                  {analysis.frontBackLinks.map((fb, idx) => (
                    <div key={idx} className="rounded border border-amber-500/30 bg-amber-950/20 px-2.5 py-1.5 text-[11px] text-amber-200">
                      Front {fb.suggestedFrontClusterId} ↔ Back {fb.suggestedBackClusterId} ({Math.round(fb.confidence * 100)}%) — {fb.evidence.join('; ')}
                    </div>
                  ))}
                </div>
              )}
            </div>
          )}
        </div>

        {/* Right: Fragment Assignments & Uncertain Unassigned Review */}
        <div className="lg:col-span-7 space-y-4 text-xs">
          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-3">
            <h2 className="text-sm font-semibold text-slate-100">
              Fragment Page Assignments & Explainable Clues ({analysis?.assignments.length ?? 0})
            </h2>
            {!analysis ? (
              <p className="text-slate-400">Click "Analyze Multi-Page Grouping" to inspect cluster suggestions, confidence scores, and manual overrides.</p>
            ) : (
              <div className="space-y-2">
                {analysis.assignments.map((a) => {
                  const isUncertain = a.status === 'unassigned_uncertain';
                  const currentVal = manualTargets[a.fragmentId] ?? '';
                  return (
                    <div
                      key={a.fragmentId}
                      className={`rounded-lg border p-3 space-y-1.5 ${
                        isUncertain ? 'border-amber-500/40 bg-amber-950/15' : 'border-slate-800 bg-slate-950/70'
                      }`}
                    >
                      <div className="flex flex-wrap items-center justify-between gap-2">
                        <div className="flex items-center gap-2">
                          <span className="font-mono font-semibold text-slate-100">{a.fragmentCode}</span>
                          {isUncertain ? (
                            <span className="inline-flex items-center gap-1 px-1.5 py-0.5 rounded bg-amber-500/20 text-[10px] text-amber-200 font-medium">
                              <AlertTriangle className="h-3 w-3" /> Unassigned (Uncertain {Math.round(a.confidence * 100)}%)
                            </span>
                          ) : (
                            <span className="px-1.5 py-0.5 rounded bg-emerald-500/15 text-[10px] text-emerald-300 font-medium">
                              {a.suggestedClusterId} ({Math.round(a.confidence * 100)}%)
                            </span>
                          )}
                        </div>

                        <select
                          aria-label={`Assign page for ${a.fragmentCode}`}
                          value={currentVal}
                          onChange={(e) =>
                            setManualTargets((prev) => ({
                              ...prev,
                              [a.fragmentId]: e.target.value ? e.target.value : null,
                            }))
                          }
                          className="rounded border border-slate-700 bg-slate-900 px-2.5 py-1 text-slate-100"
                        >
                          <option value="">Keep Unassigned (Manual Review)</option>
                          {pages.map((pg) => (
                            <option key={pg.id} value={pg.id}>
                              Page {pg.pageNumber} ({pg.pageSize ?? 'Custom'})
                            </option>
                          ))}
                        </select>
                      </div>

                      {a.uncertaintyReason && (
                        <div className="text-[11px] text-amber-300">Reason: {a.uncertaintyReason}</div>
                      )}

                      <div className="text-[11px] text-slate-400">
                        Clues: {a.clues.map((c) => c.summary).join(' • ')}
                      </div>
                    </div>
                  );
                })}
              </div>
            )}
          </div>
        </div>
      </div>
    </div>
  );
}
