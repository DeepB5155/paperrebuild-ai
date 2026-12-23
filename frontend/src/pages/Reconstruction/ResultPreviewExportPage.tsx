import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { Link, useParams, useSearchParams } from 'react-router-dom';
import {
  AlertTriangle,
  ArrowDown,
  ArrowLeft,
  ArrowUp,
  CheckCircle2,
  Columns2,
  // Copy,
  Download,
  FileOutput,
  Film,
  // FileText,
  RefreshCw,
  Sparkles,
  Wand2,
} from 'lucide-react';
import { AssemblyReplayPlayer } from '../../components/AssemblyReplayPlayer';
import { ApiClientError } from '../../services/apiClient';
// Ollama (Option 2) disabled for now:
// import { fetchLocalLlmStatus, recoverPageText } from '../../services/documentIntelligenceApi';
import {
  createProjectExport,
  downloadAuthorizedExportFile,
  enhanceReconstructionVersion,
  fetchProjectExports,
  retryProjectExport,
} from '../../services/enhancementExportApi';
import { fetchAuthorizedImageBlobUrl } from '../../services/fragmentsApi';
import { fetchProjectById, fetchProjectPages } from '../../services/projectsApi';
import {
  fetchPageReconstructions,
  fetchReconstructionVersion,
} from '../../services/reconstructionApi';
import type {
  ExportFormat,
  ExportOutputType,
} from '../../types/enhancementExport';
// import type { LocalTextRecoveryResponse } from '../../types/documentIntelligence';

export function ResultPreviewExportPage() {
  const { projectId = '' } = useParams();
  const [searchParams] = useSearchParams();
  const queryClient = useQueryClient();

  const initialVersionParam = searchParams.get('versionId') ?? '';
  const initialTabParam = searchParams.get('tab');

  const [selectedPageId, setSelectedPageId] = useState<string>('');
  const [selectedVersionId, setSelectedVersionId] = useState<string>(initialVersionParam);
  const [outputTab, setOutputTab] = useState<'original' | 'seamless' | 'steps' | 'enhanced' | 'ai_fill' | 'compare'>(
    initialTabParam === 'seamless' ? 'seamless' : initialTabParam === 'steps' ? 'steps' : 'original',
  );

  // Authorized image preview URLs
  const [origUrl, setOrigUrl] = useState<string | null>(null);
  const [seamlessUrl, setSeamlessUrl] = useState<string | null>(null);
  const [enhUrl, setEnhUrl] = useState<string | null>(null);
  const [aiFillUrl, setAiFillUrl] = useState<string | null>(null);
  const [cleanOutput, setCleanOutput] = useState<boolean>(true);

  // Conventional Enhancement Controls (AI fill STRICTLY opt-in false by default!)
  const [lightingNorm, setLightingNorm] = useState<boolean>(true);
  const [bgCleanup, setBgCleanup] = useState<boolean>(true);
  const [colorNorm, setColorNorm] = useState<boolean>(true);
  const [denoiseStrength, setDenoiseStrength] = useState<number>(0.35);
  const [contrastGain, setContrastGain] = useState<number>(1.15);
  const [sharpenAmount, setSharpenAmount] = useState<number>(0.25);
  const [enableAiFill, setEnableAiFill] = useState<boolean>(false);
  const [restoreRuledLines, setRestoreRuledLines] = useState<boolean>(true);
  const [restorePaperGrain, setRestorePaperGrain] = useState<boolean>(true);
  // Ollama (Option 2) state disabled for now:
  // const [recoveryResult, setRecoveryResult] = useState<LocalTextRecoveryResponse | null>(null);
  // const [copiedTranscript, setCopiedTranscript] = useState<boolean>(false);

  // Export Builder Settings
  const [exportFormat, setExportFormat] = useState<ExportFormat>('Pdf');
  const [exportOutputType, setExportOutputType] = useState<ExportOutputType>('Original');
  const [pageSize, setPageSize] = useState<'original' | 'a4' | 'letter'>('a4');
  const [dpi, setDpi] = useState<number>(150);
  const [jpgQuality, setJpgQuality] = useState<number>(92);
  const [includeBoundaries, setIncludeBoundaries] = useState<boolean>(false);
  const [includeConfidence, setIncludeConfidence] = useState<boolean>(false);
  const [includeGaps, setIncludeGaps] = useState<boolean>(false);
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
    if (pagesQuery.data && pagesQuery.data.length > 0) {
      if (!selectedPageId) setSelectedPageId(pagesQuery.data[0].id);
      if (orderedPageIds.length === 0) {
        setOrderedPageIds(pagesQuery.data.map((p) => p.id));
      }
    }
  }, [pagesQuery.data, selectedPageId, orderedPageIds.length]);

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

  const exportsQuery = useQuery({
    queryKey: ['project-exports', projectId],
    queryFn: () => fetchProjectExports(projectId),
    enabled: Boolean(projectId),
  });

  const detail = detailQuery.data;

  // Fetch authorized preview blobs cleanly when active version or derivative hashes change
  useEffect(() => {
    if (!detail) {
      setOrigUrl(null);
      setSeamlessUrl(null);
      setEnhUrl(null);
      setAiFillUrl(null);
      return;
    }

    let active = true;
    const urls: string[] = [];

    if (detail.render) {
      fetchAuthorizedImageBlobUrl(`/api/v1/reconstructions/${detail.versionId}/original-image`)
        .then((u) => {
          urls.push(u);
          if (active) setOrigUrl(u);
        })
        .catch(() => active && setOrigUrl(null));

      if (detail.render.seamlessOutputStorageKey) {
        fetchAuthorizedImageBlobUrl(`/api/v1/reconstructions/${detail.versionId}/seamless-image`)
          .then((u) => {
            urls.push(u);
            if (active) setSeamlessUrl(u);
          })
          .catch(() => active && setSeamlessUrl(null));
      } else {
        setSeamlessUrl(null);
      }
    } else {
      setOrigUrl(null);
      setSeamlessUrl(null);
    }

    if (detail.enhancement) {
      fetchAuthorizedImageBlobUrl(`/api/v1/reconstructions/${detail.versionId}/enhanced-image`)
        .then((u) => {
          urls.push(u);
          if (active) setEnhUrl(u);
        })
        .catch(() => active && setEnhUrl(null));

      if (detail.enhancement.aiFillEnabled && detail.enhancement.aiFillOutputStorageKey) {
        fetchAuthorizedImageBlobUrl(`/api/v1/reconstructions/${detail.versionId}/ai-fill-image`)
          .then((u) => {
            urls.push(u);
            if (active) setAiFillUrl(u);
          })
          .catch(() => active && setAiFillUrl(null));
      } else {
        setAiFillUrl(null);
      }
    } else {
      setEnhUrl(null);
      setAiFillUrl(null);
    }

    return () => {
      active = false;
      if (typeof URL.revokeObjectURL === 'function') {
        for (const u of urls) URL.revokeObjectURL(u);
      }
    };
  }, [detail?.versionId, detail?.render?.outputSha256, detail?.enhancement?.enhancedSha256, detail?.enhancement?.aiFillSha256]);

  const enhanceMutation = useMutation({
    mutationFn: () => {
      const settingsPayload = {
        lightingNormalization: lightingNorm,
        backgroundCleanup: bgCleanup,
        colorNormalization: colorNorm,
        denoiseStrength,
        contrastGain,
        sharpenAmount,
        enableAiFill,
        ...(enableAiFill ? { cleanOutput, restoreRuledLines, restorePaperGrain } : {}),
      };
      return detail?.render?.seamlessOutputStorageKey
        ? enhanceReconstructionVersion(selectedVersionId, settingsPayload, true)
        : enhanceReconstructionVersion(selectedVersionId, settingsPayload);
    },
    onSuccess: async (res) => {
      setError(null);
      const v = res.enhancedVersion;
      const lineNote =
        res.enhancement.aiFillEnabled && (res.enhancement.ruledLinesRestoredCount ?? 0) > 0
          ? `, ${res.enhancement.ruledLinesRestoredCount} ruled-line bridge(s) restored`
          : '';
      setFeedback(
        `Created ${res.enhancement.outputLabel} Version ${v.versionNumber} linked strictly to Original Version (${res.sourceVersionId.slice(0, 8)})${res.enhancement.aiFillEnabled ? ` + labeled AI-generated fill derivative${lineNote}` : ''}.`,
      );
      setSelectedVersionId(v.versionId);
      setOutputTab(res.enhancement.aiFillEnabled ? 'ai_fill' : 'enhanced');
      await queryClient.invalidateQueries({ queryKey: ['page-reconstructions', selectedPageId] });
      queryClient.setQueryData(['reconstruction-version', v.versionId], v);
    },
    onError: (err) => {
      setFeedback(null);
      setError(err instanceof ApiClientError ? err.message : 'Enhancement failed.');
    },
  });

  // Ollama (Option 2) query/mutation disabled for now — uncomment to re-enable local offline text recovery:
  /*
  const localLlmStatusQuery = useQuery({
    queryKey: ['local-llm-status'],
    queryFn: () => fetchLocalLlmStatus(),
    staleTime: 30_000,
    retry: false,
  });

  const recoverTextMutation = useMutation({
    mutationFn: () => recoverPageText(projectId, selectedPageId, selectedVersionId || undefined),
    onSuccess: (res) => {
      setError(null);
      setRecoveryResult(res);
      setCopiedTranscript(false);
    },
    onError: (err) => {
      setError(err instanceof ApiClientError ? err.message : 'Local AI text recovery failed.');
    },
  });
  */

  const exportMutation = useMutation({
    mutationFn: async () => {
      // Collect selected page versions in user-chosen deterministic order (if multi-page) or default single selected
      let pageVersionIds: string[] | undefined;
      if (exportFormat === 'Pdf' && orderedPageIds.length > 1) {
        const resolved: string[] = [];
        for (const pid of orderedPageIds) {
          if (pid === selectedPageId && selectedVersionId) {
            resolved.push(selectedVersionId);
          } else {
            const pVersions = await fetchPageReconstructions(pid);
            if (pVersions.length > 0) {
              resolved.push(pVersions[0].versionId);
            }
          }
        }
        pageVersionIds = resolved.length > 0 ? resolved : undefined;
      } else if (selectedVersionId) {
        pageVersionIds = [selectedVersionId];
      }

      return createProjectExport(projectId, {
        format: exportFormat,
        outputType: exportOutputType,
        pageVersionIds,
        pageSize,
        dpi,
        jpgQuality,
        includeBoundaries,
        includeConfidence,
        includeGaps,
      });
    },
    onSuccess: async (exp) => {
      setError(null);
      setFeedback(`Export ready: ${exp.fileName} (${exp.outputLabel}, ${exp.pageCount} page(s)).`);
      await queryClient.invalidateQueries({ queryKey: ['project-exports', projectId] });
    },
    onError: (err) => {
      setFeedback(null);
      setError(err instanceof ApiClientError ? err.message : 'Export failed.');
    },
  });

  const retryMutation = useMutation({
    mutationFn: (exportId: string) => retryProjectExport(exportId),
    onSuccess: async (exp) => {
      setError(null);
      setFeedback(`Retried export ${exp.fileName} (${exp.status}).`);
      await queryClient.invalidateQueries({ queryKey: ['project-exports', projectId] });
    },
    onError: (err) => setError(err instanceof ApiClientError ? err.message : 'Export retry failed.'),
  });

  function movePageOrder(idx: number, delta: number) {
    const target = idx + delta;
    if (target < 0 || target >= orderedPageIds.length) return;
    const copy = [...orderedPageIds];
    [copy[idx], copy[target]] = [copy[target], copy[idx]];
    setOrderedPageIds(copy);
  }

  const pages = pagesQuery.data ?? [];
  const versions = versionsQuery.data ?? [];
  const exportsList = exportsQuery.data ?? [];

  return (
    <div className="max-w-7xl mx-auto space-y-6">
      {/* Header */}
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div className="space-y-1">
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
            <Link to={`/projects/${projectId}/editor`} className="text-amber-300 hover:text-amber-200">
              Manual Editor
            </Link>
          </div>
          <div className="flex items-center gap-2">
            <FileOutput className="h-5 w-5 text-emerald-400" />
            <h1 className="text-2xl font-semibold text-slate-100">Result Preview, Enhancement & Export</h1>
          </div>
          <p className="text-xs text-slate-400">
            Keep Original reconstruction immutable. Generate Enhanced or strictly opt-in labeled AI-fill derivatives separately, and export PNG, JPG, or ordered multi-page PDF.
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2 text-xs">
          <select
            aria-label="Select page"
            value={selectedPageId}
            onChange={(e) => {
              setSelectedPageId(e.target.value);
              setSelectedVersionId('');
            }}
            className="rounded-lg border border-slate-700 bg-slate-900 px-3 py-2 text-slate-100"
          >
            {pages.map((p) => (
              <option key={p.id} value={p.id}>
                Page {p.pageNumber} ({p.pageSize ?? 'Custom'})
              </option>
            ))}
          </select>

          <select
            aria-label="Select immutable version"
            value={selectedVersionId}
            onChange={(e) => setSelectedVersionId(e.target.value)}
            className="rounded-lg border border-slate-700 bg-slate-900 px-3 py-2 text-slate-100"
          >
            {versions.map((v) => (
              <option key={v.versionId} value={v.versionId}>
                v{v.versionNumber}
                {v.hasOriginalOutput ? ' [Original]' : ''}
                {v.hasEnhancedOutput ? ' [Enhanced]' : ''}
                {v.hasAiFillOutput ? ' [AI Fill]' : ''}
              </option>
            ))}
          </select>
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
        {/* LEFT 7 COLUMNS: Derivative Viewer & Side-by-Side Comparison */}
        <div className="lg:col-span-7 space-y-4">
          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="inline-flex rounded-lg border border-slate-700 bg-slate-950 p-0.5 text-xs">
                <button
                  type="button"
                  onClick={() => setOutputTab('original')}
                  className={`px-3 py-1 rounded-md cursor-pointer ${
                    outputTab === 'original' ? 'bg-emerald-600 text-white font-medium' : 'text-slate-300'
                  }`}
                >
                  Original reconstruction
                </button>
                <button
                  type="button"
                  onClick={() => setOutputTab('seamless')}
                  className={`px-3 py-1 rounded-md cursor-pointer ${
                    outputTab === 'seamless' ? 'bg-teal-600 text-white font-medium' : 'text-slate-300'
                  }`}
                >
                  Seamless Clean Result
                </button>
                <button
                  type="button"
                  onClick={() => setOutputTab('steps')}
                  className={`inline-flex items-center gap-1 px-3 py-1 rounded-md cursor-pointer ${
                    outputTab === 'steps' ? 'bg-violet-600 text-white font-medium' : 'text-slate-300'
                  }`}
                >
                  <Film className="h-3.5 w-3.5" /> Assembly Steps
                </button>
                <button
                  type="button"
                  onClick={() => setOutputTab('enhanced')}
                  className={`px-3 py-1 rounded-md cursor-pointer ${
                    outputTab === 'enhanced' ? 'bg-indigo-600 text-white font-medium' : 'text-slate-300'
                  }`}
                >
                  Enhanced derivative
                </button>
                <button
                  type="button"
                  onClick={() => setOutputTab('ai_fill')}
                  className={`px-3 py-1 rounded-md cursor-pointer ${
                    outputTab === 'ai_fill' ? 'bg-amber-600 text-white font-medium' : 'text-slate-300'
                  }`}
                >
                  AI-generated fill derivative
                </button>
                <button
                  type="button"
                  onClick={() => setOutputTab('compare')}
                  className={`inline-flex items-center gap-1 px-3 py-1 rounded-md cursor-pointer ${
                    outputTab === 'compare' ? 'bg-cyan-600 text-white font-medium' : 'text-slate-300'
                  }`}
                >
                  <Columns2 className="h-3.5 w-3.5" /> Side-by-Side
                </button>
              </div>
            </div>

            {outputTab === 'seamless' && (
              <div className="rounded-lg border border-teal-500/30 bg-slate-950 p-4 min-h-80 flex flex-col items-center justify-center gap-3">
                <span className="text-[11px] px-2 py-0.5 rounded bg-teal-500/15 text-teal-300 font-medium">
                  Seamless Clean Result (Refined Joints & Harmonized Exposure)
                </span>
                {aiFillUrl && detail?.enhancement?.settings?.cleanOutput ? (
                  <img src={aiFillUrl} alt="Seamless Clean Result" className="max-h-96 object-contain" />
                ) : enhUrl && detail?.render?.seamlessOutputStorageKey ? (
                  <img src={enhUrl} alt="Seamless Clean Result" className="max-h-96 object-contain" />
                ) : seamlessUrl ? (
                  <img src={seamlessUrl} alt="Seamless Clean Result" className="max-h-96 object-contain" />
                ) : (
                  <p className="text-xs text-slate-400">
                    Run 1-Click Auto-Assemble from the Upload Workspace (or render with Seamless Mode enabled) to view the blended final image.
                  </p>
                )}
                {(aiFillUrl || enhUrl || seamlessUrl) && (
                  <div className="flex flex-wrap items-center gap-2 pt-1">
                    <a
                      href={aiFillUrl && detail?.enhancement?.settings?.cleanOutput ? aiFillUrl : (enhUrl || seamlessUrl || '#')}
                      download={`assembled_v${detail?.versionNumber ?? 1}.png`}
                      className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-teal-600 hover:bg-teal-500 text-xs font-medium text-white"
                    >
                      <Download className="h-3.5 w-3.5" /> Download Ready PNG
                    </a>
                    <button
                      type="button"
                      onClick={() => setOutputTab('steps')}
                      className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg border border-violet-500/40 bg-violet-500/15 hover:bg-violet-500/25 text-xs text-violet-200 cursor-pointer"
                    >
                      <Film className="h-3.5 w-3.5" /> Replay Assembly Steps
                    </button>
                    <Link
                      to={`/projects/${projectId}/editor`}
                      className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg border border-slate-700 bg-slate-900 hover:bg-slate-800 text-xs text-slate-200"
                    >
                      Adjust Joints Manually
                    </Link>
                  </div>
                )}
              </div>
            )}

            {outputTab === 'steps' && (
              <AssemblyReplayPlayer
                versionId={selectedVersionId}
                initialSteps={detail?.render?.assemblySteps ?? undefined}
              />
            )}

            {outputTab === 'original' && (
              <div className="rounded-lg border border-emerald-500/30 bg-slate-950 p-4 min-h-80 flex flex-col items-center justify-center gap-2">
                <span className="text-[11px] px-2 py-0.5 rounded bg-emerald-500/15 text-emerald-300 font-medium">
                  Authoritative Label: Original reconstruction (Unmodified Fragment Pixels)
                </span>
                {origUrl ? (
                  <img src={origUrl} alt="Original reconstruction" className="max-h-96 object-contain" />
                ) : (
                  <p className="text-xs text-slate-400">Render original composite first or click Enhance Derivative (auto-renders linked original).</p>
                )}
              </div>
            )}

            {outputTab === 'enhanced' && (
              <div className="rounded-lg border border-indigo-500/30 bg-slate-950 p-4 min-h-80 flex flex-col items-center justify-center gap-2">
                <span className="text-[11px] px-2 py-0.5 rounded bg-indigo-500/15 text-indigo-300 font-medium">
                  Authoritative Label: Enhanced derivative
                </span>
                {enhUrl ? (
                  <img src={enhUrl} alt="Enhanced derivative" className="max-h-96 object-contain" />
                ) : (
                  <p className="text-xs text-slate-400">No enhanced derivative on this version yet. Configure cleanup settings and click Generate Enhanced Derivative.</p>
                )}
              </div>
            )}

            {outputTab === 'ai_fill' && (
              <div className="rounded-lg border border-amber-500/40 bg-slate-950 p-4 min-h-80 flex flex-col items-center justify-center gap-2">
                <span className="inline-flex items-center gap-1 text-[11px] px-2 py-0.5 rounded bg-amber-500/20 text-amber-200 font-medium">
                  <AlertTriangle className="h-3.5 w-3.5" /> Authoritative Label: AI-generated fill derivative (Generated areas visibly outlined)
                </span>
                {aiFillUrl && detail?.enhancement?.aiFillEnabled ? (
                  <>
                    <img src={aiFillUrl} alt="AI-generated fill derivative" className="max-h-96 object-contain" />
                    <div className="text-[11px] text-amber-300">
                      Generated regions: {detail.enhancement.generatedRegions.length} ({detail.enhancement.generatedPixelCount.toLocaleString()} synthesized pixels)
                    </div>
                  </>
                ) : (
                  <p className="text-xs text-slate-400">Opt-in AI Fill is OFF by default. Enable "Opt-in AI-generated gap fill" on the right to generate a separate annotated fill derivative.</p>
                )}
              </div>
            )}

            {outputTab === 'compare' && (
              <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
                <div className="rounded-lg border border-emerald-500/30 bg-slate-950 p-3 text-center space-y-2">
                  <div className="text-[11px] text-emerald-300 font-medium">Original reconstruction</div>
                  {origUrl ? (
                    <img src={origUrl} alt="Original comparison" className="max-h-72 mx-auto object-contain" />
                  ) : (
                    <span className="text-xs text-slate-500">Not rendered</span>
                  )}
                </div>
                <div className="rounded-lg border border-indigo-500/30 bg-slate-950 p-3 text-center space-y-2">
                  <div className="text-[11px] text-indigo-300 font-medium">Enhanced derivative</div>
                  {enhUrl ? (
                    <img src={enhUrl} alt="Enhanced comparison" className="max-h-72 mx-auto object-contain" />
                  ) : (
                    <span className="text-xs text-slate-500">Not generated</span>
                  )}
                </div>
              </div>
            )}
          </div>

          {/* Export History & Authorized Downloads */}
          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-3 text-xs">
            <h2 className="text-sm font-semibold text-slate-100">Export Jobs & Authorized Downloads ({exportsList.length})</h2>
            {exportsList.length === 0 ? (
              <p className="text-slate-400">No exports generated for this project yet.</p>
            ) : (
              <div className="space-y-2">
                {exportsList.map((exp) => (
                  <div
                    key={exp.id}
                    className="rounded-lg border border-slate-800 bg-slate-950/70 p-3 flex flex-wrap items-center justify-between gap-2"
                  >
                    <div className="space-y-0.5">
                      <div className="flex items-center gap-2">
                        <span className="font-mono font-semibold text-slate-100">{exp.fileName || `${exp.format} export`}</span>
                        <span className="px-1.5 py-0.5 rounded bg-slate-800 text-[10px] text-slate-300">
                          {exp.outputLabel}
                        </span>
                        <span className="px-1.5 py-0.5 rounded bg-emerald-500/15 text-[10px] text-emerald-300 inline-flex items-center gap-1">
                          <CheckCircle2 className="h-3 w-3" /> {exp.status} ({exp.progressPercent}%)
                        </span>
                      </div>
                      <div className="text-[11px] text-slate-400">
                        {exp.format.toUpperCase()} • {exp.pageCount} page(s) • {(exp.fileSizeBytes / 1024).toFixed(1)} KB • SHA {exp.sha256Hash?.slice(0, 12) ?? 'pending'}
                      </div>
                    </div>

                    <div className="flex items-center gap-1.5">
                      <button
                        type="button"
                        disabled={retryMutation.isPending}
                        onClick={() => retryMutation.mutate(exp.id)}
                        className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded border border-slate-700 text-slate-300 hover:text-white cursor-pointer"
                      >
                        <RefreshCw className="h-3 w-3" /> Retry
                      </button>
                      <button
                        type="button"
                        disabled={exp.status !== 'Completed'}
                        onClick={() => void downloadAuthorizedExportFile(exp.id, exp.fileName || `export.${exp.format.toLowerCase()}`)}
                        className="inline-flex items-center gap-1 px-3 py-1.5 rounded bg-emerald-600 hover:bg-emerald-500 disabled:opacity-40 text-white font-medium cursor-pointer"
                      >
                        <Download className="h-3.5 w-3.5" /> Download
                      </button>
                    </div>
                  </div>
                ))}
              </div>
            )}
          </div>
        </div>

        {/* RIGHT 5 COLUMNS: Enhancement Controls & Export Builder */}
        <div className="lg:col-span-5 space-y-4 text-xs">
          {/* Traditional Enhancement & Opt-in AI Fill */}
          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-3">
            <div className="flex items-center gap-2">
              <Wand2 className="h-4 w-4 text-indigo-400" />
              <h2 className="text-sm font-semibold text-slate-100">Conventional Enhancement Derivative</h2>
            </div>

            <div className="grid grid-cols-2 gap-2 text-[11px] text-slate-300">
              <label className="inline-flex items-center gap-2 cursor-pointer">
                <input type="checkbox" checked={lightingNorm} onChange={(e) => setLightingNorm(e.target.checked)} />
                Lighting normalization
              </label>
              <label className="inline-flex items-center gap-2 cursor-pointer">
                <input type="checkbox" checked={bgCleanup} onChange={(e) => setBgCleanup(e.target.checked)} />
                Background cleanup
              </label>
              <label className="inline-flex items-center gap-2 cursor-pointer">
                <input type="checkbox" checked={colorNorm} onChange={(e) => setColorNorm(e.target.checked)} />
                Color normalization
              </label>
            </div>

            <div className="space-y-2 text-[11px] text-slate-300">
              <label className="block space-y-1">
                Denoise Strength ({denoiseStrength.toFixed(2)})
                <input type="range" min={0} max={1} step={0.05} value={denoiseStrength} onChange={(e) => setDenoiseStrength(Number(e.target.value))} className="w-full" />
              </label>
              <label className="block space-y-1">
                Contrast Gain ({contrastGain.toFixed(2)}x)
                <input type="range" min={0.7} max={1.8} step={0.05} value={contrastGain} onChange={(e) => setContrastGain(Number(e.target.value))} className="w-full" />
              </label>
              <label className="block space-y-1">
                Sharpening ({sharpenAmount.toFixed(2)})
                <input type="range" min={0} max={1} step={0.05} value={sharpenAmount} onChange={(e) => setSharpenAmount(Number(e.target.value))} className="w-full" />
              </label>
            </div>

            <div className="rounded-lg border border-amber-500/30 bg-amber-950/20 p-2.5 space-y-1">
              <label className="inline-flex items-center gap-2 font-medium text-amber-200 cursor-pointer">
                <input type="checkbox" checked={enableAiFill} onChange={(e) => setEnableAiFill(e.target.checked)} />
                Opt-in: Generate labeled AI gap fill derivative
              </label>
              {enableAiFill && (
                <div className="space-y-1 pt-1 pl-1">
                  <label className="flex items-center gap-2 text-[11px] text-amber-100 cursor-pointer">
                    <input type="checkbox" checked={restoreRuledLines} onChange={(e) => setRestoreRuledLines(e.target.checked)} />
                    Restore ruled lines across narrow seam gaps (OpenCV)
                  </label>
                  <label className="flex items-center gap-2 text-[11px] text-amber-100 cursor-pointer">
                    <input type="checkbox" checked={restorePaperGrain} onChange={(e) => setRestorePaperGrain(e.target.checked)} />
                    Blend subtle paper grain inside filled gaps
                  </label>
                  <label className="flex items-center gap-2 text-[11px] text-teal-200 cursor-pointer">
                    <input type="checkbox" checked={cleanOutput} onChange={(e) => setCleanOutput(e.target.checked)} />
                    Clean final output (hide orange boxes &amp; warning bar)
                  </label>
                </div>
              )}
              <p className="text-[10px] text-amber-300/80">
                Off by default. When enabled, missing paper gaps are filled in a separate labeled derivative with explicit bounding annotations; original pixels are never overwritten.
              </p>
            </div>

            <button
              type="button"
              disabled={!selectedVersionId || enhanceMutation.isPending}
              onClick={() => enhanceMutation.mutate()}
              className="w-full inline-flex items-center justify-center gap-1.5 px-4 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-50 font-medium text-white cursor-pointer"
            >
              <Sparkles className="h-3.5 w-3.5" />
              {enhanceMutation.isPending ? 'Generating Derivative...' : 'Generate Enhanced Derivative'}
            </button>
          </div>

          {/* Option 2: Offline Local Ollama Text Recovery (disabled for now — uncomment to re-enable)
          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-3">
            <div className="flex items-center justify-between gap-2">
              <div className="flex items-center gap-2">
                <FileText className="h-4 w-4 text-cyan-400" />
                <h2 className="text-sm font-semibold text-slate-100">Local AI Text Recovery (Offline)</h2>
              </div>
              <button
                type="button"
                onClick={() => void localLlmStatusQuery.refetch()}
                className="text-[10px] text-slate-400 hover:text-slate-200 inline-flex items-center gap-1 cursor-pointer"
                title="Re-check local Ollama status"
              >
                <RefreshCw className="h-3 w-3" /> Check
              </button>
            </div>

            {localLlmStatusQuery.data?.available && localLlmStatusQuery.data?.modelReady ? (
              <div className="rounded-lg border border-emerald-500/30 bg-emerald-950/20 px-2.5 py-1.5 text-[11px] text-emerald-200 flex items-center gap-1.5">
                <CheckCircle2 className="h-3.5 w-3.5 shrink-0" />
                <span>Ready offline with <strong>{localLlmStatusQuery.data.configuredModel}</strong> (no API key or login)</span>
              </div>
            ) : (
              <div className="rounded-lg border border-slate-700 bg-slate-950/70 px-2.5 py-2 text-[11px] text-slate-300 space-y-1">
                <div className="flex items-center gap-1.5 text-amber-300 font-medium">
                  <AlertTriangle className="h-3.5 w-3.5 shrink-0" />
                  <span>{localLlmStatusQuery.data?.available ? 'Model Not Pulled Yet' : 'Local Ollama Not Detected'}</span>
                </div>
                <p className="text-[10px] text-slate-400">
                  {localLlmStatusQuery.data?.setupHint ??
                    'Install Ollama locally (no API key/login) and run: ollama pull qwen2.5vl:3b'}
                </p>
              </div>
            )}

            <button
              type="button"
              disabled={
                !selectedPageId ||
                !selectedVersionId ||
                recoverTextMutation.isPending ||
                !(localLlmStatusQuery.data?.available && localLlmStatusQuery.data?.modelReady)
              }
              onClick={() => recoverTextMutation.mutate()}
              className="w-full inline-flex items-center justify-center gap-1.5 px-4 py-2 rounded-lg bg-cyan-700 hover:bg-cyan-600 disabled:opacity-40 font-medium text-white cursor-pointer"
            >
              <Sparkles className="h-3.5 w-3.5" />
              {recoverTextMutation.isPending ? 'Analyzing with Local Model...' : 'Suggest Missing Text'}
            </button>

            {recoveryResult && (
              <div className="space-y-2 rounded-lg border border-cyan-500/30 bg-slate-950/80 p-3 text-[11px]">
                <div className="flex items-center justify-between gap-2">
                  <span className="px-1.5 py-0.5 rounded bg-amber-500/20 text-amber-200 text-[10px] font-semibold">
                    AI-SUGGESTED — REVIEW REQUIRED
                  </span>
                  <button
                    type="button"
                    onClick={() => {
                      void navigator.clipboard?.writeText(recoveryResult.recoveredText);
                      setCopiedTranscript(true);
                    }}
                    className="inline-flex items-center gap-1 text-[10px] text-cyan-300 hover:text-cyan-100 cursor-pointer"
                  >
                    <Copy className="h-3 w-3" /> {copiedTranscript ? 'Copied' : 'Copy Transcript'}
                  </button>
                </div>

                {recoveryResult.errorMessage ? (
                  <p className="text-rose-300">{recoveryResult.errorMessage}</p>
                ) : (
                  <>
                    <div className="grid grid-cols-1 gap-2">
                      <div className="rounded border border-slate-800 bg-slate-900/60 p-2">
                        <div className="text-[10px] text-slate-400 mb-1">Original OCR</div>
                        <pre className="whitespace-pre-wrap font-sans text-slate-300 max-h-28 overflow-auto">
                          {recoveryResult.originalOcrText || '(No extracted OCR text yet)'}
                        </pre>
                      </div>
                      <div className="rounded border border-cyan-500/30 bg-cyan-950/20 p-2">
                        <div className="text-[10px] text-cyan-300 mb-1">
                          AI-Suggested Transcript ({recoveryResult.modelUsed})
                        </div>
                        <pre className="whitespace-pre-wrap font-sans text-slate-100 max-h-36 overflow-auto">
                          {recoveryResult.recoveredText}
                        </pre>
                      </div>
                    </div>

                    {recoveryResult.changes.length > 0 && (
                      <div className="space-y-1">
                        <div className="text-[10px] text-slate-400 font-medium">Suggested Word Fixes</div>
                        <ul className="space-y-1 max-h-28 overflow-auto">
                          {recoveryResult.changes.map((ch, idx) => (
                            <li key={`${idx}-${ch.originalSnippet}`} className="text-[10px] text-slate-300">
                              <span className="text-slate-400">{ch.originalSnippet}</span>
                              {' -> '}
                              <span className="text-cyan-200 font-medium">{ch.suggestedText}</span>
                              {ch.reason ? <span className="text-slate-500"> ({ch.reason})</span> : null}
                            </li>
                          ))}
                        </ul>
                      </div>
                    )}
                  </>
                )}

                <p className="text-[10px] text-slate-500">{recoveryResult.disclaimer}</p>
              </div>
            )}
          </div>
          */}

          {/* Export Configuration Panel */}
          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-3">
            <h2 className="text-sm font-semibold text-slate-100">Export PNG, JPG, or Multi-Page PDF</h2>

            <div className="grid grid-cols-2 gap-2.5">
              <label className="space-y-1 text-[11px] text-slate-300">
                Format
                <select
                  aria-label="Export format"
                  value={exportFormat}
                  onChange={(e) => setExportFormat(e.target.value as ExportFormat)}
                  className="w-full rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-slate-100"
                >
                  <option value="Pdf">PDF (Multi-page supported)</option>
                  <option value="Png">PNG (Lossless RGBA gaps)</option>
                  <option value="Jpg">JPG (Flattened)</option>
                </select>
              </label>

              <label className="space-y-1 text-[11px] text-slate-300">
                Output Selection
                <select
                  aria-label="Output type"
                  value={exportOutputType}
                  onChange={(e) => setExportOutputType(e.target.value as ExportOutputType)}
                  className="w-full rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-slate-100"
                >
                  <option value="Original">Original reconstruction</option>
                  <option value="Enhanced">Enhanced derivative</option>
                  <option value="AiFill">AI-generated fill derivative</option>
                </select>
              </label>

              <label className="space-y-1 text-[11px] text-slate-300">
                Page Size
                <select
                  aria-label="Page size"
                  value={pageSize}
                  onChange={(e) => setPageSize(e.target.value as 'original' | 'a4' | 'letter')}
                  className="w-full rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-slate-100"
                >
                  <option value="original">Original Canvas Size</option>
                  <option value="a4">A4 Sheet</option>
                  <option value="letter">US Letter Sheet</option>
                </select>
              </label>

              <label className="space-y-1 text-[11px] text-slate-300">
                Resolution (DPI)
                <input
                  type="number"
                  aria-label="Export DPI"
                  min={72}
                  max={600}
                  value={dpi}
                  onChange={(e) => setDpi(Number(e.target.value) || 150)}
                  className="w-full rounded border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-slate-100"
                />
              </label>
            </div>

            {exportFormat === 'Jpg' && (
              <label className="block space-y-1 text-[11px] text-slate-300">
                JPG Quality ({jpgQuality}%)
                <input type="range" min={50} max={100} value={jpgQuality} onChange={(e) => setJpgQuality(Number(e.target.value))} className="w-full" />
              </label>
            )}

            <div className="space-y-1 text-[11px] text-slate-300">
              <div className="text-slate-400 font-medium">Optional Diagnostic Overlays (Export copy only):</div>
              <div className="flex flex-wrap gap-3">
                <label className="inline-flex items-center gap-1.5 cursor-pointer">
                  <input type="checkbox" checked={includeBoundaries} onChange={(e) => setIncludeBoundaries(e.target.checked)} />
                  Boundaries
                </label>
                <label className="inline-flex items-center gap-1.5 cursor-pointer">
                  <input type="checkbox" checked={includeConfidence} onChange={(e) => setIncludeConfidence(e.target.checked)} />
                  Confidence
                </label>
                <label className="inline-flex items-center gap-1.5 cursor-pointer">
                  <input type="checkbox" checked={includeGaps} onChange={(e) => setIncludeGaps(e.target.checked)} />
                  Highlight Gaps
                </label>
              </div>
            </div>

            {exportFormat === 'Pdf' && orderedPageIds.length > 1 && (
              <div className="space-y-1.5 border-t border-slate-800 pt-2">
                <div className="text-[11px] text-slate-400">Deterministic Multi-Page PDF Order:</div>
                {orderedPageIds.map((pid, idx) => {
                  const pg = pages.find((x) => x.id === pid);
                  return (
                    <div key={pid} className="flex items-center justify-between rounded bg-slate-950 border border-slate-800 px-2.5 py-1">
                      <span>#{idx + 1} — Page {pg?.pageNumber ?? idx + 1}</span>
                      <div className="flex items-center gap-1">
                        <button type="button" onClick={() => movePageOrder(idx, -1)} className="p-1 text-slate-400 hover:text-white cursor-pointer" title="Move up">
                          <ArrowUp className="h-3 w-3" />
                        </button>
                        <button type="button" onClick={() => movePageOrder(idx, 1)} className="p-1 text-slate-400 hover:text-white cursor-pointer" title="Move down">
                          <ArrowDown className="h-3 w-3" />
                        </button>
                      </div>
                    </div>
                  );
                })}
              </div>
            )}

            <button
              type="button"
              disabled={!selectedVersionId || exportMutation.isPending}
              onClick={() => exportMutation.mutate()}
              className="w-full inline-flex items-center justify-center gap-1.5 px-4 py-2 rounded-lg bg-emerald-600 hover:bg-emerald-500 disabled:opacity-50 font-medium text-white cursor-pointer"
            >
              <FileOutput className="h-3.5 w-3.5" />
              {exportMutation.isPending ? 'Building Export...' : `Export ${exportFormat.toUpperCase()} (${exportOutputType})`}
            </button>
          </div>
        </div>
      </div>
    </div>
  );
}
