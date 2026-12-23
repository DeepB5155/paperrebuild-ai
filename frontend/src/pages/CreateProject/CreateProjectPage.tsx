import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import { PlusSquare } from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import { createProject } from '../../services/projectsApi';
import type { CutType, InputMode, OutputMode, PageMode } from '../../types/projects';

const CONTENT_TYPE_OPTIONS = ['text', 'handwriting', 'tables', 'diagrams', 'images', 'mixed'];

export function CreateProjectPage() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();

  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [inputMode, setInputMode] = useState<InputMode>('Mixed');
  const [cutType, setCutType] = useState<CutType>('Mixed');
  const [outputMode, setOutputMode] = useState<OutputMode>('Both');
  const [pageMode, setPageMode] = useState<PageMode>('Single');
  const [initialPageCount, setInitialPageCount] = useState(1);
  const [defaultPageSize, setDefaultPageSize] = useState('A4');
  const [customWidth, setCustomWidth] = useState(2480);
  const [customHeight, setCustomHeight] = useState(3508);
  const [contentTypes, setContentTypes] = useState<string[]>(['text']);
  const [error, setError] = useState<string | null>(null);

  const createMutation = useMutation({
    mutationFn: createProject,
    onSuccess: (created) => {
      void queryClient.invalidateQueries({ queryKey: ['projects'] });
      void queryClient.invalidateQueries({ queryKey: ['project-summary'] });
      navigate(`/projects/${created.id}`);
    },
    onError: (err) => {
      if (err instanceof ApiClientError) {
        const firstErr = err.errors ? Object.values(err.errors).flat()[0] : null;
        setError(firstErr || err.message);
      } else {
        setError('Failed to create project.');
      }
    },
  });

  function toggleContentType(value: string) {
    setContentTypes((prev) =>
      prev.includes(value)
        ? prev.length > 1
          ? prev.filter((item) => item !== value)
          : prev
        : [...prev, value],
    );
  }

  function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setError(null);
    createMutation.mutate({
      name: name.trim(),
      description: description.trim() || null,
      inputMode,
      outputMode,
      pageMode,
      cutType,
      contentTypes,
      defaultPageSize,
      defaultPageWidth: defaultPageSize === 'Custom' ? customWidth : null,
      defaultPageHeight: defaultPageSize === 'Custom' ? customHeight : null,
      initialPageCount: pageMode === 'Single' ? 1 : initialPageCount,
    });
  }

  return (
    <div className="max-w-3xl mx-auto rounded-xl border border-slate-800 bg-slate-900/60 p-6 space-y-6">
      <div>
        <h1 className="text-2xl font-semibold tracking-tight text-slate-100">New Reconstruction Project</h1>
        <p className="text-sm text-slate-400 mt-1">
          Configure input mode, cut pattern, content types, page layout, and output preference.
        </p>
      </div>

      {error && (
        <div className="rounded-lg border border-rose-500/30 bg-rose-950/40 px-3 py-2 text-sm text-rose-200">
          {error}
        </div>
      )}

      <form onSubmit={(e) => void handleSubmit(e)} className="space-y-5">
        <div>
          <label htmlFor="project-name" className="block text-xs font-medium text-slate-300 mb-1.5">
            Project Name
          </label>
          <input
            id="project-name"
            type="text"
            required
            minLength={2}
            maxLength={200}
            value={name}
            onChange={(e) => setName(e.target.value)}
            placeholder="e.g. Torn Invoice #204"
            className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100 focus:border-indigo-500 focus:outline-none"
          />
        </div>

        <div>
          <label htmlFor="project-desc" className="block text-xs font-medium text-slate-300 mb-1.5">
            Description (optional)
          </label>
          <textarea
            id="project-desc"
            rows={2}
            maxLength={2000}
            value={description}
            onChange={(e) => setDescription(e.target.value)}
            placeholder="Notes about document origin, condition, or cut pattern..."
            className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100 focus:border-indigo-500 focus:outline-none"
          />
        </div>

        <div className="grid grid-cols-1 sm:grid-cols-3 gap-4">
          <div>
            <label htmlFor="input-mode" className="block text-xs font-medium text-slate-300 mb-1.5">
              Input Mode
            </label>
            <select
              id="input-mode"
              value={inputMode}
              onChange={(e) => setInputMode(e.target.value as InputMode)}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100"
            >
              <option value="Individual">Individual photos</option>
              <option value="Combined">Combined photo</option>
              <option value="Mixed">Mixed</option>
            </select>
          </div>

          <div>
            <label htmlFor="cut-type" className="block text-xs font-medium text-slate-300 mb-1.5">
              Cut Type
            </label>
            <select
              id="cut-type"
              value={cutType}
              onChange={(e) => setCutType(e.target.value as CutType)}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100"
            >
              <option value="Straight">Straight</option>
              <option value="Irregular">Irregular / Torn</option>
              <option value="Mixed">Mixed</option>
            </select>
          </div>

          <div>
            <label htmlFor="output-mode" className="block text-xs font-medium text-slate-300 mb-1.5">
              Output Preference
            </label>
            <select
              id="output-mode"
              value={outputMode}
              onChange={(e) => setOutputMode(e.target.value as OutputMode)}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100"
            >
              <option value="Original">Original pixels only</option>
              <option value="Enhanced">Enhanced derivative</option>
              <option value="Both">Both (Original + Enhanced)</option>
            </select>
          </div>
        </div>

        <div>
          <span className="block text-xs font-medium text-slate-300 mb-2">Content Types</span>
          <div className="flex flex-wrap gap-2">
            {CONTENT_TYPE_OPTIONS.map((ct) => {
              const selected = contentTypes.includes(ct);
              return (
                <button
                  key={ct}
                  type="button"
                  onClick={() => toggleContentType(ct)}
                  className={`px-3 py-1.5 rounded-lg text-xs font-medium border capitalize transition cursor-pointer ${
                    selected
                      ? 'bg-indigo-500/20 text-indigo-200 border-indigo-400/50'
                      : 'bg-slate-950 text-slate-400 border-slate-700 hover:border-slate-500'
                  }`}
                >
                  {ct}
                </button>
              );
            })}
          </div>
        </div>

        <div className="grid grid-cols-1 sm:grid-cols-2 gap-4">
          <div>
            <label htmlFor="page-mode" className="block text-xs font-medium text-slate-300 mb-1.5">
              Page Mode
            </label>
            <select
              id="page-mode"
              value={pageMode}
              onChange={(e) => {
                const next = e.target.value as PageMode;
                setPageMode(next);
                if (next === 'Single') setInitialPageCount(1);
                else if (initialPageCount < 2) setInitialPageCount(2);
              }}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100"
            >
              <option value="Single">Single page</option>
              <option value="Multiple">Multiple pages</option>
              <option value="Both">Flexible (single or multiple)</option>
            </select>
            <p className="text-[11px] text-slate-400 mt-1">
              Multi-page fragments are explicitly assigned to pages in Phase 1.
            </p>
          </div>

          {pageMode !== 'Single' && (
            <div>
              <label htmlFor="initial-pages" className="block text-xs font-medium text-slate-300 mb-1.5">
                Initial Pages
              </label>
              <input
                id="initial-pages"
                type="number"
                min={1}
                max={200}
                value={initialPageCount}
                onChange={(e) => setInitialPageCount(Number(e.target.value) || 1)}
                className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100"
              />
            </div>
          )}
        </div>

        <div className="grid grid-cols-1 sm:grid-cols-3 gap-4">
          <div>
            <label htmlFor="page-size" className="block text-xs font-medium text-slate-300 mb-1.5">
              Default Page Size
            </label>
            <select
              id="page-size"
              value={defaultPageSize}
              onChange={(e) => setDefaultPageSize(e.target.value)}
              className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100"
            >
              <option value="A4">A4 (2480 × 3508 px)</option>
              <option value="A3">A3 (3508 × 4961 px)</option>
              <option value="Letter">Letter (2550 × 3300 px)</option>
              <option value="Custom">Custom dimensions</option>
            </select>
          </div>

          {defaultPageSize === 'Custom' && (
            <>
              <div>
                <label htmlFor="custom-width" className="block text-xs font-medium text-slate-300 mb-1.5">
                  Width (px)
                </label>
                <input
                  id="custom-width"
                  type="number"
                  min={100}
                  max={50000}
                  value={customWidth}
                  onChange={(e) => setCustomWidth(Number(e.target.value) || 2480)}
                  className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100"
                />
              </div>
              <div>
                <label htmlFor="custom-height" className="block text-xs font-medium text-slate-300 mb-1.5">
                  Height (px)
                </label>
                <input
                  id="custom-height"
                  type="number"
                  min={100}
                  max={50000}
                  value={customHeight}
                  onChange={(e) => setCustomHeight(Number(e.target.value) || 3508)}
                  className="w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100"
                />
              </div>
            </>
          )}
        </div>

        <div className="pt-2 flex justify-end">
          <button
            type="submit"
            disabled={createMutation.isPending}
            className="inline-flex items-center gap-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-60 px-5 py-2.5 text-sm font-medium text-white transition cursor-pointer"
          >
            <PlusSquare className="h-4 w-4" />
            {createMutation.isPending ? 'Creating Project...' : 'Create Project'}
          </button>
        </div>
      </form>
    </div>
  );
}
