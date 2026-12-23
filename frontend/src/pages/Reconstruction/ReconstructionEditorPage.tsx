import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  AlertTriangle,
  ArrowLeft,
  Check,
  CheckCircle2,
  Eye,
  GitCompare,
  Lock,
  Magnet,
  Maximize2,
  PencilRuler,
  Plus,
  Redo2,
  RotateCcw,
  RotateCw,
  Save,
  Trash2,
  Undo2,
  Unlock,
  X,
  ZoomIn,
  ZoomOut,
} from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import { fetchPageFragments, updateFragment } from '../../services/fragmentsApi';
import { fetchPageMatches, updateCandidateMatchStatus } from '../../services/matchingApi';
import { fetchProjectById, fetchProjectPages } from '../../services/projectsApi';
import {
  compareReconstructionVersions,
  fetchPageReconstructions,
  fetchReconstructionVersion,
  restoreReconstructionVersion,
  reviewReconstructionPlacement,
  saveManualReconstructionVersion,
} from '../../services/reconstructionApi';
import type { FragmentDetailDto } from '../../types/fragments';
import type { CandidateMatchDto } from '../../types/matching';
import type {
  PlacedFragmentPoseDto,
  ReconstructionVersionDetailDto,
  ReconstructionVersionDiffDto,
} from '../../types/reconstruction';
import { KonvaReconstructionCanvas } from './KonvaReconstructionCanvas';

const MAX_UNDO_HISTORY = 40;

export function ReconstructionEditorPage() {
  const { projectId = '' } = useParams();
  const queryClient = useQueryClient();

  const [selectedPageId, setSelectedPageId] = useState<string>('');
  const [selectedVersionId, setSelectedVersionId] = useState<string>('');
  const [compareTargetVersionId, setCompareTargetVersionId] = useState<string>('');

  // Local undo/redo editor pose stack
  const [past, setPast] = useState<PlacedFragmentPoseDto[][]>([]);
  const [present, setPresent] = useState<PlacedFragmentPoseDto[]>([]);
  const [future, setFuture] = useState<PlacedFragmentPoseDto[][]>([]);
  const [isDirty, setIsDirty] = useState<boolean>(false);

  const [selectedFragmentId, setSelectedFragmentId] = useState<string | null>(null);
  const [libraryFilter, setLibraryFilter] = useState<'all' | 'unplaced' | 'locked' | 'review'>('all');

  // Canvas & overlay states
  const [stageScale, setStageScale] = useState<number>(0.85);
  const [stagePos, setStagePos] = useState<{ x: number; y: number }>({ x: 24, y: 24 });
  const [showBoundaries, setShowBoundaries] = useState<boolean>(true);
  const [showConfidence, setShowConfidence] = useState<boolean>(true);
  const [showCandidateLinks, setShowCandidateLinks] = useState<boolean>(true);
  const [showMinimap, setShowMinimap] = useState<boolean>(true);
  const [snapEnabled, setSnapEnabled] = useState<boolean>(true);

  // Autosave, conflict, review, boundary edit, diff states
  const [autosaveEnabled, setAutosaveEnabled] = useState<boolean>(false);
  const [conflictMessage, setConflictMessage] = useState<string | null>(null);
  const [reviewNotes, setReviewNotes] = useState<string>('');
  const [saveNotes, setSaveNotes] = useState<string>('');
  const [polygonDraft, setPolygonDraft] = useState<string>('');
  const [showBoundaryEditor, setShowBoundaryEditor] = useState<boolean>(false);
  const [diffResult, setDiffResult] = useState<ReconstructionVersionDiffDto | null>(null);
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
      if (versionsQuery.data.length > 1) {
        setCompareTargetVersionId(versionsQuery.data[1].versionId);
      }
    }
  }, [versionsQuery.data, selectedVersionId]);

  const detailQuery = useQuery({
    queryKey: ['reconstruction-version', selectedVersionId],
    queryFn: () => fetchReconstructionVersion(selectedVersionId),
    enabled: Boolean(selectedVersionId),
  });

  const fragmentsQuery = useQuery({
    queryKey: ['editor-page-fragments', selectedPageId],
    queryFn: () => fetchPageFragments(selectedPageId, { page: 1, pageSize: 200 }),
    enabled: Boolean(selectedPageId),
  });

  const matchesQuery = useQuery({
    queryKey: ['editor-page-matches', selectedPageId],
    queryFn: () => fetchPageMatches(selectedPageId, { page: 1, pageSize: 200 }),
    enabled: Boolean(selectedPageId),
  });

  // Sync present poses whenever selected version changes
  useEffect(() => {
    if (detailQuery.data) {
      setPresent(detailQuery.data.placements);
      setPast([]);
      setFuture([]);
      setIsDirty(false);
      setConflictMessage(null);
    }
  }, [detailQuery.data?.versionId]);

  const latestVersionNumber = versionsQuery.data?.[0]?.versionNumber ?? detailQuery.data?.versionNumber ?? 1;
  const fragments = fragmentsQuery.data?.items ?? [];
  const fragmentsById = useMemo(() => {
    const map: Record<string, FragmentDetailDto> = {};
    for (const f of fragments) map[f.id] = f;
    return map;
  }, [fragments]);

  const matches = matchesQuery.data?.items ?? [];
  const placedIds = useMemo(() => new Set(present.map((p) => p.fragmentId)), [present]);
  const selectedPose = useMemo(
    () => present.find((p) => p.fragmentId === selectedFragmentId) ?? null,
    [present, selectedFragmentId],
  );

  // Sync boundary editor JSON draft when selecting a fragment
  useEffect(() => {
    if (selectedFragmentId && fragmentsById[selectedFragmentId]) {
      setPolygonDraft(JSON.stringify(fragmentsById[selectedFragmentId].localPolygon ?? []));
    } else {
      setPolygonDraft('');
    }
  }, [selectedFragmentId, fragmentsById]);

  const commitChange = useCallback(
    (updater: (current: PlacedFragmentPoseDto[]) => PlacedFragmentPoseDto[]) => {
      setPresent((curr) => {
        const next = updater(curr);
        setPast((p) => [...p.slice(-(MAX_UNDO_HISTORY - 1)), curr]);
        setFuture([]);
        setIsDirty(true);
        return next;
      });
    },
    [],
  );

  const handleUndo = useCallback(() => {
    setPast((p) => {
      if (p.length === 0) return p;
      const previous = p[p.length - 1];
      setFuture((f) => [present, ...f]);
      setPresent(previous);
      setIsDirty(true);
      return p.slice(0, -1);
    });
  }, [present]);

  const handleRedo = useCallback(() => {
    setFuture((f) => {
      if (f.length === 0) return f;
      const next = f[0];
      setPast((p) => [...p, present]);
      setPresent(next);
      setIsDirty(true);
      return f.slice(1);
    });
  }, [present]);

  function updateFragmentPose(
    fragmentId: string,
    patch: Partial<Pick<PlacedFragmentPoseDto, 'x' | 'y' | 'rotation' | 'isLocked' | 'isVerified'>>,
  ) {
    commitChange((curr) =>
      curr.map((p) =>
        p.fragmentId === fragmentId
          ? { ...p, ...patch, placementSource: 'manual' }
          : p,
      ),
    );
  }

  function addFragmentToCanvas(frag: FragmentDetailDto) {
    if (placedIds.has(frag.id)) {
      setSelectedFragmentId(frag.id);
      return;
    }
    const maxX = present.reduce((acc, p) => Math.max(acc, p.x + 120), 60);
    commitChange((curr) => [
      ...curr,
      {
        placementId: null,
        fragmentId: frag.id,
        fragmentCode: frag.fragmentCode,
        x: Math.round(maxX),
        y: 60,
        rotation: 0,
        scale: 1,
        confidence: 1.0,
        isLocked: false,
        isVerified: frag.detectionStatus === 'Reviewed',
        placementSource: 'manual',
        componentId: 'M01',
        needsReview: false,
        reviewReasons: [],
      },
    ]);
    setSelectedFragmentId(frag.id);
  }

  function removeFragmentFromCanvas(fragmentId: string) {
    const pose = present.find((p) => p.fragmentId === fragmentId);
    if (!pose || pose.isLocked) return;
    commitChange((curr) => curr.filter((p) => p.fragmentId !== fragmentId));
    if (selectedFragmentId === fragmentId) setSelectedFragmentId(null);
  }

  function fitToScreen() {
    if (present.length === 0) {
      setStageScale(0.85);
      setStagePos({ x: 24, y: 24 });
      return;
    }
    let minX = Infinity;
    let minY = Infinity;
    let maxX = -Infinity;
    let maxY = -Infinity;
    for (const p of present) {
      const f = fragmentsById[p.fragmentId];
      const w = (f?.width ?? 120) * p.scale;
      const h = (f?.height ?? 120) * p.scale;
      minX = Math.min(minX, p.x);
      minY = Math.min(minY, p.y);
      maxX = Math.max(maxX, p.x + w);
      maxY = Math.max(maxY, p.y + h);
    }
    const spanW = Math.max(100, maxX - minX);
    const spanH = Math.max(100, maxY - minY);
    const nextScale = Math.max(0.2, Math.min(2.0, Math.min(700 / spanW, 460 / spanH)));
    setStageScale(Math.round(nextScale * 100) / 100);
    setStagePos({
      x: Math.round(30 - minX * nextScale),
      y: Math.round(30 - minY * nextScale),
    });
  }

  const saveMutation = useMutation({
    mutationFn: (opts: { isAutosave: boolean; ignoreConcurrency?: boolean }) =>
      saveManualReconstructionVersion(selectedVersionId, {
        placements: present.map((p) => ({
          fragmentId: p.fragmentId,
          x: p.x,
          y: p.y,
          rotation: p.rotation,
          scale: p.scale,
          isLocked: p.isLocked,
          isVerified: p.isVerified,
          placementSource: p.placementSource,
        })),
        expectedLatestVersionNumber: opts.ignoreConcurrency ? undefined : latestVersionNumber,
        notes: saveNotes.trim() || undefined,
        isAutosave: opts.isAutosave,
      }),
    onSuccess: async (saved: ReconstructionVersionDetailDto, vars) => {
      setError(null);
      setConflictMessage(null);
      setFeedback(
        `${vars.isAutosave ? 'Autosaved' : 'Saved'} immutable Version ${saved.versionNumber} cleanly.`,
      );
      setIsDirty(false);
      setSelectedVersionId(saved.versionId);
      await queryClient.invalidateQueries({ queryKey: ['page-reconstructions', selectedPageId] });
      queryClient.setQueryData(['reconstruction-version', saved.versionId], saved);
    },
    onError: (err, vars) => {
      if (err instanceof ApiClientError && err.statusCode === 409) {
        if (vars.isAutosave) setAutosaveEnabled(false);
        setConflictMessage(err.message);
        return;
      }
      setError(err instanceof ApiClientError ? err.message : 'Failed to save manual layout version.');
    },
  });

  // Careful debounced autosave with conflict protection
  useEffect(() => {
    if (!autosaveEnabled || !isDirty || !selectedVersionId || saveMutation.isPending || conflictMessage) {
      return;
    }
    const timer = window.setTimeout(() => {
      saveMutation.mutate({ isAutosave: true });
    }, 2500);
    return () => window.clearTimeout(timer);
  }, [autosaveEnabled, isDirty, present, selectedVersionId, conflictMessage]);

  const restoreMutation = useMutation({
    mutationFn: (versionId: string) =>
      restoreReconstructionVersion(versionId, {
        expectedLatestVersionNumber: latestVersionNumber,
        notes: 'Restored in manual editor',
      }),
    onSuccess: async (restored) => {
      setError(null);
      setConflictMessage(null);
      setFeedback(`Restored into new immutable Version ${restored.versionNumber}.`);
      setSelectedVersionId(restored.versionId);
      await queryClient.invalidateQueries({ queryKey: ['page-reconstructions', selectedPageId] });
      queryClient.setQueryData(['reconstruction-version', restored.versionId], restored);
    },
    onError: (err) => setError(err instanceof ApiClientError ? err.message : 'Restore failed.'),
  });

  const reviewMutation = useMutation({
    mutationFn: (fragId: string) =>
      reviewReconstructionPlacement(selectedVersionId, fragId, {
        isVerified: true,
        isLocked: true,
        reviewNotes: reviewNotes.trim() || undefined,
        expectedLatestVersionNumber: latestVersionNumber,
      }),
    onSuccess: async (updated) => {
      setError(null);
      setReviewNotes('');
      setFeedback(`Marked fragment reviewed & locked in immutable Version ${updated.versionNumber}.`);
      setSelectedVersionId(updated.versionId);
      await queryClient.invalidateQueries({ queryKey: ['page-reconstructions', selectedPageId] });
      queryClient.setQueryData(['reconstruction-version', updated.versionId], updated);
    },
    onError: (err) => setError(err instanceof ApiClientError ? err.message : 'Review update failed.'),
  });

  const boundaryMutation = useMutation({
    mutationFn: ({ fragmentId, polygon }: { fragmentId: string; polygon: number[][] }) =>
      updateFragment(fragmentId, { polygon }),
    onSuccess: async () => {
      setError(null);
      setFeedback('Updated fragment boundary polygon.');
      setShowBoundaryEditor(false);
      await queryClient.invalidateQueries({ queryKey: ['editor-page-fragments', selectedPageId] });
    },
    onError: (err) => setError(err instanceof ApiClientError ? err.message : 'Boundary update failed.'),
  });

  const matchActionMutation = useMutation({
    mutationFn: ({ matchId, status }: { matchId: string; status: 'Accepted' | 'Rejected' }) =>
      updateCandidateMatchStatus(matchId, status),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['editor-page-matches', selectedPageId] });
    },
  });

  // Keyboard shortcuts (Ctrl+Z, Ctrl+Y, Arrow nudge, [ / ] rotate, L lock/unlock, Delete)
  useEffect(() => {
    function onKeyDown(e: KeyboardEvent) {
      const target = e.target as HTMLElement | null;
      if (target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.tagName === 'SELECT')) {
        return;
      }

      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'z' && !e.shiftKey) {
        e.preventDefault();
        handleUndo();
        return;
      }
      if ((e.ctrlKey || e.metaKey) && (e.key.toLowerCase() === 'y' || (e.shiftKey && e.key.toLowerCase() === 'z'))) {
        e.preventDefault();
        handleRedo();
        return;
      }
      if (!selectedPose) return;

      if (e.key.toLowerCase() === 'l') {
        e.preventDefault();
        updateFragmentPose(selectedPose.fragmentId, { isLocked: !selectedPose.isLocked });
        return;
      }
      if (selectedPose.isLocked) return;

      const step = e.shiftKey ? 10 : 1;
      if (e.key === 'ArrowLeft') {
        e.preventDefault();
        updateFragmentPose(selectedPose.fragmentId, { x: selectedPose.x - step });
      } else if (e.key === 'ArrowRight') {
        e.preventDefault();
        updateFragmentPose(selectedPose.fragmentId, { x: selectedPose.x + step });
      } else if (e.key === 'ArrowUp') {
        e.preventDefault();
        updateFragmentPose(selectedPose.fragmentId, { y: selectedPose.y - step });
      } else if (e.key === 'ArrowDown') {
        e.preventDefault();
        updateFragmentPose(selectedPose.fragmentId, { y: selectedPose.y + step });
      } else if (e.key === '[') {
        e.preventDefault();
        updateFragmentPose(selectedPose.fragmentId, { rotation: selectedPose.rotation - 1 });
      } else if (e.key === ']') {
        e.preventDefault();
        updateFragmentPose(selectedPose.fragmentId, { rotation: selectedPose.rotation + 1 });
      } else if (e.key === 'Delete' || e.key === 'Backspace') {
        e.preventDefault();
        removeFragmentFromCanvas(selectedPose.fragmentId);
      }
    }

    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [selectedPose, handleUndo, handleRedo]);

  function resetToOriginalVersion() {
    if (!detailQuery.data) return;
    commitChange(() => detailQuery.data.placements);
    setFeedback('Staged reset to loaded version poses (use Undo to revert or Save Version to persist).');
  }

  function applyCandidateJoinSnap(match: CandidateMatchDto) {
    if (!selectedPose) return;
    const partnerId = match.fragmentAId === selectedPose.fragmentId ? match.fragmentBId : match.fragmentAId;
    const anchorPose = present.find((p) => p.fragmentId === selectedPose.fragmentId);
    if (!anchorPose) return;

    const rad = (anchorPose.rotation * Math.PI) / 180;
    const isPartnerB = match.fragmentBId === partnerId;
    const tx = match.transform.translationXy[0] ?? 100;
    const ty = match.transform.translationXy[1] ?? 0;
    const relRot = match.transform.relativeRotationDeg ?? 0;

    let nextX = anchorPose.x + Math.cos(rad) * tx - Math.sin(rad) * ty;
    let nextY = anchorPose.y + Math.sin(rad) * tx + Math.cos(rad) * ty;
    let nextRot = anchorPose.rotation + relRot;
    if (!isPartnerB) {
      const invRad = (-relRot * Math.PI) / 180;
      const ix = -(Math.cos(invRad) * tx - Math.sin(invRad) * ty);
      const iy = -(Math.sin(invRad) * tx + Math.cos(invRad) * ty);
      nextX = anchorPose.x + Math.cos(rad) * ix - Math.sin(rad) * iy;
      nextY = anchorPose.y + Math.sin(rad) * ix + Math.cos(rad) * iy;
      nextRot = anchorPose.rotation - relRot;
    }

    const partnerFrag = fragmentsById[partnerId];
    commitChange((curr) => {
      const exists = curr.some((p) => p.fragmentId === partnerId);
      if (exists) {
        return curr.map((p) =>
          p.fragmentId === partnerId && !p.isLocked
            ? { ...p, x: Math.round(nextX * 10) / 10, y: Math.round(nextY * 10) / 10, rotation: Math.round(nextRot * 10) / 10, placementSource: 'manual' }
            : p,
        );
      }
      return [
        ...curr,
        {
          placementId: null,
          fragmentId: partnerId,
          fragmentCode: partnerFrag?.fragmentCode ?? match.fragmentBCode,
          x: Math.round(nextX * 10) / 10,
          y: Math.round(nextY * 10) / 10,
          rotation: Math.round(nextRot * 10) / 10,
          scale: 1,
          confidence: match.score,
          isLocked: false,
          isVerified: false,
          placementSource: 'manual',
          componentId: anchorPose.componentId,
          needsReview: false,
          reviewReasons: [],
        },
      ];
    });
    setFeedback(`Snapped ${partnerFrag?.fragmentCode ?? partnerId} onto ${anchorPose.fragmentCode} using candidate transform.`);
  }

  async function handleCompareVersions() {
    if (!selectedVersionId || !compareTargetVersionId) return;
    try {
      const diff = await compareReconstructionVersions(selectedVersionId, compareTargetVersionId);
      setDiffResult(diff);
      setError(null);
    } catch (err) {
      setError(err instanceof ApiClientError ? err.message : 'Version comparison failed.');
    }
  }

  const filteredLibrary = useMemo(() => {
    return fragments.filter((f) => {
      const pose = present.find((p) => p.fragmentId === f.id);
      if (libraryFilter === 'unplaced') return !pose;
      if (libraryFilter === 'locked') return Boolean(pose?.isLocked);
      if (libraryFilter === 'review') return Boolean(pose?.needsReview || f.detectionStatus !== 'Reviewed');
      return true;
    });
  }, [fragments, present, libraryFilter]);

  const relatedMatches = useMemo(() => {
    if (!selectedFragmentId) return [];
    return matches.filter(
      (m) => m.fragmentAId === selectedFragmentId || m.fragmentBId === selectedFragmentId,
    );
  }, [matches, selectedFragmentId]);

  const pages = pagesQuery.data ?? [];
  const versions = versionsQuery.data ?? [];

  return (
    <div className="max-w-[1440px] mx-auto space-y-4">
      {/* Header Bar */}
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="space-y-0.5">
          <div className="flex items-center gap-3 text-xs">
            <Link to={`/projects/${projectId}`} className="inline-flex items-center gap-1 text-indigo-300 hover:text-indigo-200">
              <ArrowLeft className="h-3.5 w-3.5" />
              {projectQuery.data?.name ?? 'Project'}
            </Link>
            <span className="text-slate-600">/</span>
            <Link to={`/projects/${projectId}/reconstruct`} className="text-cyan-300 hover:text-cyan-200">
              Global Solver & Original Render
            </Link>
            <span className="text-slate-600">/</span>
            <Link to={`/projects/${projectId}/export`} className="text-emerald-300 hover:text-emerald-200">
              Enhance & Export
            </Link>
          </div>
          <h1 className="text-xl font-semibold text-slate-100">Manual Reconstruction Editor</h1>
        </div>

        <div className="flex flex-wrap items-center gap-2 text-xs">
          <select
            aria-label="Select page"
            value={selectedPageId}
            onChange={(e) => {
              setSelectedPageId(e.target.value);
              setSelectedVersionId('');
            }}
            className="rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-slate-100"
          >
            {pages.map((p) => (
              <option key={p.id} value={p.id}>
                Page {p.pageNumber}
              </option>
            ))}
          </select>

          <select
            aria-label="Active version"
            value={selectedVersionId}
            onChange={(e) => setSelectedVersionId(e.target.value)}
            className="rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-slate-100"
          >
            {versions.map((v) => (
              <option key={v.versionId} value={v.versionId}>
                v{v.versionNumber} ({v.placedCount} placed)
              </option>
            ))}
          </select>

          <label className="inline-flex items-center gap-1.5 px-2.5 py-1.5 rounded-lg border border-slate-700 bg-slate-900 text-slate-300 cursor-pointer">
            <input
              type="checkbox"
              checked={autosaveEnabled}
              onChange={(e) => setAutosaveEnabled(e.target.checked)}
            />
            Autosave {isDirty && '(unsaved)'}
          </label>

          <input
            type="text"
            placeholder="Version note (optional)"
            value={saveNotes}
            onChange={(e) => setSaveNotes(e.target.value)}
            className="rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-slate-100 w-44"
          />

          <button
            type="button"
            disabled={!selectedVersionId || saveMutation.isPending}
            onClick={() => saveMutation.mutate({ isAutosave: false })}
            className="inline-flex items-center gap-1.5 px-3.5 py-1.5 rounded-lg bg-emerald-600 hover:bg-emerald-500 disabled:opacity-50 font-medium text-white cursor-pointer"
          >
            <Save className="h-3.5 w-3.5" />
            {saveMutation.isPending ? 'Saving...' : 'Save as New Version'}
          </button>
        </div>
      </div>

      {conflictMessage && (
        <div className="rounded-lg border border-amber-400/50 bg-amber-950/40 px-4 py-3 text-xs text-amber-200 flex flex-wrap items-center justify-between gap-3">
          <div className="flex items-center gap-2">
            <AlertTriangle className="h-4 w-4 text-amber-300" />
            <span>{conflictMessage}</span>
          </div>
          <div className="flex items-center gap-2">
            <button
              type="button"
              onClick={() => {
                setConflictMessage(null);
                if (versions[0]) setSelectedVersionId(versions[0].versionId);
                void queryClient.invalidateQueries({ queryKey: ['page-reconstructions', selectedPageId] });
              }}
              className="px-2.5 py-1 rounded border border-amber-400/40 bg-slate-900 text-amber-200 cursor-pointer"
            >
              Reload Latest
            </button>
            <button
              type="button"
              onClick={() => saveMutation.mutate({ isAutosave: false, ignoreConcurrency: true })}
              className="px-2.5 py-1 rounded bg-amber-600 hover:bg-amber-500 text-white cursor-pointer"
            >
              Save Over Latest
            </button>
          </div>
        </div>
      )}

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

      {!selectedVersionId && (
        <div className="rounded-xl border border-slate-800 bg-slate-900/50 p-8 text-center text-sm text-slate-400">
          No reconstruction version exists yet for this page. Run the{' '}
          <Link to={`/projects/${projectId}/reconstruct`} className="text-cyan-300 underline">
            Global Layout Solver
          </Link>{' '}
          first to generate an initial version.
        </div>
      )}

      {selectedVersionId && (
        <div className="grid grid-cols-1 lg:grid-cols-12 gap-4">
          {/* LEFT: Fragment Library */}
          <div className="lg:col-span-3 rounded-xl border border-slate-800 bg-slate-900/60 p-3 space-y-3 text-xs">
            <div className="flex items-center justify-between">
              <h2 className="text-sm font-semibold text-slate-100">Fragment Library ({fragments.length})</h2>
            </div>

            <div className="flex flex-wrap gap-1">
              {(['all', 'unplaced', 'locked', 'review'] as const).map((tab) => (
                <button
                  key={tab}
                  type="button"
                  onClick={() => setLibraryFilter(tab)}
                  className={`px-2 py-1 rounded capitalize border cursor-pointer ${
                    libraryFilter === tab
                      ? 'border-cyan-400 bg-cyan-500/20 text-cyan-200'
                      : 'border-slate-700 bg-slate-950 text-slate-400'
                  }`}
                >
                  {tab}
                </button>
              ))}
            </div>

            <div className="space-y-2 max-h-[540px] overflow-y-auto pr-1">
              {filteredLibrary.map((frag) => {
                const pose = present.find((p) => p.fragmentId === frag.id);
                const isSelected = selectedFragmentId === frag.id;
                return (
                  <div
                    key={frag.id}
                    onClick={() => setSelectedFragmentId(frag.id)}
                    className={`rounded-lg border p-2.5 cursor-pointer transition space-y-1 ${
                      isSelected
                        ? 'border-cyan-400 bg-cyan-950/30'
                        : 'border-slate-800 bg-slate-950/70 hover:border-slate-700'
                    }`}
                  >
                    <div className="flex items-center justify-between">
                      <span className="font-mono font-semibold text-slate-100">{frag.fragmentCode}</span>
                      <span
                        className={`text-[10px] px-1.5 py-0.5 rounded ${
                          pose ? 'bg-emerald-500/15 text-emerald-300' : 'bg-amber-500/15 text-amber-300'
                        }`}
                      >
                        {pose ? (pose.isLocked ? 'Locked' : pose.placementSource) : 'Unplaced'}
                      </span>
                    </div>
                    <div className="text-[11px] text-slate-400">
                      {frag.width}x{frag.height}px • {frag.edgeType} • {frag.detectionStatus}
                    </div>
                    <div className="flex items-center gap-1.5 pt-1">
                      {!pose ? (
                        <button
                          type="button"
                          onClick={(e) => {
                            e.stopPropagation();
                            addFragmentToCanvas(frag);
                          }}
                          className="inline-flex items-center gap-1 px-2 py-1 rounded bg-cyan-600 hover:bg-cyan-500 text-[10px] text-white cursor-pointer"
                        >
                          <Plus className="h-3 w-3" /> Add to Canvas
                        </button>
                      ) : !pose.isLocked ? (
                        <button
                          type="button"
                          onClick={(e) => {
                            e.stopPropagation();
                            removeFragmentFromCanvas(frag.id);
                          }}
                          className="inline-flex items-center gap-1 px-2 py-1 rounded border border-rose-500/30 text-rose-300 hover:bg-rose-950/40 text-[10px] cursor-pointer"
                        >
                          <Trash2 className="h-3 w-3" /> Remove
                        </button>
                      ) : null}
                    </div>
                  </div>
                );
              })}
            </div>
          </div>

          {/* CENTER: Interactive React-Konva Workspace */}
          <div className="lg:col-span-6 space-y-3">
            <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-2.5 flex flex-wrap items-center justify-between gap-2 text-xs">
              <div className="flex items-center gap-1">
                <button
                  type="button"
                  title="Undo (Ctrl+Z)"
                  disabled={past.length === 0}
                  onClick={handleUndo}
                  className="inline-flex items-center gap-1 px-2 py-1 rounded border border-slate-700 bg-slate-950 disabled:opacity-40 text-slate-200 cursor-pointer"
                >
                  <Undo2 className="h-3.5 w-3.5" /> Undo
                </button>
                <button
                  type="button"
                  title="Redo (Ctrl+Y)"
                  disabled={future.length === 0}
                  onClick={handleRedo}
                  className="inline-flex items-center gap-1 px-2 py-1 rounded border border-slate-700 bg-slate-950 disabled:opacity-40 text-slate-200 cursor-pointer"
                >
                  <Redo2 className="h-3.5 w-3.5" /> Redo
                </button>
                <button
                  type="button"
                  onClick={resetToOriginalVersion}
                  className="inline-flex items-center gap-1 px-2 py-1 rounded border border-slate-700 bg-slate-950 text-slate-300 hover:text-white cursor-pointer"
                >
                  <RotateCcw className="h-3.5 w-3.5" /> Reset Layout
                </button>
              </div>

              <div className="flex items-center gap-1">
                <button
                  type="button"
                  aria-label="Zoom out"
                  onClick={() => setStageScale((s) => Math.max(0.15, Math.round((s - 0.15) * 100) / 100))}
                  className="p-1.5 rounded border border-slate-700 bg-slate-950 text-slate-200 cursor-pointer"
                >
                  <ZoomOut className="h-3.5 w-3.5" />
                </button>
                <span className="px-1.5 font-mono text-[11px] text-slate-300">{Math.round(stageScale * 100)}%</span>
                <button
                  type="button"
                  aria-label="Zoom in"
                  onClick={() => setStageScale((s) => Math.min(4, Math.round((s + 0.15) * 100) / 100))}
                  className="p-1.5 rounded border border-slate-700 bg-slate-950 text-slate-200 cursor-pointer"
                >
                  <ZoomIn className="h-3.5 w-3.5" />
                </button>
                <button
                  type="button"
                  onClick={fitToScreen}
                  className="inline-flex items-center gap-1 px-2 py-1 rounded border border-slate-700 bg-slate-950 text-slate-200 cursor-pointer"
                >
                  <Maximize2 className="h-3 w-3" /> Fit
                </button>
              </div>

              <div className="flex flex-wrap items-center gap-1.5 text-[11px]">
                <button
                  type="button"
                  onClick={() => setSnapEnabled((v) => !v)}
                  className={`inline-flex items-center gap-1 px-2 py-1 rounded border cursor-pointer ${
                    snapEnabled ? 'border-cyan-500/50 bg-cyan-500/15 text-cyan-200' : 'border-slate-700 text-slate-400'
                  }`}
                >
                  <Magnet className="h-3 w-3" /> Snap
                </button>
                <button
                  type="button"
                  onClick={() => setShowBoundaries((v) => !v)}
                  className={`px-2 py-1 rounded border cursor-pointer ${
                    showBoundaries ? 'border-indigo-400/50 bg-indigo-500/15 text-indigo-200' : 'border-slate-700 text-slate-400'
                  }`}
                >
                  Edges
                </button>
                <button
                  type="button"
                  onClick={() => setShowConfidence((v) => !v)}
                  className={`px-2 py-1 rounded border cursor-pointer ${
                    showConfidence ? 'border-emerald-400/50 bg-emerald-500/15 text-emerald-200' : 'border-slate-700 text-slate-400'
                  }`}
                >
                  Confidence
                </button>
                <button
                  type="button"
                  onClick={() => setShowCandidateLinks((v) => !v)}
                  className={`px-2 py-1 rounded border cursor-pointer ${
                    showCandidateLinks ? 'border-purple-400/50 bg-purple-500/15 text-purple-200' : 'border-slate-700 text-slate-400'
                  }`}
                >
                  Joins
                </button>
                <button
                  type="button"
                  onClick={() => setShowMinimap((v) => !v)}
                  className={`inline-flex items-center gap-1 px-2 py-1 rounded border cursor-pointer ${
                    showMinimap ? 'border-slate-500 bg-slate-800 text-slate-200' : 'border-slate-700 text-slate-400'
                  }`}
                >
                  <Eye className="h-3 w-3" /> Map
                </button>
              </div>
            </div>

            <div className="relative overflow-hidden rounded-xl border border-slate-800 bg-slate-950">
              <KonvaReconstructionCanvas
                placements={present}
                fragmentsById={fragmentsById}
                matches={matches}
                canvasBounds={detailQuery.data?.canvasBounds}
                selectedFragmentId={selectedFragmentId}
                showBoundaries={showBoundaries}
                showConfidence={showConfidence}
                showCandidateLinks={showCandidateLinks}
                snapEnabled={snapEnabled}
                stageScale={stageScale}
                stagePos={stagePos}
                onStageScaleChange={setStageScale}
                onStagePosChange={setStagePos}
                onSelectFragment={setSelectedFragmentId}
                onUpdatePose={(fid, next) => updateFragmentPose(fid, next)}
              />

              {showMinimap && present.length > 0 && (
                <div className="absolute bottom-3 right-3 rounded border border-slate-700 bg-slate-900/90 p-1.5 pointer-events-none">
                  <svg width="110" height="75" viewBox="-50 -50 900 700" aria-label="Canvas minimap">
                    {present.map((p) => (
                      <rect
                        key={p.fragmentId}
                        x={p.x}
                        y={p.y}
                        width={fragmentsById[p.fragmentId]?.width ?? 90}
                        height={fragmentsById[p.fragmentId]?.height ?? 90}
                        fill={p.fragmentId === selectedFragmentId ? '#38bdf8' : '#64748b'}
                        opacity={0.75}
                      />
                    ))}
                  </svg>
                </div>
              )}
            </div>

            <div className="text-[11px] text-slate-400 flex flex-wrap gap-x-4 gap-y-1">
              <span>Shortcuts: Arrows nudge 1px (Shift+Arrow 10px)</span>
              <span>[ / ] rotate -1°/+1°</span>
              <span>L lock/unlock</span>
              <span>Ctrl+Z / Ctrl+Y undo/redo</span>
            </div>
          </div>

          {/* RIGHT: Inspector, Candidate Suggestions, History Compare/Restore */}
          <div className="lg:col-span-3 space-y-4 text-xs">
            {/* Selected Fragment Inspector */}
            <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-3.5 space-y-3">
              <h2 className="text-sm font-semibold text-slate-100">Fragment Inspector</h2>
              {!selectedPose ? (
                <p className="text-slate-400">Select a fragment on the canvas or in the library.</p>
              ) : (
                <div className="space-y-3">
                  <div className="flex items-center justify-between">
                    <span className="font-mono font-semibold text-slate-100">{selectedPose.fragmentCode}</span>
                    <button
                      type="button"
                      onClick={() => updateFragmentPose(selectedPose.fragmentId, { isLocked: !selectedPose.isLocked })}
                      className={`inline-flex items-center gap-1 px-2.5 py-1 rounded border cursor-pointer ${
                        selectedPose.isLocked
                          ? 'border-amber-400/50 bg-amber-500/15 text-amber-200'
                          : 'border-slate-700 text-slate-300'
                      }`}
                    >
                      {selectedPose.isLocked ? <Lock className="h-3 w-3" /> : <Unlock className="h-3 w-3" />}
                      {selectedPose.isLocked ? 'Locked' : 'Unlock'}
                    </button>
                  </div>

                  <div className="grid grid-cols-3 gap-2">
                    <label className="space-y-0.5 text-[11px] text-slate-400">
                      X
                      <input
                        type="number"
                        aria-label="Position X"
                        disabled={selectedPose.isLocked}
                        value={Math.round(selectedPose.x * 10) / 10}
                        onChange={(e) => updateFragmentPose(selectedPose.fragmentId, { x: Number(e.target.value) })}
                        className="w-full rounded border border-slate-700 bg-slate-950 px-2 py-1 text-slate-100 disabled:opacity-50"
                      />
                    </label>
                    <label className="space-y-0.5 text-[11px] text-slate-400">
                      Y
                      <input
                        type="number"
                        aria-label="Position Y"
                        disabled={selectedPose.isLocked}
                        value={Math.round(selectedPose.y * 10) / 10}
                        onChange={(e) => updateFragmentPose(selectedPose.fragmentId, { y: Number(e.target.value) })}
                        className="w-full rounded border border-slate-700 bg-slate-950 px-2 py-1 text-slate-100 disabled:opacity-50"
                      />
                    </label>
                    <label className="space-y-0.5 text-[11px] text-slate-400">
                      Rot°
                      <input
                        type="number"
                        aria-label="Rotation Deg"
                        disabled={selectedPose.isLocked}
                        value={Math.round(selectedPose.rotation * 10) / 10}
                        onChange={(e) =>
                          updateFragmentPose(selectedPose.fragmentId, { rotation: Number(e.target.value) })
                        }
                        className="w-full rounded border border-slate-700 bg-slate-950 px-2 py-1 text-slate-100 disabled:opacity-50"
                      />
                    </label>
                  </div>

                  <div className="flex flex-wrap items-center gap-1">
                    <button
                      type="button"
                      disabled={selectedPose.isLocked}
                      onClick={() => updateFragmentPose(selectedPose.fragmentId, { x: selectedPose.x + 10 })}
                      className="px-2 py-1 rounded border border-slate-700 bg-slate-950 text-slate-300 disabled:opacity-40 cursor-pointer"
                    >
                      Nudge +10X
                    </button>
                    <button
                      type="button"
                      disabled={selectedPose.isLocked}
                      onClick={() => updateFragmentPose(selectedPose.fragmentId, { rotation: selectedPose.rotation + 90 })}
                      className="inline-flex items-center gap-1 px-2 py-1 rounded border border-slate-700 bg-slate-950 text-slate-300 disabled:opacity-40 cursor-pointer"
                    >
                      <RotateCw className="h-3 w-3" /> +90°
                    </button>
                    <button
                      type="button"
                      onClick={() => setShowBoundaryEditor((v) => !v)}
                      className="inline-flex items-center gap-1 px-2 py-1 rounded border border-sky-500/40 text-sky-300 cursor-pointer"
                    >
                      <PencilRuler className="h-3 w-3" /> Boundary
                    </button>
                  </div>

                  {showBoundaryEditor && (
                    <div className="space-y-1.5 rounded bg-slate-950 p-2 border border-slate-800">
                      <div className="text-[10px] text-slate-400">Local polygon vertices JSON:</div>
                      <textarea
                        rows={3}
                        value={polygonDraft}
                        onChange={(e) => setPolygonDraft(e.target.value)}
                        className="w-full rounded border border-slate-700 bg-slate-900 p-1.5 font-mono text-[10px] text-slate-200"
                      />
                      <button
                        type="button"
                        disabled={boundaryMutation.isPending}
                        onClick={() => {
                          try {
                            const parsed = JSON.parse(polygonDraft) as number[][];
                            boundaryMutation.mutate({ fragmentId: selectedPose.fragmentId, polygon: parsed });
                          } catch {
                            setError('Boundary polygon must be valid JSON coordinates [[x,y], ...].');
                          }
                        }}
                        className="px-2.5 py-1 rounded bg-sky-600 hover:bg-sky-500 text-[11px] text-white cursor-pointer"
                      >
                        Save Boundary
                      </button>
                    </div>
                  )}

                  <div className="border-t border-slate-800 pt-2 space-y-1.5">
                    <input
                      type="text"
                      placeholder="Reviewer notes..."
                      value={reviewNotes}
                      onChange={(e) => setReviewNotes(e.target.value)}
                      className="w-full rounded border border-slate-700 bg-slate-950 px-2 py-1 text-[11px] text-slate-100"
                    />
                    <button
                      type="button"
                      disabled={reviewMutation.isPending}
                      onClick={() => reviewMutation.mutate(selectedPose.fragmentId)}
                      className="w-full inline-flex items-center justify-center gap-1.5 px-3 py-1.5 rounded bg-indigo-600 hover:bg-indigo-500 text-white font-medium cursor-pointer"
                    >
                      <CheckCircle2 className="h-3.5 w-3.5" />
                      {selectedPose.isVerified ? 'Reviewed (Record Again)' : 'Mark Reviewed & Lock'}
                    </button>
                  </div>
                </div>
              )}
            </div>

            {/* Candidate Joins for Selected Fragment */}
            {selectedPose && (
              <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-3.5 space-y-2">
                <h3 className="text-sm font-semibold text-slate-100">Candidate Joins ({relatedMatches.length})</h3>
                {relatedMatches.length === 0 ? (
                  <p className="text-[11px] text-slate-400">No pairwise candidates linked to this fragment.</p>
                ) : (
                  <div className="space-y-2 max-h-48 overflow-y-auto">
                    {relatedMatches.slice(0, 6).map((m) => (
                      <div key={m.id} className="rounded bg-slate-950 border border-slate-800 p-2 space-y-1">
                        <div className="flex justify-between">
                          <span className="font-mono text-slate-200">
                            {m.fragmentACode} ↔ {m.fragmentBCode}
                          </span>
                          <span className="text-cyan-300">{Math.round(m.score * 100)}%</span>
                        </div>
                        <div className="flex items-center gap-1.5">
                          <button
                            type="button"
                            onClick={() => applyCandidateJoinSnap(m)}
                            className="px-2 py-0.5 rounded bg-cyan-600/80 hover:bg-cyan-500 text-[10px] text-white cursor-pointer"
                          >
                            Snap Join
                          </button>
                          <button
                            type="button"
                            onClick={() => matchActionMutation.mutate({ matchId: m.id, status: 'Accepted' })}
                            className="p-1 rounded border border-emerald-500/40 text-emerald-300 cursor-pointer"
                            title="Accept candidate"
                          >
                            <Check className="h-3 w-3" />
                          </button>
                          <button
                            type="button"
                            onClick={() => matchActionMutation.mutate({ matchId: m.id, status: 'Rejected' })}
                            className="p-1 rounded border border-rose-500/40 text-rose-300 cursor-pointer"
                            title="Reject candidate"
                          >
                            <X className="h-3 w-3" />
                          </button>
                        </div>
                      </div>
                    ))}
                  </div>
                )}
              </div>
            )}

            {/* Version History, Compare & Restore */}
            <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-3.5 space-y-2.5">
              <div className="flex items-center justify-between">
                <h3 className="text-sm font-semibold text-slate-100">Version History & Restore</h3>
                <GitCompare className="h-4 w-4 text-slate-400" />
              </div>

              <div className="flex items-center gap-1.5">
                <select
                  aria-label="Compare against version"
                  value={compareTargetVersionId}
                  onChange={(e) => setCompareTargetVersionId(e.target.value)}
                  className="flex-1 rounded border border-slate-700 bg-slate-950 px-2 py-1 text-[11px] text-slate-200"
                >
                  {versions.map((v) => (
                    <option key={v.versionId} value={v.versionId}>
                      v{v.versionNumber} ({v.placedCount} placed)
                    </option>
                  ))}
                </select>
                <button
                  type="button"
                  disabled={!compareTargetVersionId || !selectedVersionId}
                  onClick={() => void handleCompareVersions()}
                  className="px-2.5 py-1 rounded border border-indigo-400/40 bg-indigo-500/15 text-indigo-200 text-[11px] cursor-pointer"
                >
                  Compare
                </button>
              </div>

              {diffResult && (
                <div className="rounded bg-slate-950 border border-slate-800 p-2 space-y-1 text-[11px]">
                  <div className="font-medium text-indigo-300">
                    v{diffResult.versionANumber} vs v{diffResult.versionBNumber}
                  </div>
                  <div className="text-slate-400">
                    +{diffResult.addedCount} added, -{diffResult.removedCount} removed, {diffResult.movedCount} moved,{' '}
                    {diffResult.lockChangedCount} lock/review changed
                  </div>
                </div>
              )}

              <div className="space-y-1.5 max-h-48 overflow-y-auto">
                {versions.map((v) => (
                  <div
                    key={v.versionId}
                    className="rounded bg-slate-950/70 border border-slate-800 px-2.5 py-1.5 flex items-center justify-between"
                  >
                    <div>
                      <div className="font-medium text-slate-200">
                        v{v.versionNumber} ({v.placedCount} placed)
                      </div>
                      <div className="text-[10px] text-slate-500">
                        {v.hasOriginalOutput ? 'Original Rendered' : 'Layout Snapshot'}
                      </div>
                    </div>
                    <div className="flex items-center gap-1">
                      <button
                        type="button"
                        onClick={() => setSelectedVersionId(v.versionId)}
                        className="px-2 py-0.5 rounded border border-slate-700 text-[10px] text-slate-300 cursor-pointer"
                      >
                        Load
                      </button>
                      {v.versionId !== selectedVersionId && (
                        <button
                          type="button"
                          disabled={restoreMutation.isPending}
                          onClick={() => restoreMutation.mutate(v.versionId)}
                          className="px-2 py-0.5 rounded bg-amber-600/80 hover:bg-amber-500 text-[10px] text-white cursor-pointer"
                        >
                          Restore
                        </button>
                      )}
                    </div>
                  </div>
                ))}
              </div>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
