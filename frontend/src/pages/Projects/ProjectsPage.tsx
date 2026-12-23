import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { Link } from 'react-router-dom';
import { Archive, ArchiveRestore, PlusSquare, Search, Trash2 } from 'lucide-react';
import { ProjectStatusBadge } from '../../components/projects/ProjectStatusBadge';
import { archiveProject, deleteProject, fetchProjects, unarchiveProject } from '../../services/projectsApi';
import type { ProjectStatus, SortDirection } from '../../types/projects';

const STATUS_OPTIONS: Array<{ value: '' | ProjectStatus; label: string }> = [
  { value: '', label: 'All statuses' },
  { value: 'Draft', label: 'Draft' },
  { value: 'Uploading', label: 'Uploading' },
  { value: 'Processing', label: 'Processing' },
  { value: 'ReviewRequired', label: 'Review Required' },
  { value: 'Reconstructed', label: 'Reconstructed' },
  { value: 'Exported', label: 'Exported' },
  { value: 'Failed', label: 'Failed' },
  { value: 'Archived', label: 'Archived' },
];

export function ProjectsPage() {
  const queryClient = useQueryClient();
  const [page, setPage] = useState(1);
  const [search, setSearch] = useState('');
  const [status, setStatus] = useState<'' | ProjectStatus>('');
  const [sortBy, setSortBy] = useState<'updatedAt' | 'createdAt' | 'name' | 'status'>('updatedAt');
  const [sortDirection, setSortDirection] = useState<SortDirection>('Desc');
  const [includeArchived, setIncludeArchived] = useState(false);

  const projectsQuery = useQuery({
    queryKey: ['projects', { page, pageSize: 10, search, status, sortBy, sortDirection, includeArchived }],
    queryFn: () =>
      fetchProjects({
        page,
        pageSize: 10,
        search,
        status,
        sortBy,
        sortDirection,
        includeArchived,
      }),
  });

  const invalidate = () => {
    void queryClient.invalidateQueries({ queryKey: ['projects'] });
    void queryClient.invalidateQueries({ queryKey: ['project-summary'] });
  };

  const archiveMutation = useMutation({
    mutationFn: ({ id, archived }: { id: string; archived: boolean }) =>
      archived ? archiveProject(id) : unarchiveProject(id),
    onSuccess: invalidate,
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => deleteProject(id),
    onSuccess: invalidate,
  });

  return (
    <div className="max-w-6xl mx-auto space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-semibold tracking-tight text-slate-100">My Projects</h1>
          <p className="text-sm text-slate-400 mt-1">
            Search, filter, configure, archive, or manage your reconstruction projects.
          </p>
        </div>

        <Link
          to="/new"
          className="inline-flex items-center gap-2 px-4 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 text-sm font-medium text-white transition"
        >
          <PlusSquare className="h-4 w-4" />
          New Reconstruction
        </Link>
      </div>

      <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 flex flex-wrap items-center gap-3">
        <div className="relative flex-1 min-w-[220px]">
          <Search className="h-4 w-4 text-slate-400 absolute left-3 top-2.5" />
          <input
            type="text"
            value={search}
            onChange={(e) => {
              setSearch(e.target.value);
              setPage(1);
            }}
            placeholder="Search by project name or description..."
            className="w-full rounded-lg border border-slate-700 bg-slate-950 pl-9 pr-3 py-2 text-sm text-slate-100 focus:border-indigo-500 focus:outline-none"
          />
        </div>

        <select
          aria-label="Filter by status"
          value={status}
          onChange={(e) => {
            setStatus(e.target.value as '' | ProjectStatus);
            setPage(1);
          }}
          className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100"
        >
          {STATUS_OPTIONS.map((opt) => (
            <option key={opt.label} value={opt.value}>
              {opt.label}
            </option>
          ))}
        </select>

        <select
          aria-label="Sort by"
          value={`${sortBy}:${sortDirection}`}
          onChange={(e) => {
            const [field, dir] = e.target.value.split(':') as [typeof sortBy, SortDirection];
            setSortBy(field);
            setSortDirection(dir);
            setPage(1);
          }}
          className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100"
        >
          <option value="updatedAt:Desc">Recently updated</option>
          <option value="createdAt:Desc">Newest created</option>
          <option value="name:Asc">Name (A–Z)</option>
          <option value="name:Desc">Name (Z–A)</option>
          <option value="status:Asc">Status</option>
        </select>

        <label className="inline-flex items-center gap-2 text-xs text-slate-300 cursor-pointer px-2">
          <input
            type="checkbox"
            checked={includeArchived}
            onChange={(e) => {
              setIncludeArchived(e.target.checked);
              setPage(1);
            }}
            className="rounded border-slate-600 bg-slate-950"
          />
          Show archived
        </label>
      </div>

      {projectsQuery.isLoading ? (
        <div className="rounded-xl border border-slate-800 bg-slate-900/50 p-6 text-sm text-slate-400">
          Loading projects...
        </div>
      ) : projectsQuery.isError ? (
        <div className="rounded-xl border border-rose-500/30 bg-rose-950/30 p-6 text-sm text-rose-200">
          Failed to load projects.
        </div>
      ) : !projectsQuery.data || projectsQuery.data.items.length === 0 ? (
        <div className="rounded-xl border border-slate-800 bg-slate-900/50 p-8 text-center space-y-2">
          <div className="text-sm font-medium text-slate-200">No matching projects found</div>
          <p className="text-xs text-slate-400">Try clearing filters or create a new project.</p>
        </div>
      ) : (
        <div className="space-y-3">
          {projectsQuery.data.items.map((project) => (
            <div
              key={project.id}
              className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 flex flex-wrap items-center justify-between gap-4"
            >
              <div className="min-w-0 flex-1">
                <div className="flex items-center gap-3">
                  <Link
                    to={`/projects/${project.id}`}
                    className="text-base font-medium text-slate-100 hover:text-indigo-300 truncate"
                  >
                    {project.name}
                  </Link>
                  <ProjectStatusBadge status={project.status} />
                </div>
                {project.description && (
                  <p className="text-xs text-slate-400 mt-1 line-clamp-1">{project.description}</p>
                )}
                <div className="text-xs text-slate-400 mt-1.5">
                  {project.pageMode} • {project.pageCount} {project.pageCount === 1 ? 'page' : 'pages'} •{' '}
                  {project.defaultPageSize} • {project.inputMode} input • {project.cutType} cuts •{' '}
                  {project.contentTypes.join(', ')}
                </div>
              </div>

              <div className="flex items-center gap-2">
                <Link
                  to={`/projects/${project.id}`}
                  className="px-3 py-1.5 rounded-lg border border-slate-700 hover:bg-slate-800 text-xs text-slate-200 transition"
                >
                  Open
                </Link>
                <button
                  type="button"
                  onClick={() => archiveMutation.mutate({ id: project.id, archived: !project.isArchived })}
                  title={project.isArchived ? 'Unarchive project' : 'Archive project'}
                  className="p-2 rounded-lg border border-slate-700 hover:bg-slate-800 text-slate-300 transition cursor-pointer"
                >
                  {project.isArchived ? <ArchiveRestore className="h-3.5 w-3.5" /> : <Archive className="h-3.5 w-3.5" />}
                </button>
                <button
                  type="button"
                  onClick={() => deleteMutation.mutate(project.id)}
                  title="Delete project"
                  className="p-2 rounded-lg border border-rose-500/30 hover:bg-rose-950/40 text-rose-300 transition cursor-pointer"
                >
                  <Trash2 className="h-3.5 w-3.5" />
                </button>
              </div>
            </div>
          ))}

          <div className="flex items-center justify-between pt-2 text-xs text-slate-400">
            <span>
              Page {projectsQuery.data.page} of {Math.max(1, projectsQuery.data.totalPages)} ({projectsQuery.data.totalCount} total)
            </span>
            <div className="flex items-center gap-2">
              <button
                type="button"
                disabled={!projectsQuery.data.hasPreviousPage}
                onClick={() => setPage((p) => Math.max(1, p - 1))}
                className="px-3 py-1.5 rounded-lg border border-slate-700 disabled:opacity-40 hover:bg-slate-800 text-slate-200 cursor-pointer"
              >
                Previous
              </button>
              <button
                type="button"
                disabled={!projectsQuery.data.hasNextPage}
                onClick={() => setPage((p) => p + 1)}
                className="px-3 py-1.5 rounded-lg border border-slate-700 disabled:opacity-40 hover:bg-slate-800 text-slate-200 cursor-pointer"
              >
                Next
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
