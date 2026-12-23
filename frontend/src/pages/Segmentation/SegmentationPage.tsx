import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useMemo, useRef, useState, type MouseEvent } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  ArrowLeft,
  CheckCircle2,
  Combine,
  Layers,
  Save,
  Scan,
  Scissors,
  Trash2,
  UploadCloud,
} from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import { fetchProjectById, fetchProjectPages } from '../../services/projectsApi';
import { fetchProjectUploads } from '../../services/uploadsApi';
import {
  confirmPageFragments,
  deleteFragment,
  detectPageFragments,
  fetchAuthorizedImageBlobUrl,
  fetchPageFragments,
  mergePageFragments,
  splitFragment,
  updateFragment,
} from '../../services/fragmentsApi';
import type { EdgeType } from '../../types/fragments';

function FragmentAssetThumb({
  fragmentId,
  mode,
  alt,
}: {
  fragmentId: string;
  mode: 'image' | 'mask';
  alt: string;
}) {
  const [src, setSrc] = useState<string | null>(null);

  useEffect(() => {
    let active = true;
    let url: string | null = null;
    fetchAuthorizedImageBlobUrl(`/api/v1/fragments/${fragmentId}/${mode}`)
      .then((created) => {
        url = created;
        if (active) setSrc(created);
        else URL.revokeObjectURL(created);
      })
      .catch(() => {
        if (active) setSrc(null);
      });
    return () => {
      active = false;
      if (url && typeof URL.revokeObjectURL === 'function') URL.revokeObjectURL(url);
    };
  }, [fragmentId, mode]);

  if (!src) {
    return (
      <div className="h-24 w-full rounded bg-slate-950 border border-slate-800 flex items-center justify-center text-[11px] text-slate-500">
        Loading {mode}...
      </div>
    );
  }

  return (
    <img
      src={src}
      alt={alt}
      className="h-24 w-full object-contain rounded bg-slate-950 border border-slate-800"
    />
  );
}

export function SegmentationPage() {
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

  const [selectedPageId, setSelectedPageId] = useState<string>('');
  const [selectedUploadId, setSelectedUploadId] = useState<string>('');
  const [segmentationMode, setSegmentationMode] = useState<'automatic' | 'individual' | 'combined'>('automatic');
  const [detectOverlappingPieces, setDetectOverlappingPieces] = useState(true);
  const [minimumFragmentArea, setMinimumFragmentArea] = useState(500);
  const [showOverlayPreview, setShowOverlayPreview] = useState(false);

  const [selectedFragmentId, setSelectedFragmentId] = useState<string | null>(null);
  const [mergeSelectedIds, setMergeSelectedIds] = useState<string[]>([]);
  const [draftPolygon, setDraftPolygon] = useState<number[][] | null>(null);
  const [draggingVertexIdx, setDraggingVertexIdx] = useState<number | null>(null);
  const [splitMode, setSplitMode] = useState(false);
  const [cutPoints, setCutPoints] = useState<number[][]>([]);
  const [maskViewIds, setMaskViewIds] = useState<Record<string, boolean>>({});

  const [feedback, setFeedback] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const svgRef = useRef<SVGSVGElement | null>(null);
  const [canvasSrc, setCanvasSrc] = useState<string | null>(null);

  const pages = pagesQuery.data ?? [];

  useEffect(() => {
    if (pages.length > 0 && !selectedPageId) {
      setSelectedPageId(pages[0].id);
    }
  }, [pages, selectedPageId]);

  const uploadsQuery = useQuery({
    queryKey: ['project-uploads', projectId, 'all-for-seg'],
    queryFn: () => fetchProjectUploads(projectId, { page: 1, pageSize: 100 }),
    enabled: Boolean(projectId),
  });

  const pageUploads = useMemo(() => {
    const all = uploadsQuery.data?.items ?? [];
    if (!selectedPageId) return all;
    return all.filter((u) => u.pageId === selectedPageId || (pages.length === 1 && !u.pageId));
  }, [uploadsQuery.data, selectedPageId, pages.length]);

  useEffect(() => {
    if (pageUploads.length > 0 && (!selectedUploadId || !pageUploads.some((u) => u.id === selectedUploadId))) {
      setSelectedUploadId(pageUploads[0].id);
    }
  }, [pageUploads, selectedUploadId]);

  const fragmentsQuery = useQuery({
    queryKey: ['page-fragments', selectedPageId],
    queryFn: () => fetchPageFragments(selectedPageId, { page: 1, pageSize: 200 }),
    enabled: Boolean(selectedPageId),
  });

  const allFragments = fragmentsQuery.data?.items ?? [];
  const activeUpload = pageUploads.find((u) => u.id === selectedUploadId);
  const uploadFragments = useMemo(
    () => allFragments.filter((f) => !selectedUploadId || f.uploadId === selectedUploadId),
    [allFragments, selectedUploadId],
  );
  const selectedFragment = allFragments.find((f) => f.id === selectedFragmentId) ?? null;

  useEffect(() => {
    if (selectedFragment) {
      setDraftPolygon(selectedFragment.sourcePolygon.map((pt) => [...pt]));
    } else {
      setDraftPolygon(null);
    }
  }, [selectedFragment]);

  useEffect(() => {
    if (!selectedUploadId) {
      setCanvasSrc(null);
      return;
    }
    let active = true;
    let url: string | null = null;
    const relPath = showOverlayPreview
      ? `/api/v1/uploads/${selectedUploadId}/segmentation-preview`
      : `/api/v1/uploads/${selectedUploadId}/content?workingCopy=true`;

    fetchAuthorizedImageBlobUrl(relPath)
      .then((created) => {
        url = created;
        if (active) setCanvasSrc(created);
        else URL.revokeObjectURL(created);
      })
      .catch(() => {
        if (active && showOverlayPreview) {
          setShowOverlayPreview(false);
        }
      });

    return () => {
      active = false;
      if (url && typeof URL.revokeObjectURL === 'function') URL.revokeObjectURL(url);
    };
  }, [selectedUploadId, showOverlayPreview, fragmentsQuery.dataUpdatedAt]);

  const refreshFragments = () => {
    void queryClient.invalidateQueries({ queryKey: ['page-fragments', selectedPageId] });
    void queryClient.invalidateQueries({ queryKey: ['project-pages', projectId] });
    void queryClient.invalidateQueries({ queryKey: ['project', projectId] });
  };

  const detectMutation = useMutation({
    mutationFn: () =>
      detectPageFragments(selectedPageId, {
        uploadId: selectedUploadId || undefined,
        segmentationMode,
        removeBackground: true,
        detectOverlappingPieces,
        minimumFragmentArea,
        replaceExisting: true,
      }),
    onSuccess: (res) => {
      setError(null);
      setFeedback(`Detected ${res.totalDetected} fragment(s) across ${res.totalUploadsProcessed} upload(s).`);
      setSelectedFragmentId(res.fragments[0]?.id ?? null);
      setMergeSelectedIds([]);
      refreshFragments();
    },
    onError: (err) => {
      setFeedback(null);
      setError(err instanceof ApiClientError ? err.message : 'Segmentation failed.');
    },
  });

  const updateMutation = useMutation({
    mutationFn: ({
      id,
      edgeType,
      polygon,
    }: {
      id: string;
      edgeType?: EdgeType;
      polygon?: number[][];
    }) => updateFragment(id, { edgeType, polygon }),
    onSuccess: (updated) => {
      setError(null);
      setFeedback(`Saved updates for ${updated.fragmentCode}.`);
      refreshFragments();
    },
    onError: (err) => {
      setError(err instanceof ApiClientError ? err.message : 'Failed to update fragment.');
    },
  });

  const splitMutation = useMutation({
    mutationFn: ({ id, cutStart, cutEnd }: { id: string; cutStart: number[]; cutEnd: number[] }) =>
      splitFragment(id, { cutStart, cutEnd, minimumFragmentArea: 200 }),
    onSuccess: (parts) => {
      setError(null);
      setFeedback(`Split fragment into ${parts.map((p) => p.fragmentCode).join(' & ')}.`);
      setSplitMode(false);
      setCutPoints([]);
      setSelectedFragmentId(parts[0]?.id ?? null);
      refreshFragments();
    },
    onError: (err) => {
      setError(err instanceof ApiClientError ? err.message : 'Unable to split fragment along cut line.');
    },
  });

  const mergeMutation = useMutation({
    mutationFn: (ids: string[]) => mergePageFragments(selectedPageId, ids),
    onSuccess: (merged) => {
      setError(null);
      setFeedback(`Merged selected fragments into ${merged.fragmentCode}.`);
      setMergeSelectedIds([]);
      setSelectedFragmentId(merged.id);
      refreshFragments();
    },
    onError: (err) => {
      setError(err instanceof ApiClientError ? err.message : 'Failed to merge selected fragments.');
    },
  });

  const confirmMutation = useMutation({
    mutationFn: () => confirmPageFragments(selectedPageId),
    onSuccess: (res) => {
      setError(null);
      setFeedback(`Confirmed ${res.confirmedCount} fragment(s); page status is now ${res.pageStatus}.`);
      refreshFragments();
    },
    onError: (err) => {
      setError(err instanceof ApiClientError ? err.message : 'Unable to confirm fragment set.');
    },
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => deleteFragment(id),
    onSuccess: (_, id) => {
      setError(null);
      setFeedback('Fragment removed.');
      if (selectedFragmentId === id) setSelectedFragmentId(null);
      setMergeSelectedIds((prev) => prev.filter((x) => x !== id));
      refreshFragments();
    },
  });

  const viewWidth = activeUpload?.width && activeUpload.width > 0 ? activeUpload.width : 800;
  const viewHeight = activeUpload?.height && activeUpload.height > 0 ? activeUpload.height : 600;

  function toSvgCoords(e: MouseEvent<SVGSVGElement>): [number, number] | null {
    const svg = svgRef.current;
    if (!svg) return null;
    const rect = svg.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return null;
    const x = Math.max(0, Math.min(viewWidth, ((e.clientX - rect.left) / rect.width) * viewWidth));
    const y = Math.max(0, Math.min(viewHeight, ((e.clientY - rect.top) / rect.height) * viewHeight));
    return [Math.round(x * 10) / 10, Math.round(y * 10) / 10];
  }

  function handleSvgClick(e: MouseEvent<SVGSVGElement>) {
    if (!splitMode || !selectedFragment) return;
    const pt = toSvgCoords(e);
    if (!pt) return;
    setCutPoints((prev) => (prev.length >= 2 ? [pt] : [...prev, pt]));
  }

  function handleSvgMove(e: MouseEvent<SVGSVGElement>) {
    if (draggingVertexIdx === null || !draftPolygon) return;
    const pt = toSvgCoords(e);
    if (!pt) return;
    setDraftPolygon((prev) =>
      prev ? prev.map((v, idx) => (idx === draggingVertexIdx ? pt : v)) : prev,
    );
  }

  function toggleMergeId(id: string) {
    setMergeSelectedIds((prev) => (prev.includes(id) ? prev.filter((x) => x !== id) : [...prev, id]));
  }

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
            <Link to={`/projects/${projectId}/uploads`} className="inline-flex items-center gap-1 text-indigo-300 hover:text-indigo-200">
              <UploadCloud className="h-3.5 w-3.5" />
              Upload Workspace
            </Link>
          </div>
          <h1 className="text-2xl font-semibold text-slate-100">
            Fragment Segmentation {projectQuery.data ? `— ${projectQuery.data.name}` : ''}
          </h1>
          <p className="text-xs text-slate-400">
            Detect individual paper fragments, inspect binary alpha masks, edit boundary contours, split touching pieces, or merge fragments before OCR.
          </p>
        </div>

        <div className="flex items-center gap-2">
          <Link
            to={`/projects/${projectId}/fragments`}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-sky-500/40 bg-sky-500/15 hover:bg-sky-500/25 text-xs font-medium text-sky-200"
          >
            Fragment Library & OCR
          </Link>
          <button
            type="button"
            disabled={!selectedPageId || allFragments.length === 0 || confirmMutation.isPending}
            onClick={() => confirmMutation.mutate()}
            className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-emerald-600 hover:bg-emerald-500 disabled:opacity-50 text-xs font-medium text-white cursor-pointer"
          >
            <CheckCircle2 className="h-4 w-4" />
            {confirmMutation.isPending ? 'Confirming...' : `Confirm Fragment Set (${allFragments.length})`}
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

      <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 flex flex-wrap items-end gap-4">
        <div>
          <label className="block text-[11px] text-slate-400 mb-1" htmlFor="seg-page">Page</label>
          <select
            id="seg-page"
            value={selectedPageId}
            onChange={(e) => setSelectedPageId(e.target.value)}
            className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
          >
            {pages.map((p) => (
              <option key={p.id} value={p.id}>
                Page {p.pageNumber} ({p.status})
              </option>
            ))}
          </select>
        </div>

        <div>
          <label className="block text-[11px] text-slate-400 mb-1" htmlFor="seg-upload">Source Upload</label>
          <select
            id="seg-upload"
            value={selectedUploadId}
            onChange={(e) => {
              setSelectedUploadId(e.target.value);
              setSelectedFragmentId(null);
              setCutPoints([]);
            }}
            className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
          >
            {pageUploads.length === 0 && <option value="">No assigned uploads</option>}
            {pageUploads.map((u) => (
              <option key={u.id} value={u.id}>
                {u.originalFilename} ({u.uploadType})
              </option>
            ))}
          </select>
        </div>

        <div>
          <label className="block text-[11px] text-slate-400 mb-1" htmlFor="seg-mode">Segmentation Mode</label>
          <select
            id="seg-mode"
            value={segmentationMode}
            onChange={(e) => setSegmentationMode(e.target.value as 'automatic' | 'individual' | 'combined')}
            className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
          >
            <option value="automatic">Automatic (by upload type)</option>
            <option value="individual">Individual fragment</option>
            <option value="combined">Combined multi-fragment</option>
          </select>
        </div>

        <div>
          <label className="block text-[11px] text-slate-400 mb-1" htmlFor="seg-min-area">Min Area (px)</label>
          <input
            id="seg-min-area"
            type="number"
            min={64}
            max={50000}
            value={minimumFragmentArea}
            onChange={(e) => setMinimumFragmentArea(Number(e.target.value) || 500)}
            className="w-24 rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-xs text-slate-100"
          />
        </div>

        <label className="inline-flex items-center gap-1.5 text-xs text-slate-300 pb-1.5 cursor-pointer">
          <input
            type="checkbox"
            checked={detectOverlappingPieces}
            onChange={(e) => setDetectOverlappingPieces(e.target.checked)}
          />
          Split touching pieces
        </label>

        <button
          type="button"
          disabled={!selectedPageId || pageUploads.length === 0 || detectMutation.isPending}
          onClick={() => detectMutation.mutate()}
          className="ml-auto inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-50 text-xs font-medium text-white cursor-pointer"
        >
          <Scan className="h-3.5 w-3.5" />
          {detectMutation.isPending ? 'Segmenting...' : 'Detect Fragments'}
        </button>
      </div>

      <div className="grid grid-cols-1 lg:grid-cols-12 gap-5">
        <div className="lg:col-span-7 rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-3">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h2 className="text-sm font-semibold text-slate-100 flex items-center gap-1.5">
              <Layers className="h-4 w-4 text-indigo-400" />
              Segmentation Canvas {activeUpload ? `(${activeUpload.originalFilename})` : ''}
            </h2>
            <div className="flex items-center gap-2 text-xs">
              <label className="inline-flex items-center gap-1 text-slate-300 cursor-pointer">
                <input
                  type="checkbox"
                  checked={showOverlayPreview}
                  onChange={(e) => setShowOverlayPreview(e.target.checked)}
                />
                Server overlay
              </label>

              {selectedFragment && (
                <>
                  <button
                    type="button"
                    onClick={() => {
                      setSplitMode((v) => !v);
                      setCutPoints([]);
                    }}
                    className={`inline-flex items-center gap-1 px-2.5 py-1 rounded border text-[11px] cursor-pointer ${
                      splitMode
                        ? 'border-amber-500 bg-amber-500/20 text-amber-200'
                        : 'border-slate-700 text-slate-300 hover:bg-slate-800'
                    }`}
                  >
                    <Scissors className="h-3 w-3" />
                    {splitMode ? 'Cancel Split' : 'Split Tool'}
                  </button>

                  {draftPolygon && (
                    <button
                      type="button"
                      disabled={updateMutation.isPending}
                      onClick={() => updateMutation.mutate({ id: selectedFragment.id, polygon: draftPolygon })}
                      className="inline-flex items-center gap-1 px-2.5 py-1 rounded bg-sky-600 hover:bg-sky-500 text-white text-[11px] cursor-pointer"
                    >
                      <Save className="h-3 w-3" />
                      Save Boundary
                    </button>
                  )}
                </>
              )}
            </div>
          </div>

          {splitMode && selectedFragment && (
            <div className="rounded-lg border border-amber-500/30 bg-amber-950/30 px-3 py-2 text-[11px] text-amber-200 flex items-center justify-between gap-2">
              <span>
                Click 2 points across <strong>{selectedFragment.fragmentCode}</strong> to define a cut line ({cutPoints.length}/2 placed).
              </span>
              {cutPoints.length === 2 && (
                <button
                  type="button"
                  disabled={splitMutation.isPending}
                  onClick={() =>
                    splitMutation.mutate({
                      id: selectedFragment.id,
                      cutStart: cutPoints[0],
                      cutEnd: cutPoints[1],
                    })
                  }
                  className="px-2.5 py-1 rounded bg-amber-600 hover:bg-amber-500 text-white font-medium cursor-pointer"
                >
                  Apply Split
                </button>
              )}
            </div>
          )}

          <div className="relative rounded-lg border border-slate-800 bg-slate-950 overflow-hidden">
            {canvasSrc ? (
              <div className="relative w-full">
                <img src={canvasSrc} alt="Segmentation working canvas" className="w-full h-auto block select-none" />
                <svg
                  ref={svgRef}
                  viewBox={`0 0 ${viewWidth} ${viewHeight}`}
                  onClick={handleSvgClick}
                  onMouseMove={handleSvgMove}
                  onMouseUp={() => setDraggingVertexIdx(null)}
                  onMouseLeave={() => setDraggingVertexIdx(null)}
                  className="absolute inset-0 w-full h-full cursor-crosshair"
                >
                  {uploadFragments.map((frag) => {
                    const isSelected = frag.id === selectedFragmentId;
                    const poly = isSelected && draftPolygon ? draftPolygon : frag.sourcePolygon;
                    const pointsAttr = poly.map((p) => `${p[0]},${p[1]}`).join(' ');
                    return (
                      <g key={frag.id}>
                        <polygon
                          points={pointsAttr}
                          fill={isSelected ? 'rgba(56, 189, 248, 0.24)' : 'rgba(52, 211, 153, 0.14)'}
                          stroke={isSelected ? '#38bdf8' : '#34d399'}
                          strokeWidth={isSelected ? 3 : 2}
                          onClick={(ev) => {
                            if (splitMode) return;
                            ev.stopPropagation();
                            setSelectedFragmentId(frag.id);
                          }}
                        />
                        {isSelected &&
                          poly.slice(0, 32).map((pt, idx) => (
                            <circle
                              key={idx}
                              cx={pt[0]}
                              cy={pt[1]}
                              r={Math.max(4, Math.min(8, viewWidth / 120))}
                              fill="#fbbf24"
                              stroke="#0f172a"
                              strokeWidth={1.5}
                              onMouseDown={(ev) => {
                                if (splitMode) return;
                                ev.stopPropagation();
                                setDraggingVertexIdx(idx);
                              }}
                              className="cursor-grab"
                            />
                          ))}
                      </g>
                    );
                  })}
                  {cutPoints.length === 1 && (
                    <circle cx={cutPoints[0][0]} cy={cutPoints[0][1]} r={6} fill="#f59e0b" />
                  )}
                  {cutPoints.length === 2 && (
                    <line
                      x1={cutPoints[0][0]}
                      y1={cutPoints[0][1]}
                      x2={cutPoints[1][0]}
                      y2={cutPoints[1][1]}
                      stroke="#f59e0b"
                      strokeWidth={3}
                      strokeDasharray="6 4"
                    />
                  )}
                </svg>
              </div>
            ) : (
              <div className="h-64 flex items-center justify-center text-xs text-slate-500">
                Upload and assign an image to preview segmentation overlays.
              </div>
            )}
          </div>
        </div>

        <div className="lg:col-span-5 rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-3">
          <div className="flex items-center justify-between gap-2">
            <h2 className="text-sm font-semibold text-slate-100">
              Detected Fragments ({uploadFragments.length})
            </h2>
            {mergeSelectedIds.length >= 2 && (
              <button
                type="button"
                disabled={mergeMutation.isPending}
                onClick={() => mergeMutation.mutate(mergeSelectedIds)}
                className="inline-flex items-center gap-1 px-3 py-1 rounded bg-purple-600 hover:bg-purple-500 text-white text-xs font-medium cursor-pointer"
              >
                <Combine className="h-3.5 w-3.5" />
                Merge ({mergeSelectedIds.length})
              </button>
            )}
          </div>

          {uploadFragments.length === 0 ? (
            <div className="rounded-lg border border-slate-800 bg-slate-950/60 p-6 text-center text-xs text-slate-400">
              No fragments segmented yet for this upload. Click <strong>Detect Fragments</strong> above.
            </div>
          ) : (
            <div className="space-y-3 max-h-[640px] overflow-y-auto pr-1">
              {uploadFragments.map((frag) => {
                const isSelected = frag.id === selectedFragmentId;
                const isMasked = Boolean(maskViewIds[frag.id]);
                const isCheckedForMerge = mergeSelectedIds.includes(frag.id);
                return (
                  <div
                    key={frag.id}
                    onClick={() => setSelectedFragmentId(frag.id)}
                    className={`rounded-xl border p-3 space-y-2 transition cursor-pointer ${
                      isSelected
                        ? 'border-sky-500/60 bg-sky-950/20'
                        : 'border-slate-800 bg-slate-950/60 hover:border-slate-700'
                    }`}
                  >
                    <div className="flex items-center justify-between gap-2">
                      <div className="flex items-center gap-2">
                        <input
                          type="checkbox"
                          aria-label={`Select ${frag.fragmentCode} for merge`}
                          checked={isCheckedForMerge}
                          onChange={() => toggleMergeId(frag.id)}
                          onClick={(e) => e.stopPropagation()}
                        />
                        <span className="text-xs font-semibold text-slate-100">{frag.fragmentCode}</span>
                        <span className="text-[10px] px-2 py-0.5 rounded-full bg-slate-800 text-slate-300 border border-slate-700">
                          {frag.detectionStatus}
                        </span>
                      </div>

                      <div className="flex items-center gap-1.5" onClick={(e) => e.stopPropagation()}>
                        <button
                          type="button"
                          onClick={() =>
                            setMaskViewIds((prev) => ({ ...prev, [frag.id]: !prev[frag.id] }))
                          }
                          className="px-2 py-0.5 rounded border border-slate-700 text-[10px] text-slate-300 hover:bg-slate-800 cursor-pointer"
                        >
                          {isMasked ? 'Cutout' : 'Mask'}
                        </button>
                        <button
                          type="button"
                          title={`Delete ${frag.fragmentCode}`}
                          onClick={() => deleteMutation.mutate(frag.id)}
                          className="p-1 rounded border border-rose-500/30 text-rose-300 hover:bg-rose-950/40 cursor-pointer"
                        >
                          <Trash2 className="h-3 w-3" />
                        </button>
                      </div>
                    </div>

                    <FragmentAssetThumb
                      fragmentId={frag.id}
                      mode={isMasked ? 'mask' : 'image'}
                      alt={`${frag.fragmentCode} ${isMasked ? 'mask' : 'cutout'}`}
                    />

                    <div className="flex items-center justify-between gap-2 text-[11px] text-slate-400">
                      <span>
                        {frag.width}×{frag.height} px • Box ({frag.sourceX},{frag.sourceY}) • Quality{' '}
                        {frag.qualityScore?.toFixed(0) ?? '—'}
                      </span>
                      <select
                        aria-label={`Edge type for ${frag.fragmentCode}`}
                        value={frag.edgeType}
                        onClick={(e) => e.stopPropagation()}
                        onChange={(e) =>
                          updateMutation.mutate({
                            id: frag.id,
                            edgeType: e.target.value as EdgeType,
                          })
                        }
                        className="rounded border border-slate-700 bg-slate-900 px-1.5 py-0.5 text-[10px] text-slate-200"
                      >
                        <option value="Straight">Straight</option>
                        <option value="Irregular">Irregular</option>
                        <option value="Mixed">Mixed</option>
                        <option value="Unknown">Unknown</option>
                      </select>
                    </div>

                    {(frag.isTouchingSplit || frag.isOverlappingSuspect) && (
                      <div className="text-[10px] text-amber-300">
                        {frag.isTouchingSplit
                          ? 'Separated from touching component — inspect mask boundary.'
                          : 'Concave/overlapping shape detected — verify boundary.'}
                      </div>
                    )}
                  </div>
                );
              })}
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
