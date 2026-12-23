import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  AlertTriangle,
  ArrowLeft,
  CheckCircle2,
  Eye,
  FileSearch,
  Layers,
  ShieldCheck,
  Sparkles,
} from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import { fetchAuthorizedImageBlobUrl } from '../../services/fragmentsApi';
import { fetchProjectById, fetchProjectPages } from '../../services/projectsApi';
import {
  fetchPageReconstructions,
  fetchReconstructionVersion,
} from '../../services/reconstructionApi';
import {
  analyzePageContentIntelligence,
  applyOptInRestorationDerivative,
  fetchOcrLanguageEvaluation,
} from '../../services/restorationContentApi';
import type { ContentIntelligenceDto, RestoredVersionResponse } from '../../types/restorationContent';

export function RestorationIntelligencePage() {
  const { projectId = '' } = useParams();
  const queryClient = useQueryClient();

  const [selectedPageId, setSelectedPageId] = useState<string>('');
  const [selectedVersionId, setSelectedVersionId] = useState<string>('');
  const [contentData, setContentData] = useState<ContentIntelligenceDto | null>(null);
  const [restoredResult, setRestoredResult] = useState<RestoredVersionResponse | null>(null);

  // Explicit opt-in restoration toggles (explicitUserConsent STRICTLY unchecked by default!)
  const [explicitUserConsent, setExplicitUserConsent] = useState<boolean>(false);
  const [normalizeStains, setNormalizeStains] = useState<boolean>(true);
  const [smoothFoldCreases, setSmoothFoldCreases] = useState<boolean>(true);
  const [recoverFadedText, setRecoverFadedText] = useState<boolean>(true);
  const [restoreMissingGaps, setRestoreMissingGaps] = useState<boolean>(true);
  const [selectedRegionIds, setSelectedRegionIds] = useState<string[]>([]);

  const [activePreview, setActivePreview] = useState<'original' | 'restored' | 'mask'>('restored');
  const [origBlobUrl, setOrigBlobUrl] = useState<string | null>(null);
  const [restoredBlobUrl, setRestoredBlobUrl] = useState<string | null>(null);
  const [maskBlobUrl, setMaskBlobUrl] = useState<string | null>(null);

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

  const ocrEvalQuery = useQuery({
    queryKey: ['ocr-language-evaluation'],
    queryFn: () => fetchOcrLanguageEvaluation(),
  });

  useEffect(() => {
    if (pagesQuery.data && pagesQuery.data.length > 0 && !selectedPageId) {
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

  const activeRestoration = restoredResult?.restoration ?? detailQuery.data?.restoration ?? null;
  const activeVersionForImages =
    restoredResult?.restoredVersion.versionId ?? detailQuery.data?.versionId ?? null;
  const sourceVersionForOriginal =
    restoredResult?.sourceVersionId ?? activeRestoration?.sourceVersionId ?? detailQuery.data?.versionId ?? null;

  useEffect(() => {
    let active = true;
    const createdUrls: string[] = [];

    if (sourceVersionForOriginal && (detailQuery.data?.render || restoredResult)) {
      fetchAuthorizedImageBlobUrl(`/api/v1/reconstructions/${sourceVersionForOriginal}/original-image`)
        .then((u) => {
          createdUrls.push(u);
          if (active) setOrigBlobUrl(u);
        })
        .catch(() => active && setOrigBlobUrl(null));
    } else {
      setOrigBlobUrl(null);
    }

    if (activeVersionForImages && activeRestoration) {
      fetchAuthorizedImageBlobUrl(`/api/v1/reconstructions/${activeVersionForImages}/restoration-image`)
        .then((u) => {
          createdUrls.push(u);
          if (active) setRestoredBlobUrl(u);
        })
        .catch(() => active && setRestoredBlobUrl(null));

      fetchAuthorizedImageBlobUrl(`/api/v1/reconstructions/${activeVersionForImages}/restoration-mask`)
        .then((u) => {
          createdUrls.push(u);
          if (active) setMaskBlobUrl(u);
        })
        .catch(() => active && setMaskBlobUrl(null));
    } else {
      setRestoredBlobUrl(null);
      setMaskBlobUrl(null);
    }

    return () => {
      active = false;
      if (typeof URL.revokeObjectURL === 'function') {
        createdUrls.forEach((u) => URL.revokeObjectURL(u));
      }
    };
  }, [sourceVersionForOriginal, activeVersionForImages, activeRestoration, detailQuery.data?.render, restoredResult]);

  const analyzeMutation = useMutation({
    mutationFn: () => analyzePageContentIntelligence(projectId, selectedPageId, true),
    onSuccess: (res) => {
      setError(null);
      setContentData(res);
      setSelectedRegionIds([]);
      setFeedback('Content & damaged-region intelligence analysis updated.');
    },
    onError: (err) => {
      setFeedback(null);
      setError(err instanceof ApiClientError ? err.message : 'Unable to run content intelligence.');
    },
  });

  const restoreMutation = useMutation({
    mutationFn: () => {
      if (!explicitUserConsent) {
        throw new Error('Explicit user consent checkbox must be checked before creating a restored derivative.');
      }
      return applyOptInRestorationDerivative(selectedVersionId, {
        enableRestoration: true,
        explicitUserConsent: true,
        restoreMissingGaps,
        normalizeStains,
        smoothFoldCreases,
        recoverFadedText,
        targetRegionIds: selectedRegionIds.length > 0 ? selectedRegionIds : null,
      });
    },
    onSuccess: (res) => {
      setError(null);
      setRestoredResult(res);
      setActivePreview('restored');
      setFeedback(
        `Created separately labeled "${res.restoration.outputLabel}" (${res.restoration.generatedRegions.length} annotated regions, original unmodified).`,
      );
      void queryClient.invalidateQueries({ queryKey: ['page-reconstructions', selectedPageId] });
      void queryClient.invalidateQueries({ queryKey: ['reconstruction-version', res.restoredVersion.versionId] });
    },
    onError: (err) => {
      setFeedback(null);
      setError(err instanceof Error ? err.message : 'Opt-in restoration failed.');
    },
  });

  const toggleRegion = (regionId: string) => {
    setSelectedRegionIds((prev) =>
      prev.includes(regionId) ? prev.filter((id) => id !== regionId) : [...prev, regionId],
    );
  };

  return (
    <div className="max-w-6xl mx-auto space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div className="space-y-1">
          <Link
            to={`/projects/${projectId}`}
            className="inline-flex items-center gap-1.5 text-xs text-indigo-300 hover:text-indigo-200"
          >
            <ArrowLeft className="h-3.5 w-3.5" />
            Back to {projectQuery.data?.name ?? 'Project'}
          </Link>
          <h1 className="text-2xl font-semibold text-slate-100 flex items-center gap-2">
            <Sparkles className="h-6 w-6 text-amber-300" />
            Content Understanding &amp; Opt-In Restoration Review
          </h1>
          <p className="text-xs text-slate-400">
            Advisory document-type suggestions, table/diagram continuity, degraded-region review, multilingual OCR support, and consent-gated restoration derivatives.
          </p>
        </div>

        <div className="flex items-center gap-3">
          {pagesQuery.data && pagesQuery.data.length > 0 && (
            <select
              aria-label="Select page"
              value={selectedPageId}
              onChange={(e) => {
                setSelectedPageId(e.target.value);
                setSelectedVersionId('');
                setContentData(null);
                setRestoredResult(null);
              }}
              className="rounded-lg border border-slate-700 bg-slate-900 px-3 py-1.5 text-xs text-slate-100"
            >
              {pagesQuery.data.map((pg) => (
                <option key={pg.id} value={pg.id}>
                  Page {pg.pageNumber}
                </option>
              ))}
            </select>
          )}
          <button
            type="button"
            disabled={!selectedPageId || analyzeMutation.isPending}
            onClick={() => analyzeMutation.mutate()}
            className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-50 text-xs font-medium text-white cursor-pointer"
          >
            <FileSearch className="h-3.5 w-3.5" />
            {analyzeMutation.isPending ? 'Analyzing…' : 'Analyze Content & Regions'}
          </button>
        </div>
      </div>

      {feedback && (
        <div className="rounded-lg border border-emerald-500/40 bg-emerald-950/30 px-4 py-2.5 text-xs text-emerald-200 flex items-center gap-2">
          <CheckCircle2 className="h-4 w-4 shrink-0" />
          <span>{feedback}</span>
        </div>
      )}
      {error && (
        <div className="rounded-lg border border-rose-500/40 bg-rose-950/30 px-4 py-2.5 text-xs text-rose-200 flex items-center gap-2">
          <AlertTriangle className="h-4 w-4 shrink-0" />
          <span>{error}</span>
        </div>
      )}

      {/* Section 1: Advisory Document Type + Table/Diagram Continuity + Degraded Regions */}
      {contentData && (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-4">
          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-2">
            <div className="flex items-center justify-between">
              <h2 className="text-sm font-semibold text-slate-100">Document-Type Suggestion</h2>
              <span className="text-[11px] rounded-full border border-sky-500/40 bg-sky-500/10 px-2 py-0.5 text-sky-200">
                Advisory Only
              </span>
            </div>
            <p className="text-lg font-medium text-indigo-300">
              {contentData.documentTypeSuggestion.suggestedType}
            </p>
            <p className="text-xs text-slate-400">
              Confidence: {(contentData.documentTypeSuggestion.confidence * 100).toFixed(0)}% · Hard dependency:{' '}
              {contentData.documentTypeSuggestion.hardDependency ? 'Yes' : 'No'}
            </p>
            <ul className="text-[11px] text-slate-400 list-disc pl-4 space-y-0.5">
              {contentData.documentTypeSuggestion.clues.map((c) => (
                <li key={c}>{c}</li>
              ))}
            </ul>
          </div>

          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-2">
            <h2 className="text-sm font-semibold text-slate-100 flex items-center gap-1.5">
              <Layers className="h-4 w-4 text-emerald-300" />
              Table &amp; Diagram Continuity
            </h2>
            <div className="text-xs text-slate-300 space-y-1">
              <div>
                Table grid:{' '}
                <span className="font-medium">
                  {contentData.tableStructure.hasTableStructure
                    ? `Detected (${contentData.tableStructure.estimatedRows}x${contentData.tableStructure.estimatedCols}, regularity ${(contentData.tableStructure.gridRegularityScore * 100).toFixed(0)}%)`
                    : 'Not dominant'}
                </span>
              </div>
              <div>
                Lines: {contentData.tableStructure.horizontalLines}H / {contentData.tableStructure.verticalLines}V
              </div>
              <div>
                Diagram strokes:{' '}
                <span className="font-medium">
                  {contentData.diagramContinuity.hasDiagramStructure
                    ? `Active (${contentData.diagramContinuity.borderExitStrokes} border-exit strokes, readiness ${(contentData.diagramContinuity.continuityReadinessScore * 100).toFixed(0)}%)`
                    : 'Low density'}
                </span>
              </div>
            </div>
          </div>

          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-2">
            <h2 className="text-sm font-semibold text-slate-100">Degraded / Uncertain Regions</h2>
            {contentData.degradedRegions.length === 0 ? (
              <p className="text-xs text-slate-400">No localized stains, fold creases, or degraded spots flagged.</p>
            ) : (
              <div className="max-h-40 overflow-y-auto space-y-1.5">
                {contentData.degradedRegions.map((reg) => (
                  <label
                    key={reg.regionId}
                    className="flex items-start gap-2 rounded-lg border border-slate-800 bg-slate-950/60 px-2.5 py-1.5 text-xs text-slate-300 cursor-pointer"
                  >
                    <input
                      type="checkbox"
                      checked={selectedRegionIds.includes(reg.regionId)}
                      onChange={() => toggleRegion(reg.regionId)}
                      className="mt-0.5"
                    />
                    <div>
                      <div className="font-medium text-amber-300">
                        {reg.kind} ({reg.x},{reg.y} {reg.width}x{reg.height})
                      </div>
                      <div className="text-[11px] text-slate-400">{reg.summary}</div>
                    </div>
                  </label>
                ))}
              </div>
            )}
          </div>
        </div>
      )}

      {/* Section 2: Opt-In Restoration Derivative & Mask Annotation Studio */}
      <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div>
            <h2 className="text-base font-semibold text-slate-100 flex items-center gap-2">
              <ShieldCheck className="h-4 w-4 text-amber-300" />
              Opt-In Restorative Derivative (Original Preserved Unmodified)
            </h2>
            <p className="text-xs text-slate-400">
              Authoritative original reconstruction pixels and SHA-256 checksums remain permanently untouched.
            </p>
          </div>
          {versionsQuery.data && versionsQuery.data.length > 0 && (
            <select
              aria-label="Reconstruction version"
              value={selectedVersionId}
              onChange={(e) => {
                setSelectedVersionId(e.target.value);
                setRestoredResult(null);
              }}
              className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
            >
              {versionsQuery.data.map((v) => (
                <option key={v.versionId} value={v.versionId}>
                  Version v{v.versionNumber} ({v.placedCount} placed)
                </option>
              ))}
            </select>
          )}
        </div>

        <div className="grid grid-cols-2 sm:grid-cols-4 gap-3 text-xs text-slate-300">
          <label className="flex items-center gap-2">
            <input type="checkbox" checked={normalizeStains} onChange={(e) => setNormalizeStains(e.target.checked)} />
            Normalize stains
          </label>
          <label className="flex items-center gap-2">
            <input type="checkbox" checked={smoothFoldCreases} onChange={(e) => setSmoothFoldCreases(e.target.checked)} />
            Smooth fold creases
          </label>
          <label className="flex items-center gap-2">
            <input type="checkbox" checked={recoverFadedText} onChange={(e) => setRecoverFadedText(e.target.checked)} />
            Recover faded contrast
          </label>
          <label className="flex items-center gap-2">
            <input type="checkbox" checked={restoreMissingGaps} onChange={(e) => setRestoreMissingGaps(e.target.checked)} />
            Synthesize missing gaps
          </label>
        </div>

        <label className="flex items-start gap-2.5 rounded-lg border border-amber-500/40 bg-amber-950/20 p-3 text-xs text-amber-200 cursor-pointer">
          <input
            type="checkbox"
            checked={explicitUserConsent}
            onChange={(e) => setExplicitUserConsent(e.target.checked)}
            className="mt-0.5"
          />
          <span>
            I explicitly consent to generating a separately labeled restored derivative with generated-region masks while keeping the authoritative original unmodified.
          </span>
        </label>

        <button
          type="button"
          disabled={!selectedVersionId || !explicitUserConsent || restoreMutation.isPending}
          onClick={() => restoreMutation.mutate()}
          className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-amber-600 hover:bg-amber-500 disabled:opacity-40 text-xs font-medium text-white cursor-pointer"
        >
          <Sparkles className="h-3.5 w-3.5" />
          {restoreMutation.isPending ? 'Generating Restored Derivative…' : 'Create Opt-In Restored Derivative'}
        </button>

        {activeRestoration && (
          <div className="space-y-4 border-t border-slate-800 pt-4">
            <div className="flex flex-wrap items-center justify-between gap-2 text-xs">
              <div className="flex items-center gap-2">
                <span className="rounded-full border border-amber-500/40 bg-amber-500/15 px-2.5 py-0.5 text-amber-200 font-medium">
                  {activeRestoration.outputLabel}
                </span>
                <span className="text-slate-400">
                  Original preserved: {activeRestoration.preservedOriginalUnmodified ? 'Yes' : 'No'} ·{' '}
                  {activeRestoration.generatedPixelCount} modified/generated px ({(activeRestoration.generatedAreaRatio * 100).toFixed(2)}%)
                </span>
              </div>

              <div className="flex items-center gap-1.5">
                {(['original', 'restored', 'mask'] as const).map((tab) => (
                  <button
                    key={tab}
                    type="button"
                    onClick={() => setActivePreview(tab)}
                    className={`px-3 py-1 rounded-md border text-xs cursor-pointer ${
                      activePreview === tab
                        ? 'border-indigo-400 bg-indigo-600/30 text-indigo-100'
                        : 'border-slate-700 bg-slate-950 text-slate-400'
                    }`}
                  >
                    <Eye className="inline h-3 w-3 mr-1" />
                    {tab === 'original' ? 'Authoritative Original' : tab === 'restored' ? 'Restored Derivative' : 'Generated-Region Mask'}
                  </button>
                ))}
              </div>
            </div>

            <div className="rounded-lg border border-slate-800 bg-slate-950 p-3 flex justify-center min-h-[200px] items-center">
              {activePreview === 'original' && origBlobUrl && (
                <img src={origBlobUrl} alt="Authoritative original reconstruction" className="max-h-96 object-contain" />
              )}
              {activePreview === 'restored' && restoredBlobUrl && (
                <img src={restoredBlobUrl} alt="Restored derivative" className="max-h-96 object-contain" />
              )}
              {activePreview === 'mask' && maskBlobUrl && (
                <img src={maskBlobUrl} alt="Generated-region pixel mask" className="max-h-96 object-contain" />
              )}
            </div>

            {activeRestoration.generatedRegions.length > 0 && (
              <div className="overflow-x-auto">
                <table className="w-full text-left text-xs text-slate-300">
                  <thead>
                    <tr className="border-b border-slate-800 text-slate-400">
                      <th className="py-1.5 pr-3">Region</th>
                      <th className="py-1.5 pr-3">Kind</th>
                      <th className="py-1.5 pr-3">Bounds (x,y,w,h)</th>
                      <th className="py-1.5 pr-3">Pixels</th>
                      <th className="py-1.5">Annotation</th>
                    </tr>
                  </thead>
                  <tbody>
                    {activeRestoration.generatedRegions.map((r) => (
                      <tr key={r.regionId} className="border-b border-slate-800/60">
                        <td className="py-1.5 pr-3 font-mono">{r.regionId}</td>
                        <td className="py-1.5 pr-3">{r.kind}</td>
                        <td className="py-1.5 pr-3 font-mono">
                          {r.x},{r.y},{r.width},{r.height}
                        </td>
                        <td className="py-1.5 pr-3">{r.pixelCount}</td>
                        <td className="py-1.5 text-amber-300">{r.annotationLabel}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        )}
      </div>

      {/* Section 3: Multilingual & Handwriting OCR Language Evaluation */}
      <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-3">
        <div className="flex items-center justify-between">
          <h2 className="text-base font-semibold text-slate-100">
            Multilingual OCR &amp; Handwriting Model Evaluation
          </h2>
          {ocrEvalQuery.data && (
            <span className="text-xs text-slate-400 font-mono">
              Backend: {ocrEvalQuery.data.activeBackend}
            </span>
          )}
        </div>
        {ocrEvalQuery.data && (
          <div className="overflow-x-auto">
            <table className="w-full text-left text-xs text-slate-300">
              <thead>
                <tr className="border-b border-slate-800 text-slate-400">
                  <th className="py-1.5 pr-3">Script</th>
                  <th className="py-1.5 pr-3">Status</th>
                  <th className="py-1.5 pr-3">Detection</th>
                  <th className="py-1.5 pr-3">Char Accuracy</th>
                  <th className="py-1.5 pr-3">Mean Conf</th>
                  <th className="py-1.5">Notes</th>
                </tr>
              </thead>
              <tbody>
                {ocrEvalQuery.data.evaluatedScripts.map((row) => (
                  <tr key={row.scriptId} className="border-b border-slate-800/60">
                    <td className="py-1.5 pr-3 font-medium text-slate-100">{row.label}</td>
                    <td className="py-1.5 pr-3 font-mono text-[11px]">{row.modelSupportStatus}</td>
                    <td className="py-1.5 pr-3">{(row.detectionRate * 100).toFixed(0)}%</td>
                    <td className="py-1.5 pr-3">{(row.charAccuracy * 100).toFixed(0)}%</td>
                    <td className="py-1.5 pr-3">{(row.meanConfidence * 100).toFixed(0)}%</td>
                    <td className="py-1.5 text-slate-400">{row.notes}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </div>
  );
}
