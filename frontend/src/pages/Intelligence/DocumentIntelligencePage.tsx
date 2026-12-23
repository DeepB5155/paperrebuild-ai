import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState, type FormEvent } from 'react';
import { Link, useParams } from 'react-router-dom';
import {
  ArrowLeft,
  CheckCircle2,
  Edit3,
  FileSearch,
  FileText,
  HelpCircle,
  Search,
  ShieldCheck,
  Sparkles,
  Table2,
} from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import {
  askProjectQuestion,
  correctTextRegion,
  extractPageIntelligence,
  fetchPageIntelligence,
  generateSearchablePdf,
  searchProjectIntelligence,
} from '../../services/documentIntelligenceApi';
import { downloadAuthorizedExportFile } from '../../services/enhancementExportApi';
import { fetchProjectById, fetchProjectPages } from '../../services/projectsApi';
import type {
  DocumentQaResponse,
  PageOcrTextRegionDto,
  ProjectSearchResponse,
  SearchablePdfResponse,
} from '../../types/documentIntelligence';

export function DocumentIntelligencePage() {
  const { projectId = '' } = useParams();
  const queryClient = useQueryClient();

  const [selectedPageId, setSelectedPageId] = useState('');
  const [searchQuery, setSearchQuery] = useState('');
  const [searchResult, setSearchResult] = useState<ProjectSearchResponse | null>(null);
  const [question, setQuestion] = useState('');
  const [qaResult, setQaResult] = useState<DocumentQaResponse | null>(null);
  const [pdfResult, setPdfResult] = useState<SearchablePdfResponse | null>(null);
  const [editingRegionId, setEditingRegionId] = useState<string | null>(null);
  const [editValue, setEditValue] = useState('');
  const [editNote, setEditNote] = useState('');
  const [highlightedRegionId, setHighlightedRegionId] = useState<string | null>(null);
  const [statusMessage, setStatusMessage] = useState<string | null>(null);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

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

  const intelligenceQuery = useQuery({
    queryKey: ['page-intelligence', projectId, selectedPageId],
    queryFn: () => fetchPageIntelligence(projectId, selectedPageId),
    enabled: Boolean(projectId && selectedPageId),
    retry: false,
  });

  const extractMutation = useMutation({
    mutationFn: () => extractPageIntelligence(projectId, selectedPageId, false),
    onSuccess: (data) => {
      setErrorMessage(null);
      setStatusMessage(
        `Indexed ${data.textRegions.length} text region(s) and ${data.extractedTables.length} table(s) on Page ${data.pageNumber}. Original pixels remain preserved.`,
      );
      queryClient.setQueryData(['page-intelligence', projectId, selectedPageId], data);
    },
    onError: (err) => {
      setStatusMessage(null);
      setErrorMessage(err instanceof ApiClientError ? err.message : 'Unable to extract page intelligence.');
    },
  });

  const correctMutation = useMutation({
    mutationFn: ({ regionRecordId, correctedText, note }: { regionRecordId: string; correctedText: string; note?: string }) =>
      correctTextRegion(projectId, regionRecordId, correctedText, note),
    onSuccess: (updated) => {
      setErrorMessage(null);
      setEditingRegionId(null);
      setStatusMessage(
        `Saved user correction for region ${updated.regionId} without mutating raw OCR or original image pixels.`,
      );
      void queryClient.invalidateQueries({ queryKey: ['page-intelligence', projectId, selectedPageId] });
    },
    onError: (err) => {
      setErrorMessage(err instanceof ApiClientError ? err.message : 'Unable to save OCR correction.');
    },
  });

  const searchMutation = useMutation({
    mutationFn: (q: string) => searchProjectIntelligence(projectId, q),
    onSuccess: (res) => {
      setErrorMessage(null);
      setSearchResult(res);
    },
    onError: (err) => {
      setErrorMessage(err instanceof ApiClientError ? err.message : 'Project search failed.');
    },
  });

  const qaMutation = useMutation({
    mutationFn: (q: string) => askProjectQuestion(projectId, q),
    onSuccess: (res) => {
      setErrorMessage(null);
      setQaResult(res);
    },
    onError: (err) => {
      setErrorMessage(err instanceof ApiClientError ? err.message : 'Grounded Q&A request failed.');
    },
  });

  const pdfMutation = useMutation({
    mutationFn: () => generateSearchablePdf(projectId, 150),
    onSuccess: (res) => {
      setErrorMessage(null);
      setPdfResult(res);
      setStatusMessage(
        `Searchable PDF ready (${res.pageCount} page(s), ${res.indexedRegionCount} embedded text regions, original raster image layer preserved).`,
      );
    },
    onError: (err) => {
      setErrorMessage(err instanceof ApiClientError ? err.message : 'Unable to generate searchable PDF.');
    },
  });

  function beginEditRegion(reg: PageOcrTextRegionDto) {
    setEditingRegionId(reg.id);
    setEditValue(reg.displayText);
    setEditNote(reg.correctionNote ?? '');
  }

  function handleSearchSubmit(e: FormEvent) {
    e.preventDefault();
    const clean = searchQuery.trim();
    if (!clean) return;
    searchMutation.mutate(clean);
  }

  function handleQaSubmit(e: FormEvent) {
    e.preventDefault();
    const clean = question.trim();
    if (!clean) return;
    qaMutation.mutate(clean);
  }

  async function handleDownloadPdf() {
    if (!pdfResult) return;
    try {
      await downloadAuthorizedExportFile(pdfResult.exportId, pdfResult.fileName);
    } catch (err) {
      setErrorMessage(err instanceof Error ? err.message : 'Failed to download searchable PDF.');
    }
  }

  const pages = pagesQuery.data ?? [];
  const intel = intelligenceQuery.data;

  return (
    <div className="max-w-6xl mx-auto space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div className="space-y-1">
          <Link
            to={`/projects/${projectId}`}
            className="inline-flex items-center gap-1.5 text-xs text-indigo-300 hover:text-indigo-200"
          >
            <ArrowLeft className="h-3.5 w-3.5" />
            Back to Project
          </Link>
          <div className="flex items-center gap-2.5">
            <FileSearch className="h-6 w-6 text-sky-400" />
            <h1 className="text-2xl font-semibold text-slate-100">
              Document Intelligence, Search &amp; Searchable PDF
            </h1>
          </div>
          <p className="text-xs text-slate-400">
            {projectQuery.data?.name ?? 'Project'} — Coordinate-linked OCR layers, structured tables, non-destructive user corrections, grounded citations, and searchable PDFs.
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          <select
            aria-label="Select page"
            value={selectedPageId}
            onChange={(e) => setSelectedPageId(e.target.value)}
            className="rounded-lg border border-slate-700 bg-slate-900 px-3 py-2 text-xs text-slate-100"
          >
            {pages.map((pg) => (
              <option key={pg.id} value={pg.id}>
                Page {pg.pageNumber} ({pg.status})
              </option>
            ))}
          </select>

          <button
            type="button"
            disabled={!selectedPageId || extractMutation.isPending}
            onClick={() => extractMutation.mutate()}
            className="inline-flex items-center gap-1.5 rounded-lg bg-sky-600 hover:bg-sky-500 disabled:opacity-50 px-3.5 py-2 text-xs font-medium text-white transition cursor-pointer"
          >
            <Sparkles className="h-3.5 w-3.5" />
            {extractMutation.isPending ? 'Extracting...' : 'Extract Page Intelligence'}
          </button>

          <button
            type="button"
            disabled={pdfMutation.isPending || pages.length === 0}
            onClick={() => pdfMutation.mutate()}
            className="inline-flex items-center gap-1.5 rounded-lg bg-emerald-600 hover:bg-emerald-500 disabled:opacity-50 px-3.5 py-2 text-xs font-medium text-white transition cursor-pointer"
          >
            <FileText className="h-3.5 w-3.5" />
            {pdfMutation.isPending ? 'Building PDF...' : 'Generate Searchable PDF'}
          </button>
        </div>
      </div>

      {statusMessage && (
        <div className="rounded-xl border border-emerald-500/30 bg-emerald-950/30 px-4 py-3 text-xs text-emerald-200 flex items-center gap-2">
          <CheckCircle2 className="h-4 w-4 shrink-0 text-emerald-400" />
          <span>{statusMessage}</span>
        </div>
      )}

      {errorMessage && (
        <div className="rounded-xl border border-rose-500/30 bg-rose-950/30 px-4 py-3 text-xs text-rose-200">
          {errorMessage}
        </div>
      )}

      {pdfResult && (
        <div className="rounded-xl border border-emerald-500/40 bg-slate-900/70 p-4 flex flex-wrap items-center justify-between gap-4">
          <div className="space-y-1">
            <div className="flex items-center gap-2">
              <span className="text-sm font-medium text-slate-100">{pdfResult.fileName}</span>
              <span className="rounded-full bg-emerald-500/15 border border-emerald-500/30 px-2 py-0.5 text-[11px] text-emerald-300">
                Original Raster Layer Preserved
              </span>
            </div>
            <p className="text-xs text-slate-400">
              {pdfResult.pageCount} page(s) • {pdfResult.indexedRegionCount} searchable region(s) •{' '}
              {(pdfResult.fileSizeBytes / 1024).toFixed(1)} KB • SHA-256:{' '}
              <code className="text-slate-300">{pdfResult.sha256Hash?.slice(0, 16) ?? 'N/A'}...</code>
            </p>
          </div>
          <button
            type="button"
            onClick={() => void handleDownloadPdf()}
            className="inline-flex items-center gap-1.5 rounded-lg bg-emerald-600 hover:bg-emerald-500 px-3.5 py-2 text-xs font-medium text-white cursor-pointer"
          >
            Download Searchable PDF
          </button>
        </div>
      )}

      {/* Search + Grounded Q&A row */}
      <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
        <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
          <div className="flex items-center gap-2">
            <Search className="h-4 w-4 text-sky-400" />
            <h2 className="text-sm font-semibold text-slate-100">Project-Wide Full-Text Search</h2>
          </div>

          <form onSubmit={handleSearchSubmit} className="flex gap-2">
            <input
              type="text"
              value={searchQuery}
              onChange={(e) => setSearchQuery(e.target.value)}
              placeholder="Search indexed OCR or corrected text..."
              className="flex-1 rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-xs text-slate-100 placeholder:text-slate-500"
            />
            <button
              type="submit"
              disabled={searchMutation.isPending}
              className="rounded-lg bg-indigo-600 hover:bg-indigo-500 px-3.5 py-2 text-xs font-medium text-white cursor-pointer"
            >
              {searchMutation.isPending ? 'Searching...' : 'Search'}
            </button>
          </form>

          {searchResult && (
            <div className="space-y-2">
              <p className="text-xs text-slate-400">
                Found <strong className="text-slate-200">{searchResult.totalHits}</strong> match(es) for{' '}
                <code>{searchResult.query}</code>
              </p>
              <div className="max-h-64 overflow-y-auto space-y-2">
                {searchResult.hits.map((hit) => (
                  <button
                    key={hit.hitId}
                    type="button"
                    onClick={() => {
                      setSelectedPageId(hit.pageId);
                      setHighlightedRegionId(hit.regionId);
                    }}
                    className="w-full text-left rounded-lg border border-slate-800 hover:border-sky-500/40 bg-slate-950/60 p-3 space-y-1 transition cursor-pointer"
                  >
                    <div className="flex items-center justify-between text-[11px] text-slate-400">
                      <span>
                        Page {hit.pageNumber} • {hit.fragmentCode} ({hit.regionId})
                      </span>
                      <span
                        className={
                          hit.isUserCorrected
                            ? 'text-amber-300 font-medium'
                            : 'text-sky-300'
                        }
                      >
                        {hit.isUserCorrected ? 'User Corrected' : 'Raw OCR'}
                      </span>
                    </div>
                    <p className="text-xs text-slate-100">{hit.snippet}</p>
                    <p className="text-[11px] text-slate-500">
                      Coords: ({hit.pageX.toFixed(1)}, {hit.pageY.toFixed(1)}, {hit.pageWidth.toFixed(0)}×{hit.pageHeight.toFixed(0)})
                    </p>
                  </button>
                ))}
              </div>
            </div>
          )}
        </section>

        <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
          <div className="flex items-center justify-between">
            <div className="flex items-center gap-2">
              <HelpCircle className="h-4 w-4 text-violet-400" />
              <h2 className="text-sm font-semibold text-slate-100">Grounded Q&amp;A &amp; Source Citations</h2>
            </div>
            <button
              type="button"
              onClick={() => {
                const preset = 'Summarize all extracted project pages';
                setQuestion(preset);
                qaMutation.mutate(preset);
              }}
              className="text-[11px] text-violet-300 hover:text-violet-200 underline cursor-pointer"
            >
              Summarize Document
            </button>
          </div>

          <form onSubmit={handleQaSubmit} className="flex gap-2">
            <input
              type="text"
              value={question}
              onChange={(e) => setQuestion(e.target.value)}
              placeholder="Ask a question grounded in indexed text..."
              className="flex-1 rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-xs text-slate-100 placeholder:text-slate-500"
            />
            <button
              type="submit"
              disabled={qaMutation.isPending}
              className="rounded-lg bg-violet-600 hover:bg-violet-500 px-3.5 py-2 text-xs font-medium text-white cursor-pointer"
            >
              {qaMutation.isPending ? 'Answering...' : 'Ask'}
            </button>
          </form>

          {qaResult && (
            <div className="space-y-3 rounded-lg border border-slate-800 bg-slate-950/70 p-3.5">
              <div className="flex flex-wrap items-center gap-2">
                <span className="inline-flex items-center gap-1 rounded-full bg-emerald-500/15 border border-emerald-500/30 px-2 py-0.5 text-[11px] text-emerald-300">
                  <ShieldCheck className="h-3 w-3" />
                  Strictly Grounded (No Ungrounded Generation)
                </span>
              </div>
              <p className="text-xs text-slate-100 leading-relaxed">{qaResult.answer}</p>
              <p className="text-[11px] text-amber-300/80">{qaResult.ocrVsPixelDisclaimer}</p>

              {qaResult.citations.length > 0 && (
                <div className="space-y-1.5 pt-2 border-t border-slate-800">
                  <p className="text-[11px] font-medium text-slate-400">Source Citations ({qaResult.citations.length})</p>
                  <div className="max-h-40 overflow-y-auto space-y-1.5">
                    {qaResult.citations.map((cit) => (
                      <button
                        key={cit.citationId}
                        type="button"
                        onClick={() => {
                          setSelectedPageId(cit.pageId);
                          setHighlightedRegionId(cit.regionId);
                        }}
                        className="w-full text-left rounded border border-slate-800 hover:border-violet-500/40 px-2.5 py-1.5 text-[11px] text-slate-300 cursor-pointer"
                      >
                        <span className="text-violet-300 font-medium">
                          [Page {cit.pageNumber}, {cit.fragmentCode}/{cit.regionId}]
                        </span>{' '}
                        &ldquo;{cit.quotedText}&rdquo; — ({cit.pageX.toFixed(0)}, {cit.pageY.toFixed(0)})
                      </button>
                    ))}
                  </div>
                </div>
              )}
            </div>
          )}
        </section>
      </div>

      {/* Selected page intelligence */}
      {intelligenceQuery.isError && !intel && (
        <div className="rounded-xl border border-slate-800 bg-slate-900/50 p-6 text-center space-y-2">
          <p className="text-sm text-slate-200">No intelligence layer extracted for this page yet.</p>
          <p className="text-xs text-slate-400">
            Click <strong>Extract Page Intelligence</strong> above to index fragment OCR boxes, detect structured tables, and generate advisory categorization.
          </p>
        </div>
      )}

      {intel && (
        <div className="space-y-6">
          {/* Advisory category banner */}
          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 flex flex-wrap items-center justify-between gap-4">
            <div className="space-y-1">
              <div className="flex items-center gap-2">
                <span className="text-xs font-medium text-slate-400">Advisory Category:</span>
                <span className="rounded-full bg-indigo-500/20 border border-indigo-500/40 px-2.5 py-0.5 text-xs font-medium text-indigo-200">
                  {intel.categorization.category}
                </span>
                <span className="text-xs text-slate-400">
                  ({Math.round(intel.categorization.confidence * 100)}% confidence — Advisory Only)
                </span>
              </div>
              <p className="text-xs text-slate-400">{intel.categorization.explanation}</p>
            </div>
            <span className="text-[11px] text-slate-400">{intel.originalPixelsNote}</span>
          </div>

          {/* Extracted Tables */}
          <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
            <div className="flex items-center gap-2">
              <Table2 className="h-4 w-4 text-emerald-400" />
              <h2 className="text-sm font-semibold text-slate-100">
                Extracted Structured Tables ({intel.extractedTables.length})
              </h2>
            </div>

            {intel.extractedTables.length === 0 ? (
              <p className="text-xs text-slate-400">No multi-row / multi-column table grid detected on this page.</p>
            ) : (
              <div className="space-y-4">
                {intel.extractedTables.map((tbl) => (
                  <div key={tbl.tableId} className="rounded-lg border border-slate-800 bg-slate-950/60 p-4 space-y-3">
                    <div className="flex flex-wrap items-center justify-between text-xs text-slate-400">
                      <span>
                        Table <strong className="text-slate-200">{tbl.tableId}</strong> • {tbl.rowCount}×{tbl.colCount} • Confidence{' '}
                        {Math.round(tbl.confidence * 100)}%
                      </span>
                      <span>Provenance fragments: {tbl.provenanceFragmentIds.length}</span>
                    </div>
                    <pre className="rounded bg-slate-900 border border-slate-800 p-3 text-xs text-emerald-200 overflow-x-auto">
                      {tbl.csvPreview}
                    </pre>
                  </div>
                ))}
              </div>
            )}
          </section>

          {/* OCR Text Regions & Corrections */}
          <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
            <div className="flex items-center justify-between">
              <h2 className="text-sm font-semibold text-slate-100">
                Coordinate-Linked Text Regions ({intel.textRegions.length})
              </h2>
              <span className="text-[11px] text-slate-400">
                Edits update searchable text &amp; tables while keeping Raw OCR &amp; original pixels intact.
              </span>
            </div>

            <div className="space-y-2">
              {intel.textRegions.map((reg) => {
                const isEditing = editingRegionId === reg.id;
                const isHighlighted = highlightedRegionId === reg.regionId;
                return (
                  <div
                    key={reg.id}
                    className={`rounded-lg border p-3.5 space-y-2 transition ${
                      isHighlighted
                        ? 'border-sky-400 bg-sky-950/30'
                        : 'border-slate-800 bg-slate-950/50'
                    }`}
                  >
                    <div className="flex flex-wrap items-center justify-between gap-2 text-xs">
                      <div className="flex items-center gap-2 text-slate-400">
                        <span className="font-mono text-sky-300">{reg.fragmentCode}/{reg.regionId}</span>
                        <span>
                          ({reg.pageX.toFixed(0)}, {reg.pageY.toFixed(0)}, {reg.pageWidth.toFixed(0)}×{reg.pageHeight.toFixed(0)})
                        </span>
                        <span>Conf: {Math.round(reg.confidence * 100)}%</span>
                        {reg.isUserCorrected && (
                          <span className="rounded-full bg-amber-500/15 border border-amber-500/30 px-2 py-0.5 text-[10px] text-amber-300">
                            User Corrected
                          </span>
                        )}
                      </div>
                      {!isEditing && (
                        <button
                          type="button"
                          onClick={() => beginEditRegion(reg)}
                          className="inline-flex items-center gap-1 text-[11px] text-indigo-300 hover:text-indigo-200 cursor-pointer"
                        >
                          <Edit3 className="h-3 w-3" />
                          Correct Text
                        </button>
                      )}
                    </div>

                    <div className="grid grid-cols-1 md:grid-cols-2 gap-3 text-xs">
                      <div>
                        <span className="text-[11px] text-slate-500 block">Display / Searchable Text</span>
                        <span className="text-slate-100 font-medium">{reg.displayText}</span>
                      </div>
                      <div>
                        <span className="text-[11px] text-slate-500 block">Original Raw OCR Transcription (Preserved)</span>
                        <span className="text-slate-400">{reg.ocrText}</span>
                      </div>
                    </div>

                    {isEditing && (
                      <div className="pt-2 border-t border-slate-800 flex flex-wrap items-center gap-2">
                        <input
                          type="text"
                          aria-label={`Corrected text for ${reg.regionId}`}
                          value={editValue}
                          onChange={(e) => setEditValue(e.target.value)}
                          className="flex-1 min-w-48 rounded border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
                        />
                        <input
                          type="text"
                          placeholder="Correction note (optional)"
                          value={editNote}
                          onChange={(e) => setEditNote(e.target.value)}
                          className="w-56 rounded border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
                        />
                        <button
                          type="button"
                          disabled={correctMutation.isPending}
                          onClick={() =>
                            correctMutation.mutate({
                              regionRecordId: reg.id,
                              correctedText: editValue,
                              note: editNote,
                            })
                          }
                          className="rounded bg-amber-600 hover:bg-amber-500 px-3 py-1.5 text-xs font-medium text-white cursor-pointer"
                        >
                          Save Correction
                        </button>
                        <button
                          type="button"
                          onClick={() => setEditingRegionId(null)}
                          className="rounded border border-slate-700 px-2.5 py-1.5 text-xs text-slate-300 cursor-pointer"
                        >
                          Cancel
                        </button>
                      </div>
                    )}
                  </div>
                );
              })}
            </div>
          </section>
        </div>
      )}
    </div>
  );
}
