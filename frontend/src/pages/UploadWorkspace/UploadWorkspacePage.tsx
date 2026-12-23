import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState, type ChangeEvent, type DragEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import {
  Activity,
  AlertTriangle,
  ArrowLeft,
  CheckCircle2,
  ExternalLink,
  FileWarning,
  RefreshCw,
  RotateCcw,
  ShieldCheck,
  Sparkles,
  Trash2,
  UploadCloud,
  X,
} from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import { fetchProjectById, fetchProjectPages } from '../../services/projectsApi';
import { autoReconstructPage, subscribeAutoReconstructStream } from '../../services/reconstructionApi';
import type { AutoReconstructProgressEvent } from '../../types/reconstruction';

const ASSEMBLY_STAGES: { key: string; label: string }[] = [
  { key: 'preprocess', label: 'Preprocess & illumination check' },
  { key: 'segment', label: 'Segment paper fragments' },
  { key: 'features_ocr', label: 'Extract contours, ruled lines & OCR' },
  { key: 'matching', label: 'Score pairwise seam matches' },
  { key: 'solve', label: 'Solve global page layout' },
  { key: 'render_and_blend', label: 'Stitch & capture assembly replay' },
];
import {
  deleteUpload,
  fetchProjectUploads,
  fetchUploadPreviewUrl,
  fetchUploadQualityReport,
  fetchUploadSignedUrl,
  preprocessProject,
  preprocessUpload,
  replaceUpload,
  updateUpload,
  uploadSingleFileWithProgress,
} from '../../services/uploadsApi';
import type { QualityStatus, UploadDto, UploadQualityReportDto, UploadType } from '../../types/uploads';

type QueueStatus = 'queued' | 'uploading' | 'completed' | 'duplicate' | 'failed' | 'cancelled';

interface QueuedFileItem {
  localId: string;
  file: File;
  previewUrl: string;
  uploadType: UploadType;
  pageId: string | null;
  idempotencyKey: string;
  progress: number;
  status: QueueStatus;
  errorMessage?: string;
}

const ACCEPTED_EXTENSIONS = new Set(['.jpg', '.jpeg', '.png', '.webp', '.tif', '.tiff']);

function UploadThumbnail({ upload }: { upload: UploadDto }) {
  const [src, setSrc] = useState<string | null>(null);

  useEffect(() => {
    let active = true;
    let createdUrl: string | null = null;
    fetchUploadPreviewUrl(upload.id, Boolean(upload.hasPreprocessingResult))
      .then((url) => {
        createdUrl = url;
        if (active) setSrc(url);
        else URL.revokeObjectURL(url);
      })
      .catch(() => {
        if (active) setSrc(null);
      });
    return () => {
      active = false;
      if (createdUrl) URL.revokeObjectURL(createdUrl);
    };
  }, [upload.id, upload.hasPreprocessingResult]);

  if (!src) {
    return (
      <div className="h-24 w-full rounded-lg bg-slate-950 border border-slate-800 flex items-center justify-center text-xs text-slate-500">
        Loading preview...
      </div>
    );
  }

  return (
    <img
      src={src}
      alt={upload.originalFilename}
      className="h-24 w-full object-contain rounded-lg bg-slate-950 border border-slate-800"
    />
  );
}

function qualityBadgeStyle(status?: QualityStatus | null): string {
  if (status === 'Good') return 'bg-emerald-500/15 text-emerald-300 border-emerald-500/40';
  if (status === 'Warning') return 'bg-amber-500/15 text-amber-300 border-amber-500/40';
  if (status === 'Poor') return 'bg-rose-500/15 text-rose-300 border-rose-500/40';
  return 'bg-slate-800 text-slate-400 border-slate-700';
}

export function UploadWorkspacePage() {
  const { projectId = '' } = useParams();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const replaceInputRef = useRef<HTMLInputElement | null>(null);
  const [replaceTargetId, setReplaceTargetId] = useState<string | null>(null);
  const [expandedReportUploadId, setExpandedReportUploadId] = useState<string | null>(null);
  const [qualityReports, setQualityReports] = useState<Record<string, UploadQualityReportDto>>({});
  const [loadingReportId, setLoadingReportId] = useState<string | null>(null);
  const [liveProgress, setLiveProgress] = useState<AutoReconstructProgressEvent | null>(null);
  const [stageStates, setStageStates] = useState<Record<string, { status: string; message: string }>>({});
  const streamAbortRef = useRef<AbortController | null>(null);

  useEffect(() => {
    return () => {
      streamAbortRef.current?.abort();
    };
  }, []);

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

  const [page, setPage] = useState(1);
  const [filterPageId, setFilterPageId] = useState('');
  const uploadsQuery = useQuery({
    queryKey: ['project-uploads', projectId, page, filterPageId],
    queryFn: () => fetchProjectUploads(projectId, { page, pageSize: 24, pageId: filterPageId || undefined }),
    enabled: Boolean(projectId),
  });

  const [uploadType, setUploadType] = useState<UploadType>('Individual');
  const [assignedPageId, setAssignedPageId] = useState<string>('');
  const [queue, setQueue] = useState<QueuedFileItem[]>([]);
  const [isDragging, setIsDragging] = useState(false);
  const [globalError, setGlobalError] = useState<string | null>(null);
  const controllersRef = useRef(new Map<string, AbortController>());

  useEffect(() => {
    const project = projectQuery.data;
    if (!project) return;
    if (project.inputMode === 'Combined') setUploadType('Combined');
    else if (project.inputMode === 'Individual') setUploadType('Individual');
  }, [projectQuery.data]);

  useEffect(() => {
    const pages = pagesQuery.data;
    if (pages && pages.length > 0 && !assignedPageId) {
      setAssignedPageId(pages[0].id);
    }
  }, [pagesQuery.data, assignedPageId]);

  useEffect(() => {
    return () => {
      controllersRef.current.forEach((ctrl) => ctrl.abort());
      queue.forEach((item) => URL.revokeObjectURL(item.previewUrl));
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const refreshUploads = () => {
    void queryClient.invalidateQueries({ queryKey: ['project-uploads', projectId] });
    void queryClient.invalidateQueries({ queryKey: ['project', projectId] });
  };

  const updatePageMutation = useMutation({
    mutationFn: ({ uploadId, pageId }: { uploadId: string; pageId: string | null }) =>
      updateUpload(uploadId, { pageId, updatePageId: true }),
    onSuccess: refreshUploads,
  });

  const deleteMutation = useMutation({
    mutationFn: (uploadId: string) => deleteUpload(uploadId),
    onSuccess: refreshUploads,
  });

  const replaceMutation = useMutation({
    mutationFn: ({ uploadId, file }: { uploadId: string; file: File }) => replaceUpload(uploadId, file),
    onSuccess: (replaced) => {
      setGlobalError(null);
      void preprocessUpload(replaced.id)
        .then((report) => {
          setQualityReports((prev) => ({ ...prev, [replaced.id]: report }));
          refreshUploads();
        })
        .catch(() => undefined);
      refreshUploads();
    },
    onError: (err) => {
      setGlobalError(err instanceof ApiClientError ? err.message : 'Failed to replace file.');
    },
  });

  const analyzeProjectMutation = useMutation({
    mutationFn: () => preprocessProject(projectId),
    onSuccess: (result) => {
      setGlobalError(null);
      setQualityReports((prev) => {
        const next = { ...prev };
        for (const r of result.processed) {
          next[r.uploadId] = r;
        }
        return next;
      });
      refreshUploads();
    },
    onError: (err) => {
      setGlobalError(err instanceof ApiClientError ? err.message : 'Quality analysis service unavailable.');
    },
  });

  const autoRebuildMutation = useMutation({
    mutationFn: async (forceReprocess: boolean) => {
      const targetPageId = assignedPageId || pages[0]?.id;
      if (!targetPageId) {
        throw new Error('Create or assign a page before running 1-Click Auto-Assemble.');
      }

      streamAbortRef.current?.abort();
      const abortController = new AbortController();
      streamAbortRef.current = abortController;
      setStageStates({});
      setLiveProgress({
        runId: 'pending',
        pageId: targetPageId,
        stage: 'preprocess',
        status: 'running',
        progressPercent: 2,
        message: 'Connecting to live assembly stream...',
        timestamp: new Date().toISOString(),
      });

      void subscribeAutoReconstructStream(
        targetPageId,
        (evt) => {
          setLiveProgress(evt);
          if (evt.stage !== 'completed') {
            setStageStates((prev) => ({
              ...prev,
              [evt.stage]: { status: evt.status, message: evt.message },
            }));
          }
        },
        abortController.signal,
      ).catch(() => undefined);

      try {
        return await autoReconstructPage(targetPageId, {
          seamlessBlend: true,
          cleanOutput: true,
          equalizeExposure: true,
          forceReprocess,
        });
      } finally {
        abortController.abort();
      }
    },
    onSuccess: (result) => {
      setGlobalError(null);
      setLiveProgress(null);
      refreshUploads();
      navigate(`/projects/${projectId}/export?versionId=${result.enhancedVersionId}&tab=seamless`);
    },
    onError: (err) => {
      streamAbortRef.current?.abort();
      setGlobalError(err instanceof Error ? err.message : '1-Click Auto-Assemble failed.');
    },
  });

  async function handleInspectQuality(u: UploadDto) {
    if (expandedReportUploadId === u.id) {
      setExpandedReportUploadId(null);
      return;
    }

    setExpandedReportUploadId(u.id);
    if (qualityReports[u.id]) return;

    setLoadingReportId(u.id);
    try {
      const report = u.hasPreprocessingResult
        ? await fetchUploadQualityReport(u.id)
        : await preprocessUpload(u.id);
      setQualityReports((prev) => ({ ...prev, [u.id]: report }));
      if (!u.hasPreprocessingResult) refreshUploads();
    } catch (err) {
      setGlobalError(err instanceof ApiClientError ? err.message : 'Failed to load image quality report.');
    } finally {
      setLoadingReportId(null);
    }
  }

  function enqueueFiles(fileList: FileList | File[]) {
    const files = Array.from(fileList);
    const items: QueuedFileItem[] = files.map((file) => {
      const ext = file.name.includes('.') ? file.name.slice(file.name.lastIndexOf('.')).toLowerCase() : '';
      const validExt = ACCEPTED_EXTENSIONS.has(ext);
      return {
        localId: crypto.randomUUID ? crypto.randomUUID() : `${Date.now()}-${Math.random()}`,
        file,
        previewUrl: URL.createObjectURL(file),
        uploadType,
        pageId: assignedPageId || null,
        idempotencyKey: crypto.randomUUID ? crypto.randomUUID() : `${file.name}-${file.size}-${Date.now()}`,
        progress: 0,
        status: validExt ? 'queued' : 'failed',
        errorMessage: validExt ? undefined : 'Unsupported extension (use JPG, PNG, WebP, or TIFF).',
      };
    });

    setQueue((prev) => [...prev, ...items]);
    void startPendingUploads(items.filter((i) => i.status === 'queued'));
  }

  async function runSingleUpload(item: QueuedFileItem) {
    const controller = new AbortController();
    controllersRef.current.set(item.localId, controller);

    setQueue((prev) =>
      prev.map((q) => (q.localId === item.localId ? { ...q, status: 'uploading', progress: 5, errorMessage: undefined } : q)),
    );

    try {
      const batchResult = await uploadSingleFileWithProgress(
        projectId,
        item.file,
        {
          uploadType: item.uploadType,
          pageId: item.pageId,
          idempotencyKey: item.idempotencyKey,
        },
        {
          signal: controller.signal,
          onProgress: (pct) => {
            setQueue((prev) =>
              prev.map((q) => (q.localId === item.localId ? { ...q, progress: pct } : q)),
            );
          },
        },
      );

      setQueue((prev) =>
        prev.map((q) => (q.localId === item.localId ? { ...q, status: 'completed', progress: 100 } : q)),
      );
      refreshUploads();

      if (batchResult.uploaded?.length) {
        void Promise.all(
          batchResult.uploaded.map((u) =>
            preprocessUpload(u.id)
              .then((report) => {
                setQualityReports((prev) => ({ ...prev, [u.id]: report }));
              })
              .catch(() => undefined),
          ),
        ).finally(() => refreshUploads());
      }
    } catch (err) {
      if (err instanceof DOMException && err.name === 'AbortError') {
        setQueue((prev) =>
          prev.map((q) => (q.localId === item.localId ? { ...q, status: 'cancelled', errorMessage: 'Cancelled by user' } : q)),
        );
      } else if (err instanceof ApiClientError && err.statusCode === 409) {
        setQueue((prev) =>
          prev.map((q) => (q.localId === item.localId ? { ...q, status: 'duplicate', errorMessage: err.message } : q)),
        );
      } else {
        const msg = err instanceof Error ? err.message : 'Upload failed';
        setQueue((prev) =>
          prev.map((q) => (q.localId === item.localId ? { ...q, status: 'failed', errorMessage: msg } : q)),
        );
      }
    } finally {
      controllersRef.current.delete(item.localId);
    }
  }

  async function startPendingUploads(itemsToRun: QueuedFileItem[]) {
    const concurrency = 4;
    let index = 0;
    async function worker() {
      while (index < itemsToRun.length) {
        const current = itemsToRun[index++];
        await runSingleUpload(current);
      }
    }
    await Promise.all(Array.from({ length: Math.min(concurrency, itemsToRun.length) }, () => worker()));
  }

  function handleDrop(e: DragEvent<HTMLDivElement>) {
    e.preventDefault();
    setIsDragging(false);
    if (e.dataTransfer.files.length > 0) {
      enqueueFiles(e.dataTransfer.files);
    }
  }

  function handleFileInputChange(e: ChangeEvent<HTMLInputElement>) {
    if (e.target.files && e.target.files.length > 0) {
      enqueueFiles(e.target.files);
      e.target.value = '';
    }
  }

  async function handleOpenSignedUrl(uploadId: string) {
    try {
      const signed = await fetchUploadSignedUrl(uploadId);
      window.open(signed.url, '_blank', 'noopener,noreferrer');
    } catch (err) {
      setGlobalError(err instanceof Error ? err.message : 'Unable to generate signed URL.');
    }
  }

  function cancelItem(localId: string) {
    controllersRef.current.get(localId)?.abort();
  }

  function retryItem(item: QueuedFileItem) {
    void runSingleUpload(item);
  }

  const project = projectQuery.data;
  const pages = pagesQuery.data ?? [];
  const uploads = uploadsQuery.data?.items ?? [];

  const allowIndividual = true;
  const allowCombined = true;

  return (
    <div className="max-w-6xl mx-auto space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div className="space-y-1">
          <Link to={`/projects/${projectId}`} className="inline-flex items-center gap-1.5 text-xs text-indigo-300 hover:text-indigo-200">
            <ArrowLeft className="h-3.5 w-3.5" />
            Back to Project Settings
          </Link>
          <h1 className="text-2xl font-semibold text-slate-100">
            Upload Workspace {project ? `— ${project.name}` : ''}
          </h1>
          <p className="text-xs text-slate-400">
            Upload one combined multi-piece photo, individual piece cutouts, or mix both. Originals stay immutable in MinIO storage.
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <button
            type="button"
            disabled={autoRebuildMutation.isPending || uploads.length === 0}
            onClick={() => autoRebuildMutation.mutate(false)}
            className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-emerald-600 hover:bg-emerald-500 disabled:opacity-50 text-xs font-semibold text-white transition cursor-pointer"
          >
            <Sparkles className="h-3.5 w-3.5" />
            {autoRebuildMutation.isPending ? 'Assembling Final Image...' : '1-Click Auto-Assemble Final Image'}
          </button>
          <button
            type="button"
            disabled={autoRebuildMutation.isPending || uploads.length === 0}
            onClick={() => autoRebuildMutation.mutate(true)}
            title="Re-run segmentation, OCR, matching, and seamless stitching from the original uploads"
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-amber-500/40 bg-amber-500/10 hover:bg-amber-500/20 disabled:opacity-50 text-xs font-medium text-amber-200 transition cursor-pointer"
          >
            <RefreshCw className="h-3.5 w-3.5" />
            Re-segment &amp; Rebuild
          </button>
          <Link
            to={`/projects/${projectId}/segmentation`}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg bg-sky-600 hover:bg-sky-500 text-xs font-medium text-white transition"
          >
            Segment & Review Fragments
          </Link>
        </div>
      </div>

      {globalError && (
        <div className="rounded-lg border border-rose-500/30 bg-rose-950/40 px-3 py-2 text-sm text-rose-200">
          {globalError}
        </div>
      )}

      {(autoRebuildMutation.isPending || liveProgress?.status === 'failed') && liveProgress && (
        <div className="rounded-xl border border-emerald-500/30 bg-slate-900/80 p-4 space-y-3" data-testid="live-assembly-panel">
          <div className="flex items-center justify-between gap-3">
            <div className="flex items-center gap-2">
              <Sparkles className={`h-4 w-4 ${liveProgress.status === 'failed' ? 'text-rose-400' : 'text-emerald-400 animate-pulse'}`} />
              <span className="text-sm font-semibold text-slate-100">
                {liveProgress.status === 'failed' ? 'Live Assembly Failed' : 'Live Assembly in Progress'}
              </span>
            </div>
            <span className="text-xs font-mono text-emerald-300">
              {liveProgress.status === 'failed' ? 'Error' : `${liveProgress.progressPercent}%`}
            </span>
          </div>

          <div className="h-2 w-full rounded-full bg-slate-800 overflow-hidden">
            <div
              className={`h-full transition-all duration-300 ${
                liveProgress.status === 'failed' ? 'bg-rose-500' : 'bg-gradient-to-r from-emerald-500 to-teal-400'
              }`}
              style={{ width: `${Math.max(4, Math.min(100, liveProgress.progressPercent || 4))}%` }}
            />
          </div>

          <p className="text-xs text-slate-300">{liveProgress.message}</p>

          <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 gap-2 pt-1">
            {ASSEMBLY_STAGES.map((st) => {
              const info = stageStates[st.key];
              const status = info?.status ?? (liveProgress.stage === st.key ? liveProgress.status : 'pending');
              return (
                <div
                  key={st.key}
                  className={`rounded-lg border px-2.5 py-2 text-[11px] flex items-start gap-2 ${
                    status === 'completed'
                      ? 'border-emerald-500/40 bg-emerald-950/20 text-emerald-200'
                      : status === 'running'
                        ? 'border-teal-400/50 bg-teal-950/30 text-teal-100'
                        : status === 'failed'
                          ? 'border-rose-500/40 bg-rose-950/20 text-rose-200'
                          : 'border-slate-800 bg-slate-950/60 text-slate-500'
                  }`}
                >
                  {status === 'completed' ? (
                    <CheckCircle2 className="h-3.5 w-3.5 shrink-0 mt-0.5 text-emerald-400" />
                  ) : status === 'running' ? (
                    <RefreshCw className="h-3.5 w-3.5 shrink-0 mt-0.5 text-teal-300 animate-spin" />
                  ) : status === 'failed' ? (
                    <AlertTriangle className="h-3.5 w-3.5 shrink-0 mt-0.5 text-rose-400" />
                  ) : (
                    <Activity className="h-3.5 w-3.5 shrink-0 mt-0.5 text-slate-600" />
                  )}
                  <div className="min-w-0">
                    <div className="font-medium truncate">{st.label}</div>
                    {info?.message && <div className="text-[10px] opacity-80 truncate">{info.message}</div>}
                  </div>
                </div>
              );
            })}
          </div>
        </div>
      )}

      <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
        <div className="flex flex-wrap items-center justify-between gap-4">
          <div className="flex items-center gap-2">
            <button
              type="button"
              disabled={!allowIndividual}
              onClick={() => setUploadType('Individual')}
              className={`px-3 py-1.5 rounded-lg text-xs font-medium border transition cursor-pointer disabled:opacity-40 ${
                uploadType === 'Individual'
                  ? 'bg-indigo-600 text-white border-indigo-500'
                  : 'bg-slate-950 text-slate-300 border-slate-700'
              }`}
            >
              Individual Fragments
            </button>
            <button
              type="button"
              disabled={!allowCombined}
              onClick={() => setUploadType('Combined')}
              className={`px-3 py-1.5 rounded-lg text-xs font-medium border transition cursor-pointer disabled:opacity-40 ${
                uploadType === 'Combined'
                  ? 'bg-indigo-600 text-white border-indigo-500'
                  : 'bg-slate-950 text-slate-300 border-slate-700'
              }`}
            >
              Combined Photograph
            </button>
          </div>

          <div className="flex items-center gap-2">
            <label htmlFor="assign-page" className="text-xs text-slate-300">
              Assign to page:
            </label>
            <select
              id="assign-page"
              value={assignedPageId}
              onChange={(e) => setAssignedPageId(e.target.value)}
              className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
            >
              <option value="">Unassigned</option>
              {pages.map((p) => (
                <option key={p.id} value={p.id}>
                  Page {p.pageNumber} ({p.pageSize ?? 'A4'})
                </option>
              ))}
            </select>
          </div>
        </div>

        <div
          onDragOver={(e) => {
            e.preventDefault();
            setIsDragging(true);
          }}
          onDragLeave={() => setIsDragging(false)}
          onDrop={handleDrop}
          onClick={() => fileInputRef.current?.click()}
          className={`rounded-xl border-2 border-dashed p-8 text-center transition cursor-pointer ${
            isDragging
              ? 'border-indigo-400 bg-indigo-500/10'
              : 'border-slate-700 bg-slate-950/50 hover:border-slate-500'
          }`}
        >
          <UploadCloud className="h-8 w-8 text-indigo-400 mx-auto mb-2" />
          <div className="text-sm font-medium text-slate-200">
            Drag &amp; drop fragment images here, or click to select files
          </div>
          <p className="text-xs text-slate-400 mt-1">
            Supports batch selection (100+ files) • JPEG, PNG, WebP, TIFF • Max 50 MB per file
          </p>
          <input
            ref={fileInputRef}
            type="file"
            multiple
            accept=".jpg,.jpeg,.png,.webp,.tif,.tiff"
            onChange={handleFileInputChange}
            className="hidden"
          />
        </div>

        {queue.length > 0 && (
          <div className="space-y-2 pt-2">
            <div className="flex items-center justify-between text-xs text-slate-300">
              <span>Upload Queue ({queue.length} items)</span>
              <button
                type="button"
                onClick={() => setQueue((prev) => prev.filter((q) => q.status === 'uploading' || q.status === 'queued'))}
                className="text-indigo-300 hover:text-indigo-200 cursor-pointer"
              >
                Clear finished
              </button>
            </div>
            <div className="max-h-72 overflow-y-auto space-y-2 pr-1">
              {queue.map((item) => (
                <div
                  key={item.localId}
                  className="rounded-lg border border-slate-800 bg-slate-950/70 px-3 py-2 flex items-center gap-3"
                >
                  <img src={item.previewUrl} alt={item.file.name} className="h-10 w-10 rounded object-cover bg-slate-900" />
                  <div className="flex-1 min-w-0">
                    <div className="flex items-center justify-between gap-2 text-xs">
                      <span className="truncate font-medium text-slate-200">{item.file.name}</span>
                      <span className="text-slate-400 shrink-0">
                        {item.status === 'uploading' && `${item.progress}%`}
                        {item.status === 'completed' && <span className="text-emerald-300 inline-flex items-center gap-1"><CheckCircle2 className="h-3.5 w-3.5" /> Uploaded</span>}
                        {item.status === 'duplicate' && <span className="text-amber-300 inline-flex items-center gap-1"><FileWarning className="h-3.5 w-3.5" /> Duplicate</span>}
                        {(item.status === 'failed' || item.status === 'cancelled') && (
                          <span className="text-rose-300">{item.errorMessage || item.status}</span>
                        )}
                      </span>
                    </div>
                    <div className="h-1.5 w-full rounded bg-slate-800 mt-1.5 overflow-hidden">
                      <div
                        className={`h-full transition-all ${
                          item.status === 'completed'
                            ? 'bg-emerald-500'
                            : item.status === 'failed' || item.status === 'cancelled'
                              ? 'bg-rose-500'
                              : item.status === 'duplicate'
                                ? 'bg-amber-500'
                                : 'bg-indigo-500'
                        }`}
                        style={{ width: `${item.progress}%` }}
                      />
                    </div>
                  </div>

                  {item.status === 'uploading' && (
                    <button
                      type="button"
                      onClick={() => cancelItem(item.localId)}
                      title="Cancel upload"
                      className="p-1.5 rounded border border-slate-700 hover:bg-slate-800 text-slate-300 cursor-pointer"
                    >
                      <X className="h-3.5 w-3.5" />
                    </button>
                  )}
                  {(item.status === 'failed' || item.status === 'cancelled') && (
                    <button
                      type="button"
                      onClick={() => retryItem(item)}
                      title="Retry upload"
                      className="p-1.5 rounded border border-indigo-500/40 hover:bg-indigo-500/20 text-indigo-300 cursor-pointer"
                    >
                      <RotateCcw className="h-3.5 w-3.5" />
                    </button>
                  )}
                </div>
              ))}
            </div>
          </div>
        )}
      </div>

      <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 className="text-sm font-semibold text-slate-100">
            Uploaded Files ({uploadsQuery.data?.totalCount ?? 0})
          </h2>

          <div className="flex items-center gap-2">
            <button
              type="button"
              disabled={analyzeProjectMutation.isPending || uploads.length === 0}
              onClick={() => analyzeProjectMutation.mutate()}
              className="inline-flex items-center gap-1.5 rounded-lg border border-indigo-500/40 bg-indigo-500/15 px-3 py-1.5 text-xs font-medium text-indigo-200 hover:bg-indigo-500/25 disabled:opacity-50 cursor-pointer"
            >
              <Activity className="h-3.5 w-3.5" />
              {analyzeProjectMutation.isPending ? 'Analyzing...' : 'Analyze Quality'}
            </button>

            <select
              aria-label="Filter uploads by page"
              value={filterPageId}
              onChange={(e) => {
                setFilterPageId(e.target.value);
                setPage(1);
              }}
              className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
            >
              <option value="">All pages</option>
              {pages.map((p) => (
                <option key={p.id} value={p.id}>
                  Page {p.pageNumber}
                </option>
              ))}
            </select>
          </div>
        </div>

        {uploadsQuery.isLoading ? (
          <div className="text-sm text-slate-400">Loading uploaded files...</div>
        ) : uploads.length === 0 ? (
          <div className="text-sm text-slate-400 py-6 text-center">
            No files uploaded to this project yet.
          </div>
        ) : (
          <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 gap-4">
            {uploads.map((u) => (
              <div key={u.id} className="rounded-xl border border-slate-800 bg-slate-950/60 p-3 space-y-2.5">
                <UploadThumbnail upload={u} />

                <div className="flex items-start justify-between gap-2">
                  <div className="min-w-0">
                    <div className="text-xs font-medium text-slate-100 truncate" title={u.originalFilename}>
                      {u.originalFilename}
                    </div>
                    <div className="text-[11px] text-slate-400 mt-0.5">
                      {u.width}×{u.height} px • {(u.fileSize / 1024).toFixed(1)} KB • v{u.versionNumber}
                    </div>
                  </div>
                  <span className="text-[10px] px-2 py-0.5 rounded-full bg-slate-800 text-slate-300 border border-slate-700 shrink-0">
                    {u.uploadType}
                  </span>
                </div>

                <div className="flex items-center justify-between gap-2 text-[10px]">
                  <span
                    className={`inline-flex items-center gap-1 px-2 py-0.5 rounded-full border ${qualityBadgeStyle(u.qualityStatus)}`}
                  >
                    {u.qualityStatus ? (
                      <>
                        {u.qualityStatus === 'Good' ? (
                          <CheckCircle2 className="h-3 w-3" />
                        ) : (
                          <AlertTriangle className="h-3 w-3" />
                        )}
                        Quality: {u.qualityStatus} ({u.qualityScore?.toFixed(0) ?? '—'})
                      </>
                    ) : (
                      'Quality: Pending'
                    )}
                  </span>

                  <button
                    type="button"
                    onClick={() => void handleInspectQuality(u)}
                    className="text-indigo-300 hover:text-indigo-200 underline cursor-pointer"
                  >
                    {expandedReportUploadId === u.id
                      ? 'Hide Diagnostics'
                      : u.hasPreprocessingResult
                        ? `Diagnostics${u.warningCount ? ` (${u.warningCount})` : ''}`
                        : 'Run Check'}
                  </button>
                </div>

                {expandedReportUploadId === u.id && (
                  <div className="rounded-lg border border-slate-800 bg-slate-900/90 p-2.5 text-[11px] space-y-2">
                    {loadingReportId === u.id ? (
                      <div className="text-slate-400">Analyzing working copy & quality metrics...</div>
                    ) : qualityReports[u.id] ? (
                      <>
                        <div className="grid grid-cols-2 gap-1.5 text-slate-300">
                          <div>Sharpness: {qualityReports[u.id].metrics.blurLaplacianVariance.toFixed(1)}</div>
                          <div>Brightness: {qualityReports[u.id].metrics.meanBrightness.toFixed(0)}</div>
                          <div>Contrast: {qualityReports[u.id].metrics.contrastRms.toFixed(1)}</div>
                          <div>Skew: {qualityReports[u.id].metrics.perspectiveSkewDeg.toFixed(1)}°</div>
                        </div>
                        <div className="text-[10px] text-slate-400 flex items-center gap-1">
                          <ShieldCheck className="h-3 w-3 text-emerald-400 shrink-0" />
                          <span>
                            v{qualityReports[u.id].algorithmVersion} • Working{' '}
                            {qualityReports[u.id].coordinateTransform.workingWidth}×
                            {qualityReports[u.id].coordinateTransform.workingHeight} (original preserved)
                          </span>
                        </div>
                        {qualityReports[u.id].warnings.length > 0 && (
                          <div className="space-y-1 pt-1 border-t border-slate-800">
                            {qualityReports[u.id].warnings.map((w, idx) => (
                              <div key={`${w.code}-${idx}`} className="text-amber-200/90">
                                <span className="font-semibold">{w.code}:</span> {w.message}{' '}
                                <span className="text-slate-400">{w.retakeSuggestion}</span>
                              </div>
                            ))}
                          </div>
                        )}
                      </>
                    ) : (
                      <div className="text-slate-400">No quality report loaded.</div>
                    )}
                  </div>
                )}

                <div className="text-[10px] font-mono text-slate-500 truncate" title={u.sha256Hash}>
                  SHA-256: {u.sha256Hash.slice(0, 16)}…
                </div>

                <div className="flex items-center gap-2 pt-1">
                  <select
                    aria-label={`Page for ${u.originalFilename}`}
                    value={u.pageId ?? ''}
                    onChange={(e) =>
                      updatePageMutation.mutate({ uploadId: u.id, pageId: e.target.value || null })
                    }
                    className="flex-1 rounded border border-slate-700 bg-slate-900 px-2 py-1 text-[11px] text-slate-200"
                  >
                    <option value="">Unassigned</option>
                    {pages.map((p) => (
                      <option key={p.id} value={p.id}>
                        Page {p.pageNumber}
                      </option>
                    ))}
                  </select>

                  <button
                    type="button"
                    onClick={() => void handleOpenSignedUrl(u.id)}
                    title="Open short-lived signed original"
                    className="p-1.5 rounded border border-slate-700 hover:bg-slate-800 text-slate-300 cursor-pointer"
                  >
                    <ExternalLink className="h-3.5 w-3.5" />
                  </button>
                  <button
                    type="button"
                    onClick={() => {
                      setReplaceTargetId(u.id);
                      replaceInputRef.current?.click();
                    }}
                    title="Replace with new version"
                    className="p-1.5 rounded border border-slate-700 hover:bg-slate-800 text-slate-300 cursor-pointer"
                  >
                    <RefreshCw className="h-3.5 w-3.5" />
                  </button>
                  <button
                    type="button"
                    onClick={() => deleteMutation.mutate(u.id)}
                    title="Delete upload"
                    className="p-1.5 rounded border border-rose-500/30 hover:bg-rose-950/40 text-rose-300 cursor-pointer"
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
              </div>
            ))}
          </div>
        )}

        <input
          ref={replaceInputRef}
          type="file"
          accept=".jpg,.jpeg,.png,.webp,.tif,.tiff"
          onChange={(e) => {
            const file = e.target.files?.[0];
            if (file && replaceTargetId) {
              replaceMutation.mutate({ uploadId: replaceTargetId, file });
            }
            e.target.value = '';
          }}
          className="hidden"
        />
      </div>
    </div>
  );
}
