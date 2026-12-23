import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router-dom';
import { FolderKanban, PlusSquare, CheckCircle2, Archive, Activity, AlertTriangle } from 'lucide-react';
import { ProjectStatusBadge } from '../../components/projects/ProjectStatusBadge';
import { useSystemStatus } from '../../hooks/useSystemStatus';
import { fetchProjects, fetchProjectSummary } from '../../services/projectsApi';

export function DashboardPage() {
  const summaryQuery = useQuery({
    queryKey: ['project-summary'],
    queryFn: fetchProjectSummary,
  });

  const recentQuery = useQuery({
    queryKey: ['projects', { page: 1, pageSize: 5, sortBy: 'updatedAt', sortDirection: 'Desc' }],
    queryFn: () => fetchProjects({ page: 1, pageSize: 5, sortBy: 'updatedAt', sortDirection: 'Desc' }),
  });

  const systemStatus = useSystemStatus();
  const stats = summaryQuery.data;

  return (
    <div className="max-w-6xl mx-auto space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h1 className="text-2xl font-semibold tracking-tight text-slate-100">Dashboard</h1>
          <p className="text-sm text-slate-400 mt-1">
            Manage paper-fragment reconstruction projects and multi-page configurations.
          </p>
        </div>

        <div className="flex items-center gap-3">
          <Link
            to="/system"
            className="inline-flex items-center gap-2 px-3 py-2 rounded-lg border border-slate-700 bg-slate-900 hover:bg-slate-800 text-xs font-medium text-slate-200 transition"
          >
            <Activity className="h-3.5 w-3.5 text-indigo-400" />
            System: {systemStatus.data?.status ?? (systemStatus.isError ? 'offline' : 'checking')}
          </Link>
          <Link
            to="/new"
            className="inline-flex items-center gap-2 px-4 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 text-sm font-medium text-white transition"
          >
            <PlusSquare className="h-4 w-4" />
            New Reconstruction
          </Link>
        </div>
      </div>

      {summaryQuery.isError && (
        <div className="rounded-xl border border-rose-500/30 bg-rose-950/30 p-4 text-sm text-rose-200 flex items-center gap-2">
          <AlertTriangle className="h-4 w-4 shrink-0" />
          Unable to load project metrics.
        </div>
      )}

      <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
        <StatCard
          label="Total Projects"
          value={stats?.totalProjects ?? 0}
          loading={summaryQuery.isLoading}
          icon={FolderKanban}
        />
        <StatCard
          label="Active Projects"
          value={stats?.activeProjects ?? 0}
          loading={summaryQuery.isLoading}
          icon={Activity}
        />
        <StatCard
          label="Reconstructed"
          value={stats?.reconstructedProjects ?? 0}
          loading={summaryQuery.isLoading}
          icon={CheckCircle2}
        />
        <StatCard
          label="Archived"
          value={stats?.archivedProjects ?? 0}
          loading={summaryQuery.isLoading}
          icon={Archive}
        />
      </div>

      <div className="rounded-xl border border-slate-800 bg-slate-900/60 overflow-hidden">
        <div className="px-5 py-4 border-b border-slate-800 flex items-center justify-between">
          <h2 className="text-sm font-semibold text-slate-100">Recent Projects</h2>
          <Link to="/projects" className="text-xs text-indigo-300 hover:text-indigo-200">
            View all projects
          </Link>
        </div>

        {recentQuery.isLoading ? (
          <div className="p-6 text-sm text-slate-400">Loading recent projects...</div>
        ) : recentQuery.isError ? (
          <div className="p-6 text-sm text-rose-300">Failed to load recent projects.</div>
        ) : !recentQuery.data || recentQuery.data.items.length === 0 ? (
          <div className="p-8 text-center space-y-3">
            <div className="text-sm font-medium text-slate-200">No reconstruction projects yet</div>
            <p className="text-xs text-slate-400 max-w-md mx-auto">
              Create your first single-page or multi-page project to configure page sizes, cut types, and content types.
            </p>
            <Link
              to="/new"
              className="inline-flex items-center gap-2 px-4 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 text-xs font-medium text-white transition"
            >
              <PlusSquare className="h-3.5 w-3.5" />
              Create First Project
            </Link>
          </div>
        ) : (
          <div className="divide-y divide-slate-800">
            {recentQuery.data.items.map((project) => (
              <Link
                key={project.id}
                to={`/projects/${project.id}`}
                className="flex flex-wrap items-center justify-between gap-4 px-5 py-4 hover:bg-slate-800/40 transition"
              >
                <div className="min-w-0">
                  <div className="font-medium text-slate-100 truncate">{project.name}</div>
                  <div className="text-xs text-slate-400 mt-0.5">
                    {project.pageMode} ({project.pageCount} {project.pageCount === 1 ? 'page' : 'pages'}) •{' '}
                    {project.defaultPageSize} ({project.defaultPageWidth}×{project.defaultPageHeight}) •{' '}
                    {project.cutType} cuts • {project.outputMode} output
                  </div>
                </div>
                <div className="flex items-center gap-3">
                  <ProjectStatusBadge status={project.status} />
                  <span className="text-xs text-slate-400">
                    {new Date(project.updatedAt).toLocaleDateString()}
                  </span>
                </div>
              </Link>
            ))}
          </div>
        )}
      </div>
    </div>
  );
}

function StatCard({
  label,
  value,
  loading,
  icon: Icon,
}: {
  label: string;
  value: number;
  loading: boolean;
  icon: typeof FolderKanban;
}) {
  return (
    <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4">
      <div className="flex items-center justify-between text-slate-400 text-xs">
        <span>{label}</span>
        <Icon className="h-4 w-4 text-indigo-400" />
      </div>
      <div className="text-2xl font-semibold text-slate-100 mt-2">
        {loading ? '—' : value}
      </div>
    </div>
  );
}
