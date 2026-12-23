import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  ArrowLeft,
  Check,
  GitCompare,
  Layers,
  Play,
  ThumbsDown,
  X,
} from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import { fetchProjectById, fetchProjectPages } from '../../services/projectsApi';
import { fetchAuthorizedImageBlobUrl } from '../../services/fragmentsApi';
import {
  fetchPageMatches,
  runPageMatching,
  updateCandidateMatchStatus,
} from '../../services/matchingApi';
import type { CandidateMatchDto, CandidateMatchStatus } from '../../types/matching';

function MatchFragmentThumb({ fragmentId, code }: { fragmentId: string; code: string }) {
  const [src, setSrc] = useState<string | null>(null);

  useEffect(() => {
    let active = true;
    let url: string | null = null;
    fetchAuthorizedImageBlobUrl(`/api/v1/fragments/${fragmentId}/image`)
      .then((created) => {
        url = created;
        if (active) setSrc(created);
        else if (typeof URL.revokeObjectURL === 'function') URL.revokeObjectURL(created);
      })
      .catch(() => {
        if (active) setSrc(null);
      });
    return () => {
      active = false;
      if (url && typeof URL.revokeObjectURL === 'function') URL.revokeObjectURL(url);
    };
  }, [fragmentId]);

  if (!src) {
    return (
      <div className="h-24 w-24 rounded bg-slate-950 border border-slate-800 flex items-center justify-center text-[10px] text-slate-500">
        {code}
      </div>
    );
  }

  return (
    <img
      src={src}
      alt={code}
      className="h-24 w-24 object-contain rounded bg-slate-950 border border-slate-800"
    />
  );
}

function SignalBar({ label, value }: { label: string; value: number | null }) {
  if (value === null) {
    return (
      <div className="flex items-center justify-between text-[11px] text-slate-500">
        <span>{label}</span>
        <span>N/A (not penalized)</span>
      </div>
    );
  }
  const pct = Math.round(value * 100);
  return (
    <div className="space-y-0.5 text-[11px]">
      <div className="flex justify-between text-slate-300">
        <span>{label}</span>
        <span>{pct}%</span>
      </div>
      <div className="h-1.5 rounded bg-slate-800 overflow-hidden">
        <div className="h-full bg-indigo-500" style={{ width: `${pct}%` }} />
      </div>
    </div>
  );
}

function statusPillStyle(status: CandidateMatchStatus) {
  if (status === 'Accepted') return 'bg-emerald-500/15 text-emerald-300 border-emerald-500/40';
  if (status === 'Rejected') return 'bg-rose-500/15 text-rose-300 border-rose-500/40';
  if (status === 'Reviewed') return 'bg-sky-500/15 text-sky-300 border-sky-500/40';
  return 'bg-amber-500/15 text-amber-300 border-amber-500/40';
}

export function CandidateMatchesPage() {
  const { projectId = '' } = useParams();
  const queryClient = useQueryClient();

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

  const [selectedPageId, setSelectedPageId] = useState('');
  const [statusFilter, setStatusFilter] = useState<CandidateMatchStatus | ''>('');
  const [topK, setTopK] = useState(5);
  const [allowRotation, setAllowRotation] = useState(true);
  const [selectedMatchId, setSelectedMatchId] = useState<string | null>(null);
  const [feedback, setFeedback] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const pages = pagesQuery.data ?? [];
  useEffect(() => {
    if (pages.length > 0 && !selectedPageId) {
      setSelectedPageId(pages[0].id);
    }
  }, [pages, selectedPageId]);

  const matchesQuery = useQuery({
    queryKey: ['page-matches', selectedPageId, statusFilter],
    queryFn: () =>
      fetchPageMatches(selectedPageId, {
        page: 1,
        pageSize: 100,
        status: statusFilter || undefined,
      }),
    enabled: Boolean(selectedPageId),
  });

  const candidates = matchesQuery.data?.items ?? [];
  const activeMatch: CandidateMatchDto | null =
    candidates.find((c) => c.id === selectedMatchId) ?? candidates[0] ?? null;

  const refreshMatches = () => {
    void queryClient.invalidateQueries({ queryKey: ['page-matches', selectedPageId] });
  };

  const runMutation = useMutation({
    mutationFn: () =>
      runPageMatching(selectedPageId, {
        topKPerFragment: topK,
        allowRotation,
      }),
    onSuccess: (res) => {
      setError(null);
      setFeedback(
        `Evaluated ${res.pairsConsidered} candidate fragment pairs (${res.pairsFilteredOut} pruned); stored ${res.candidates.length} Top-K joins.`,
      );
      setSelectedMatchId(res.candidates[0]?.id ?? null);
      refreshMatches();
    },
    onError: (err) => {
      setFeedback(null);
      setError(err instanceof ApiClientError ? err.message : 'Matching job failed.');
    },
  });

  const reviewMutation = useMutation({
    mutationFn: ({ id, status }: { id: string; status: CandidateMatchStatus }) =>
      updateCandidateMatchStatus(id, status),
    onSuccess: (updated) => {
      setError(null);
      setFeedback(`Marked ${updated.fragmentACode} ↔ ${updated.fragmentBCode} as ${updated.status}.`);
      refreshMatches();
    },
    onError: (err) => {
      setError(err instanceof ApiClientError ? err.message : 'Failed to update match status.');
    },
  });

  return (
    <div className="max-w-7xl mx-auto space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div className="space-y-1">
          <div className="flex items-center gap-3 text-xs">
            <Link to={`/projects/${projectId}`} className="inline-flex items-center gap-1 text-indigo-300 hover:text-indigo-200">
              <ArrowLeft className="h-3.5 w-3.5" />
              Project Settings
            </Link>
            <span className="text-slate-600">/</span>
            <Link to={`/projects/${projectId}/fragments`} className="inline-flex items-center gap-1 text-indigo-300 hover:text-indigo-200">
              <Layers className="h-3.5 w-3.5" />
              Fragment Library & OCR
            </Link>
            <span className="text-slate-600">/</span>
            <Link to={`/projects/${projectId}/reconstruct`} className="inline-flex items-center gap-1 text-cyan-300 hover:text-cyan-200">
              Global Solver
            </Link>
          </div>
          <h1 className="text-2xl font-semibold text-slate-100">
            Pairwise Candidate Matches {projectQuery.data ? `— ${projectQuery.data.name}` : ''}
          </h1>
          <p className="text-xs text-slate-400">
            Compare plausible fragment joins, inspect signal score breakdowns, and accept or reject pairs before global reconstruction.
          </p>
        </div>

        <button
          type="button"
          disabled={!selectedPageId || runMutation.isPending}
          onClick={() => runMutation.mutate()}
          className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-50 text-xs font-medium text-white cursor-pointer"
        >
          <Play className="h-3.5 w-3.5" />
          {runMutation.isPending ? 'Matching Pairs...' : 'Find Candidate Matches'}
        </button>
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

      <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 flex flex-wrap items-center gap-4">
        <select
          aria-label="Select page for matching"
          value={selectedPageId}
          onChange={(e) => setSelectedPageId(e.target.value)}
          className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
        >
          {pages.map((p) => (
            <option key={p.id} value={p.id}>
              Page {p.pageNumber}
            </option>
          ))}
        </select>

        <select
          aria-label="Filter matches by status"
          value={statusFilter}
          onChange={(e) => setStatusFilter(e.target.value as CandidateMatchStatus | '')}
          className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
        >
          <option value="">All review states</option>
          <option value="Proposed">Proposed</option>
          <option value="Accepted">Accepted</option>
          <option value="Reviewed">Reviewed</option>
          <option value="Rejected">Rejected</option>
        </select>

        <label className="inline-flex items-center gap-2 text-xs text-slate-300">
          Top-K per fragment:
          <input
            type="number"
            min={1}
            max={25}
            value={topK}
            onChange={(e) => setTopK(Number(e.target.value) || 5)}
            className="w-16 rounded border border-slate-700 bg-slate-950 px-2 py-1 text-xs text-slate-100"
          />
        </label>

        <label className="inline-flex items-center gap-1.5 text-xs text-slate-300 cursor-pointer">
          <input
            type="checkbox"
            checked={allowRotation}
            onChange={(e) => setAllowRotation(e.target.checked)}
          />
          Allow rotation search
        </label>
      </div>

      <div className="grid grid-cols-1 lg:grid-cols-12 gap-5">
        <div className="lg:col-span-6 space-y-2.5 max-h-[650px] overflow-y-auto pr-1">
          {candidates.length === 0 ? (
            <div className="rounded-xl border border-slate-800 bg-slate-900/50 p-8 text-center text-xs text-slate-400">
              No candidate joins found yet. Click <strong>Find Candidate Matches</strong> to evaluate segmented fragments.
            </div>
          ) : (
            candidates.map((c) => {
              const isSelected = activeMatch?.id === c.id;
              return (
                <div
                  key={c.id}
                  onClick={() => setSelectedMatchId(c.id)}
                  className={`rounded-xl border p-3.5 space-y-2 cursor-pointer transition ${
                    isSelected
                      ? 'border-indigo-500/60 bg-indigo-950/25'
                      : 'border-slate-800 bg-slate-900/60 hover:border-slate-700'
                  }`}
                >
                  <div className="flex items-center justify-between gap-2">
                    <div className="text-xs font-semibold text-slate-100 flex items-center gap-1.5">
                      <GitCompare className="h-3.5 w-3.5 text-indigo-400" />
                      {c.fragmentACode} ↔ {c.fragmentBCode}
                    </div>
                    <span className={`text-[10px] px-2 py-0.5 rounded-full border ${statusPillStyle(c.status)}`}>
                      {c.status}
                    </span>
                  </div>

                  <div className="flex items-center justify-between text-[11px] text-slate-300">
                    <span>
                      Score: <strong>{(c.score * 100).toFixed(1)}%</strong> ({c.scoreBreakdown.confidenceTier})
                    </span>
                    <span className="text-slate-400">
                      Δθ {c.transform.relativeRotationDeg.toFixed(1)}° • seam {c.transform.seamLengthPx.toFixed(0)} px
                    </span>
                  </div>
                </div>
              );
            })
          )}
        </div>

        <div className="lg:col-span-6 rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-4">
          {activeMatch ? (
            <>
              <div className="flex items-center justify-between gap-2">
                <h2 className="text-sm font-semibold text-slate-100">
                  Join Comparison: {activeMatch.fragmentACode} ↔ {activeMatch.fragmentBCode}
                </h2>
                <div className="flex items-center gap-1.5">
                  <button
                    type="button"
                    onClick={() => reviewMutation.mutate({ id: activeMatch.id, status: 'Accepted' })}
                    className="inline-flex items-center gap-1 px-2.5 py-1 rounded bg-emerald-600 hover:bg-emerald-500 text-white text-[11px] cursor-pointer"
                  >
                    <Check className="h-3 w-3" /> Accept
                  </button>
                  <button
                    type="button"
                    onClick={() => reviewMutation.mutate({ id: activeMatch.id, status: 'Reviewed' })}
                    className="inline-flex items-center gap-1 px-2.5 py-1 rounded border border-sky-500/40 text-sky-200 hover:bg-sky-500/20 text-[11px] cursor-pointer"
                  >
                    Review
                  </button>
                  <button
                    type="button"
                    onClick={() => reviewMutation.mutate({ id: activeMatch.id, status: 'Rejected' })}
                    className="inline-flex items-center gap-1 px-2.5 py-1 rounded border border-rose-500/40 text-rose-200 hover:bg-rose-500/20 text-[11px] cursor-pointer"
                  >
                    <X className="h-3 w-3" /> Reject
                  </button>
                </div>
              </div>

              <div className="flex items-center justify-around gap-4 rounded-lg border border-slate-800 bg-slate-950 p-4">
                <div className="text-center space-y-1">
                  <MatchFragmentThumb fragmentId={activeMatch.fragmentAId} code={activeMatch.fragmentACode} />
                  <div className="text-[11px] text-slate-300">
                    {activeMatch.fragmentACode} ({activeMatch.edgeAClass})
                  </div>
                </div>
                <div className="text-center text-[11px] text-indigo-300 space-y-1">
                  <div className="font-semibold">Relative Transform</div>
                  <div>Rot: {activeMatch.transform.relativeRotationDeg.toFixed(1)}°</div>
                  <div>Overlap: {(activeMatch.transform.overlapPenaltyRatio * 100).toFixed(1)}%</div>
                </div>
                <div
                  className="text-center space-y-1"
                  style={{ transform: `rotate(${Math.round(activeMatch.transform.relativeRotationDeg)}deg)` }}
                >
                  <MatchFragmentThumb fragmentId={activeMatch.fragmentBId} code={activeMatch.fragmentBCode} />
                  <div className="text-[11px] text-slate-300">
                    {activeMatch.fragmentBCode} ({activeMatch.edgeBClass})
                  </div>
                </div>
              </div>

              <div className="space-y-2 rounded-lg border border-slate-800 bg-slate-950/70 p-3">
                <div className="text-xs font-semibold text-slate-200">
                  Transparent Score Breakdown ({(activeMatch.score * 100).toFixed(1)}%)
                </div>
                <SignalBar label="Geometry (0.30)" value={activeMatch.scoreBreakdown.geometryScore} />
                <SignalBar label="Edge Compatibility (0.25)" value={activeMatch.scoreBreakdown.edgeScore} />
                <SignalBar label="Visual Continuity (0.20)" value={activeMatch.scoreBreakdown.visualScore} />
                <SignalBar label="OCR Text Continuity (0.15)" value={activeMatch.scoreBreakdown.ocrScore} />
                <SignalBar label="Color Continuity (0.10)" value={activeMatch.scoreBreakdown.colorScore} />
                <p className="text-[10px] text-slate-400 pt-1">
                  {activeMatch.scoreBreakdown.weightsExperimentalNote}
                </p>
              </div>

              {activeMatch.scoreBreakdown.evidenceNotes.length > 0 && (
                <div className="rounded-lg border border-slate-800 bg-slate-950/70 p-2.5 text-[11px] text-slate-300">
                  <span className="font-semibold text-slate-200">Evidence:</span>{' '}
                  {activeMatch.scoreBreakdown.evidenceNotes.join(' • ')}
                </div>
              )}
            </>
          ) : (
            <div className="text-xs text-slate-400 py-12 text-center flex flex-col items-center gap-2">
              <ThumbsDown className="h-5 w-5 text-slate-600" />
              Select a candidate join from the list to inspect score breakdown and transforms.
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
