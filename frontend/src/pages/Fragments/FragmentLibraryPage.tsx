import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useMemo, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  ArrowLeft,
  Cpu,
  Eye,
  FileText,
  Layers,
  ShieldAlert,
} from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import { fetchProjectById, fetchProjectPages } from '../../services/projectsApi';
import {
  extractFragmentFeatures,
  extractPageFeatures,
  fetchAuthorizedImageBlobUrl,
  fetchFragmentFeatures,
  fetchPageFragments,
} from '../../services/fragmentsApi';
import type { EdgeType, FragmentDetailDto, FragmentFeatureDetailDto } from '../../types/fragments';

function FragmentBlobImage({ path, alt, className }: { path: string; alt: string; className?: string }) {
  const [src, setSrc] = useState<string | null>(null);

  useEffect(() => {
    let active = true;
    let url: string | null = null;
    fetchAuthorizedImageBlobUrl(path)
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
  }, [path]);

  if (!src) {
    return (
      <div className="h-24 w-full rounded bg-slate-950 border border-slate-800 flex items-center justify-center text-[11px] text-slate-500">
        Loading image...
      </div>
    );
  }

  return <img src={src} alt={alt} className={className ?? 'h-24 w-full object-contain rounded bg-slate-950 border border-slate-800'} />;
}

export function FragmentLibraryPage() {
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
  const [edgeFilter, setEdgeFilter] = useState<EdgeType | ''>('');
  const [qualityFilter, setQualityFilter] = useState<'all' | 'low' | 'needs_review'>('all');
  const [ocrFilter, setOcrFilter] = useState<'all' | 'with_ocr' | 'without_ocr'>('all');
  const [ocrEnabled, setOcrEnabled] = useState(true);

  const [selectedFragment, setSelectedFragment] = useState<FragmentDetailDto | null>(null);
  const [inspectedFeature, setInspectedFeature] = useState<FragmentFeatureDetailDto | null>(null);
  const [inspectLoading, setInspectLoading] = useState(false);
  const [feedback, setFeedback] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const pages = pagesQuery.data ?? [];
  useEffect(() => {
    if (pages.length > 0 && !selectedPageId) {
      setSelectedPageId(pages[0].id);
    }
  }, [pages, selectedPageId]);

  const fragmentsQuery = useQuery({
    queryKey: ['page-fragments', selectedPageId],
    queryFn: () => fetchPageFragments(selectedPageId, { page: 1, pageSize: 200 }),
    enabled: Boolean(selectedPageId),
  });

  const refreshFragments = () => {
    void queryClient.invalidateQueries({ queryKey: ['page-fragments', selectedPageId] });
  };

  const extractAllMutation = useMutation({
    mutationFn: () => extractPageFeatures(selectedPageId, { ocrEnabled }),
    onSuccess: (res) => {
      setError(null);
      setFeedback(`Extracted versioned geometry, edge, visual & OCR features for ${res.totalExtracted} fragment(s).`);
      refreshFragments();
    },
    onError: (err) => {
      setError(err instanceof ApiClientError ? err.message : 'Feature extraction failed.');
    },
  });

  async function handleInspect(frag: FragmentDetailDto) {
    setSelectedFragment(frag);
    setError(null);
    setInspectLoading(true);
    try {
      const detail = frag.hasFeatures
        ? await fetchFragmentFeatures(frag.id)
        : await extractFragmentFeatures(frag.id, { ocrEnabled });
      setInspectedFeature(detail);
      if (!frag.hasFeatures) refreshFragments();
    } catch (err) {
      setError(err instanceof ApiClientError ? err.message : 'Unable to load feature diagnostics.');
    } finally {
      setInspectLoading(false);
    }
  }

  const filteredFragments = useMemo(() => {
    const items = fragmentsQuery.data?.items ?? [];
    return items.filter((f) => {
      if (edgeFilter && f.edgeType !== edgeFilter) return false;
      if (qualityFilter === 'low' && (f.qualityScore ?? 100) >= 60) return false;
      if (qualityFilter === 'needs_review' && f.detectionStatus !== 'Detected') return false;
      if (ocrFilter === 'with_ocr' && !f.ocrPreview) return false;
      if (ocrFilter === 'without_ocr' && Boolean(f.ocrPreview)) return false;
      return true;
    });
  }, [fragmentsQuery.data, edgeFilter, qualityFilter, ocrFilter]);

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
            <Link to={`/projects/${projectId}/segmentation`} className="inline-flex items-center gap-1 text-indigo-300 hover:text-indigo-200">
              <Layers className="h-3.5 w-3.5" />
              Segmentation
            </Link>
          </div>
          <h1 className="text-2xl font-semibold text-slate-100">
            Fragment Library & OCR Inspector {projectQuery.data ? `— ${projectQuery.data.name}` : ''}
          </h1>
          <p className="text-xs text-slate-400">
            Mask-isolated geometry, edge signatures, visual/table descriptors, and PaddleOCR evidence with versioned diagnostics.
          </p>
        </div>

        <div className="flex items-center gap-3">
          <label className="inline-flex items-center gap-1.5 text-xs text-slate-300 cursor-pointer">
            <input
              type="checkbox"
              checked={ocrEnabled}
              onChange={(e) => setOcrEnabled(e.target.checked)}
            />
            Enable OCR
          </label>
          <button
            type="button"
            disabled={!selectedPageId || (fragmentsQuery.data?.items?.length ?? 0) === 0 || extractAllMutation.isPending}
            onClick={() => extractAllMutation.mutate()}
            className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-50 text-xs font-medium text-white cursor-pointer"
          >
            <Cpu className="h-4 w-4" />
            {extractAllMutation.isPending ? 'Extracting...' : 'Extract Features & OCR'}
          </button>
          <Link
            to={`/projects/${projectId}/matches`}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-purple-500/40 bg-purple-500/15 hover:bg-purple-500/25 text-xs font-medium text-purple-200"
          >
            Candidate Matches
          </Link>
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

      <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 flex flex-wrap items-center gap-3">
        <select
          aria-label="Filter by page"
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
          aria-label="Filter by edge type"
          value={edgeFilter}
          onChange={(e) => setEdgeFilter(e.target.value as EdgeType | '')}
          className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
        >
          <option value="">All edge types</option>
          <option value="Straight">Straight</option>
          <option value="Irregular">Irregular</option>
          <option value="Mixed">Mixed</option>
        </select>

        <select
          aria-label="Filter by quality"
          value={qualityFilter}
          onChange={(e) => setQualityFilter(e.target.value as 'all' | 'low' | 'needs_review')}
          className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
        >
          <option value="all">All quality & review states</option>
          <option value="low">Low quality (&lt; 60)</option>
          <option value="needs_review">Needs review</option>
        </select>

        <select
          aria-label="Filter by OCR availability"
          value={ocrFilter}
          onChange={(e) => setOcrFilter(e.target.value as 'all' | 'with_ocr' | 'without_ocr')}
          className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
        >
          <option value="all">All OCR states</option>
          <option value="with_ocr">OCR text available</option>
          <option value="without_ocr">No OCR text</option>
        </select>
      </div>

      <div className="grid grid-cols-1 lg:grid-cols-12 gap-5">
        <div className="lg:col-span-7 grid grid-cols-1 sm:grid-cols-2 gap-4 content-start">
          {filteredFragments.length === 0 ? (
            <div className="sm:col-span-2 rounded-xl border border-slate-800 bg-slate-900/50 p-8 text-center text-xs text-slate-400">
              No fragments match the current filters.
            </div>
          ) : (
            filteredFragments.map((frag) => (
              <div key={frag.id} className="rounded-xl border border-slate-800 bg-slate-900/60 p-3 space-y-2.5">
                <FragmentBlobImage path={`/api/v1/fragments/${frag.id}/image`} alt={frag.fragmentCode} />

                <div className="flex items-center justify-between gap-2">
                  <span className="text-xs font-semibold text-slate-100">{frag.fragmentCode}</span>
                  <span className="text-[10px] px-2 py-0.5 rounded-full border border-slate-700 bg-slate-800 text-slate-300">
                    {frag.edgeType} • {frag.detectionStatus}
                  </span>
                </div>

                <div className="text-[11px] text-slate-400">
                  {frag.width}×{frag.height} px • Seg Quality {frag.qualityScore?.toFixed(0) ?? '—'}
                  {frag.featureQualityScore !== null && frag.featureQualityScore !== undefined && (
                    <> • Feature {frag.featureQualityScore.toFixed(0)}</>
                  )}
                </div>

                <div className="rounded border border-slate-800 bg-slate-950/70 p-2 text-[11px] text-slate-300 min-h-[42px]">
                  {frag.ocrPreview ? (
                    <div className="space-y-0.5">
                      <div className="flex items-center justify-between text-[10px] text-sky-300">
                        <span className="inline-flex items-center gap-1">
                          <FileText className="h-3 w-3" /> OCR Preview
                        </span>
                        <span>{((frag.ocrConfidence ?? 0) * 100).toFixed(0)}% conf</span>
                      </div>
                      <div className="truncate">{frag.ocrPreview}</div>
                    </div>
                  ) : (
                    <span className="text-slate-500">
                      {frag.hasFeatures ? 'No printed OCR text detected' : 'Features not extracted yet'}
                    </span>
                  )}
                </div>

                <button
                  type="button"
                  onClick={() => void handleInspect(frag)}
                  className="w-full inline-flex items-center justify-center gap-1.5 rounded-lg border border-sky-500/40 bg-sky-500/15 hover:bg-sky-500/25 py-1.5 text-xs font-medium text-sky-200 cursor-pointer"
                >
                  <Eye className="h-3.5 w-3.5" />
                  Inspect Features & Debug
                </button>
              </div>
            ))
          )}
        </div>

        <div className="lg:col-span-5 rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-4">
          <h2 className="text-sm font-semibold text-slate-100">
            Feature & OCR Debug Inspector {selectedFragment ? `(${selectedFragment.fragmentCode})` : ''}
          </h2>

          {inspectLoading ? (
            <div className="text-xs text-slate-400 py-8 text-center">Extracting & loading features...</div>
          ) : inspectedFeature ? (
            <div className="space-y-3 text-xs">
              {inspectedFeature.hasDebugOverlay && (
                <FragmentBlobImage
                  path={`/api/v1/fragments/${inspectedFeature.fragmentId}/features/debug-image`}
                  alt={`${inspectedFeature.fragmentCode} debug visualization`}
                  className="w-full h-56 object-contain rounded-lg bg-slate-950 border border-slate-800"
                />
              )}

              <div className="grid grid-cols-2 gap-2 rounded-lg border border-slate-800 bg-slate-950/70 p-2.5 text-[11px] text-slate-300">
                <div>Version: v{inspectedFeature.featureVersion}</div>
                <div>Feature Quality: {inspectedFeature.qualityIndicators.featureQualityScore}</div>
                <div>Area: {inspectedFeature.geometry.areaPx} px²</div>
                <div>Solidity: {inspectedFeature.geometry.solidity}</div>
                <div>Edge Segments: {inspectedFeature.edges.segments.length}</div>
                <div>ORB Keypoints: {inspectedFeature.visual.keypointCount}</div>
                <div>Table Lines: {inspectedFeature.visual.tableLineCount}</div>
                <div>OCR Boxes: {inspectedFeature.ocr.boxCount} ({inspectedFeature.ocr.status})</div>
              </div>

              <div className="rounded-lg border border-slate-800 bg-slate-950/70 p-2.5 space-y-1">
                <div className="text-[11px] font-semibold text-slate-200">Content Hints</div>
                <div className="text-[11px] text-indigo-300">
                  {inspectedFeature.visual.contentTypeHints.join(', ')}
                </div>
              </div>

              <div className="rounded-lg border border-amber-500/30 bg-amber-950/20 p-2.5 space-y-1 text-[11px] text-amber-200/90">
                <div className="flex items-center gap-1 font-semibold">
                  <ShieldAlert className="h-3.5 w-3.5 shrink-0" />
                  OCR Evidence & Limitations
                </div>
                <p className="text-slate-300">{inspectedFeature.ocr.limitations}</p>
                {inspectedFeature.ocr.recognizedText && (
                  <pre className="mt-1 whitespace-pre-wrap rounded bg-slate-950 p-2 text-[11px] text-slate-100 border border-slate-800">
                    {inspectedFeature.ocr.recognizedText}
                  </pre>
                )}
              </div>
            </div>
          ) : (
            <div className="text-xs text-slate-400 py-8 text-center">
              Select <strong>Inspect Features & Debug</strong> on any fragment to view geometry, edge profiles, table/diagram lines, and OCR boxes.
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
