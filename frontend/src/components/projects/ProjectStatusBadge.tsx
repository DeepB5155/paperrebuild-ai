import type { ProjectStatus } from '../../types/projects';

const badgeStyles: Record<ProjectStatus, string> = {
  Draft: 'bg-slate-800 text-slate-300 border-slate-700',
  Uploading: 'bg-sky-500/15 text-sky-300 border-sky-500/30',
  Processing: 'bg-amber-500/15 text-amber-300 border-amber-500/30',
  ReviewRequired: 'bg-orange-500/15 text-orange-300 border-orange-500/30',
  Reconstructed: 'bg-emerald-500/15 text-emerald-300 border-emerald-500/30',
  Exported: 'bg-teal-500/15 text-teal-300 border-teal-500/30',
  Failed: 'bg-rose-500/15 text-rose-300 border-rose-500/30',
  Archived: 'bg-zinc-800 text-zinc-400 border-zinc-700',
};

export function ProjectStatusBadge({ status }: { status: ProjectStatus }) {
  return (
    <span className={`inline-flex items-center px-2.5 py-0.5 rounded-full text-xs font-medium border ${badgeStyles[status]}`}>
      {status}
    </span>
  );
}
