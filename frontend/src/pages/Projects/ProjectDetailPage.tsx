import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { ArrowDown, ArrowLeft, ArrowUp, Plus, Save, Trash2, UploadCloud } from 'lucide-react';
import { ProjectStatusBadge } from '../../components/projects/ProjectStatusBadge';
import { ApiClientError } from '../../services/apiClient';
import {
  createProjectPage,
  deletePage,
  deleteProject,
  fetchProjectById,
  fetchProjectPages,
  reorderProjectPages,
  updatePage,
  updateProject,
} from '../../services/projectsApi';
import type { CutType, InputMode, OutputMode, PageMode } from '../../types/projects';

export function ProjectDetailPage() {
  const { projectId = '' } = useParams();
  const navigate = useNavigate();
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

  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [inputMode, setInputMode] = useState<InputMode>('Mixed');
  const [outputMode, setOutputMode] = useState<OutputMode>('Both');
  const [pageMode, setPageMode] = useState<PageMode>('Single');
  const [cutType, setCutType] = useState<CutType>('Mixed');
  const [defaultPageSize, setDefaultPageSize] = useState('A4');
  const [feedback, setFeedback] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!projectQuery.data) return;
    const p = projectQuery.data;
    setName(p.name);
    setDescription(p.description ?? '');
    setInputMode(p.inputMode);
    setOutputMode(p.outputMode);
    setPageMode(p.pageMode);
    setCutType(p.cutType);
    setDefaultPageSize(p.defaultPageSize);
  }, [projectQuery.data]);

  const refreshAll = () => {
    void queryClient.invalidateQueries({ queryKey: ['project', projectId] });
    void queryClient.invalidateQueries({ queryKey: ['project-pages', projectId] });
    void queryClient.invalidateQueries({ queryKey: ['projects'] });
    void queryClient.invalidateQueries({ queryKey: ['project-summary'] });
  };

  const updateProjectMutation = useMutation({
    mutationFn: () =>
      updateProject(projectId, {
        name: name.trim(),
        description: description.trim() || null,
        inputMode,
        outputMode,
        pageMode,
        cutType,
        contentTypes: projectQuery.data?.contentTypes ?? ['mixed'],
        defaultPageSize,
        defaultPageWidth: defaultPageSize === 'Custom' ? projectQuery.data?.defaultPageWidth ?? 2480 : null,
        defaultPageHeight: defaultPageSize === 'Custom' ? projectQuery.data?.defaultPageHeight ?? 3508 : null,
      }),
    onSuccess: () => {
      setError(null);
      setFeedback('Project settings saved.');
      refreshAll();
    },
    onError: (err) => {
      setFeedback(null);
      setError(err instanceof ApiClientError ? err.message : 'Unable to save project settings.');
    },
  });

  const addPageMutation = useMutation({
    mutationFn: () => createProjectPage(projectId, { pageSize: defaultPageSize }),
    onSuccess: () => {
      setError(null);
      refreshAll();
    },
    onError: (err) => {
      setError(err instanceof ApiClientError ? err.message : 'Unable to add page.');
    },
  });

  const reorderMutation = useMutation({
    mutationFn: (ids: string[]) => reorderProjectPages(projectId, ids),
    onSuccess: () => {
      setError(null);
      refreshAll();
    },
    onError: (err) => {
      setError(err instanceof ApiClientError ? err.message : 'Unable to reorder pages.');
    },
  });

  const updatePageSizeMutation = useMutation({
    mutationFn: ({ pageId, pageSize }: { pageId: string; pageSize: string }) =>
      updatePage(pageId, { pageSize }),
    onSuccess: refreshAll,
  });

  const deletePageMutation = useMutation({
    mutationFn: (pageId: string) => deletePage(pageId),
    onSuccess: () => {
      setError(null);
      refreshAll();
    },
    onError: (err) => {
      setError(err instanceof ApiClientError ? err.message : 'Unable to delete page.');
    },
  });

  const deleteProjectMutation = useMutation({
    mutationFn: () => deleteProject(projectId),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['projects'] });
      void queryClient.invalidateQueries({ queryKey: ['project-summary'] });
      navigate('/projects', { replace: true });
    },
  });

  if (projectQuery.isLoading) {
    return <div className="p-6 text-sm text-slate-400">Loading project...</div>;
  }

  if (projectQuery.isError || !projectQuery.data) {
    return (
      <div className="max-w-2xl mx-auto rounded-xl border border-rose-500/30 bg-rose-950/30 p-6 text-sm text-rose-200">
        Project could not be loaded or you do not have access.
      </div>
    );
  }

  const project = projectQuery.data;
  const pages = pagesQuery.data ?? [];

  function movePage(index: number, delta: -1 | 1) {
    const targetIndex = index + delta;
    if (targetIndex < 0 || targetIndex >= pages.length) return;
    const ids = pages.map((p) => p.id);
    [ids[index], ids[targetIndex]] = [ids[targetIndex], ids[index]];
    reorderMutation.mutate(ids);
  }

  function handleSaveSettings(e: FormEvent) {
    e.preventDefault();
    updateProjectMutation.mutate();
  }

  return (
    <div className="max-w-5xl mx-auto space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div className="space-y-1">
          <Link to="/projects" className="inline-flex items-center gap-1.5 text-xs text-indigo-300 hover:text-indigo-200">
            <ArrowLeft className="h-3.5 w-3.5" />
            Back to My Projects
          </Link>
          <div className="flex items-center gap-3">
            <h1 className="text-2xl font-semibold text-slate-100">{project.name}</h1>
            <ProjectStatusBadge status={project.status} />
          </div>
        </div>

        <div className="flex items-center gap-2">
          <Link
            to={`/projects/${project.id}/uploads`}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 text-xs font-medium text-white transition"
          >
            <UploadCloud className="h-3.5 w-3.5" />
            Upload Workspace
          </Link>
          <Link
            to={`/projects/${project.id}/segmentation`}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-sky-500/40 bg-sky-500/15 hover:bg-sky-500/25 text-xs font-medium text-sky-200 transition"
          >
            Segmentation
          </Link>
          <Link
            to={`/projects/${project.id}/fragments`}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-emerald-500/40 bg-emerald-500/15 hover:bg-emerald-500/25 text-xs font-medium text-emerald-200 transition"
          >
            Fragment Library & OCR
          </Link>
          <Link
            to={`/projects/${project.id}/matches`}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-purple-500/40 bg-purple-500/15 hover:bg-purple-500/25 text-xs font-medium text-purple-200 transition"
          >
            Candidate Matches
          </Link>
          <Link
            to={`/projects/${project.id}/reconstruct`}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-cyan-500/40 bg-cyan-500/15 hover:bg-cyan-500/25 text-xs font-medium text-cyan-200 transition"
          >
            Global Solver
          </Link>
          <Link
            to={`/projects/${project.id}/editor`}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-amber-500/40 bg-amber-500/15 hover:bg-amber-500/25 text-xs font-medium text-amber-200 transition"
          >
            Manual Editor
          </Link>
          <Link
            to={`/projects/${project.id}/export`}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-emerald-500/40 bg-emerald-500/15 hover:bg-emerald-500/25 text-xs font-medium text-emerald-200 transition"
          >
            Enhance & Export
          </Link>
          <Link
            to={`/projects/${project.id}/organize`}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-violet-500/40 bg-violet-500/15 hover:bg-violet-500/25 text-xs font-medium text-violet-200 transition"
          >
            Multi-Page Organizer
          </Link>
          <Link
            to={`/projects/${project.id}/restoration`}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-rose-500/40 bg-rose-500/15 hover:bg-rose-500/25 text-xs font-medium text-rose-200 transition"
          >
            Restoration &amp; Content
          </Link>
          <Link
            to={`/projects/${project.id}/intelligence`}
            className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-sky-500/40 bg-sky-500/15 hover:bg-sky-500/25 text-xs font-medium text-sky-200 transition"
          >
            Search &amp; PDF Intelligence
          </Link>
          <button
            type="button"
            onClick={() => deleteProjectMutation.mutate()}
            className="inline-flex items-center gap-1.5 px-3 py-2 rounded-lg border border-rose-500/30 hover:bg-rose-950/40 text-xs font-medium text-rose-300 transition cursor-pointer"
          >
            <Trash2 className="h-3.5 w-3.5" />
            Delete Project
          </button>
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

      <form onSubmit={(e) => void handleSaveSettings(e)} className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
        <h2 className="text-sm font-semibold text-slate-100">Project Configuration</h2>

        <div className="grid grid-cols-1 sm:grid-cols-2 gap-4">
          <div>
            <label htmlFor="detail-name" className="block text-xs text-slate-300 mb-1">Name</label>
            <input
              id="detail-name"
              type="text"
              required
              value={name}
              onChange={(e) => setName(e.target.value)}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100"
            />
          </div>
          <div>
            <label htmlFor="detail-desc" className="block text-xs text-slate-300 mb-1">Description</label>
            <input
              id="detail-desc"
              type="text"
              value={description}
              onChange={(e) => setDescription(e.target.value)}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100"
            />
          </div>
        </div>

        <div className="grid grid-cols-2 sm:grid-cols-5 gap-3">
          <div>
            <label className="block text-xs text-slate-300 mb-1">Input Mode</label>
            <select
              value={inputMode}
              onChange={(e) => setInputMode(e.target.value as InputMode)}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-2 text-xs text-slate-100"
            >
              <option value="Individual">Individual</option>
              <option value="Combined">Combined</option>
              <option value="Mixed">Mixed</option>
            </select>
          </div>
          <div>
            <label className="block text-xs text-slate-300 mb-1">Cut Type</label>
            <select
              value={cutType}
              onChange={(e) => setCutType(e.target.value as CutType)}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-2 text-xs text-slate-100"
            >
              <option value="Straight">Straight</option>
              <option value="Irregular">Irregular</option>
              <option value="Mixed">Mixed</option>
            </select>
          </div>
          <div>
            <label className="block text-xs text-slate-300 mb-1">Output Mode</label>
            <select
              value={outputMode}
              onChange={(e) => setOutputMode(e.target.value as OutputMode)}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-2 text-xs text-slate-100"
            >
              <option value="Original">Original</option>
              <option value="Enhanced">Enhanced</option>
              <option value="Both">Both</option>
            </select>
          </div>
          <div>
            <label className="block text-xs text-slate-300 mb-1">Page Mode</label>
            <select
              value={pageMode}
              onChange={(e) => setPageMode(e.target.value as PageMode)}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-2 text-xs text-slate-100"
            >
              <option value="Single">Single</option>
              <option value="Multiple">Multiple</option>
              <option value="Both">Both</option>
            </select>
          </div>
          <div>
            <label className="block text-xs text-slate-300 mb-1">Default Size</label>
            <select
              value={defaultPageSize}
              onChange={(e) => setDefaultPageSize(e.target.value)}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-2 text-xs text-slate-100"
            >
              <option value="A4">A4</option>
              <option value="A3">A3</option>
              <option value="Letter">Letter</option>
              <option value="Custom">Custom</option>
            </select>
          </div>
        </div>

        <div className="flex justify-end">
          <button
            type="submit"
            disabled={updateProjectMutation.isPending}
            className="inline-flex items-center gap-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 px-4 py-2 text-xs font-medium text-white transition cursor-pointer"
          >
            <Save className="h-3.5 w-3.5" />
            Save Settings
          </button>
        </div>
      </form>

      <div className="rounded-xl border border-slate-800 bg-slate-900/60 overflow-hidden">
        <div className="px-5 py-4 border-b border-slate-800 flex items-center justify-between">
          <div>
            <h2 className="text-sm font-semibold text-slate-100">Document Pages ({pages.length})</h2>
            <p className="text-xs text-slate-400">Configure page presets and explicit ordering before uploading fragments (Phase 5).</p>
          </div>

          {project.pageMode !== 'Single' && (
            <button
              type="button"
              onClick={() => addPageMutation.mutate()}
              disabled={addPageMutation.isPending}
              className="inline-flex items-center gap-1.5 rounded-lg bg-slate-800 hover:bg-slate-700 px-3 py-1.5 text-xs font-medium text-slate-100 border border-slate-700 transition cursor-pointer"
            >
              <Plus className="h-3.5 w-3.5" />
              Add Page
            </button>
          )}
        </div>

        <div className="divide-y divide-slate-800">
          {pages.map((page, idx) => (
            <div key={page.id} className="px-5 py-3.5 flex flex-wrap items-center justify-between gap-4">
              <div>
                <div className="text-sm font-medium text-slate-100">Page {page.pageNumber}</div>
                <div className="text-xs text-slate-400">
                  {page.pageSize ?? 'A4'} • {page.width ?? 2480} × {page.height ?? 3508} px • Status: {page.status}
                </div>
              </div>

              <div className="flex items-center gap-2">
                <select
                  aria-label={`Page ${page.pageNumber} size`}
                  value={page.pageSize ?? 'A4'}
                  onChange={(e) => updatePageSizeMutation.mutate({ pageId: page.id, pageSize: e.target.value })}
                  className="rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-xs text-slate-100"
                >
                  <option value="A4">A4</option>
                  <option value="A3">A3</option>
                  <option value="Letter">Letter</option>
                </select>

                <button
                  type="button"
                  disabled={idx === 0 || reorderMutation.isPending}
                  onClick={() => movePage(idx, -1)}
                  title="Move page up"
                  className="p-1.5 rounded-lg border border-slate-700 disabled:opacity-35 hover:bg-slate-800 text-slate-300 cursor-pointer"
                >
                  <ArrowUp className="h-3.5 w-3.5" />
                </button>
                <button
                  type="button"
                  disabled={idx === pages.length - 1 || reorderMutation.isPending}
                  onClick={() => movePage(idx, 1)}
                  title="Move page down"
                  className="p-1.5 rounded-lg border border-slate-700 disabled:opacity-35 hover:bg-slate-800 text-slate-300 cursor-pointer"
                >
                  <ArrowDown className="h-3.5 w-3.5" />
                </button>
                <button
                  type="button"
                  disabled={pages.length <= 1 || deletePageMutation.isPending}
                  onClick={() => deletePageMutation.mutate(page.id)}
                  title="Delete page"
                  className="p-1.5 rounded-lg border border-rose-500/30 disabled:opacity-35 hover:bg-rose-950/40 text-rose-300 cursor-pointer"
                >
                  <Trash2 className="h-3.5 w-3.5" />
                </button>
              </div>
            </div>
          ))}
        </div>
      </div>
    </div>
  );
}
