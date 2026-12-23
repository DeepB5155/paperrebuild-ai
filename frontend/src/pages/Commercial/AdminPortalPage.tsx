import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ShieldAlert, ShieldCheck } from 'lucide-react';
import {
  fetchAdminAbuseReports,
  fetchAdminAuditLogs,
  fetchAdminOverview,
  fetchAdminUsers,
  resolveAbuseReport,
  updateAdminUser,
} from '../../services/commercialApi';

export function AdminPortalPage() {
  const queryClient = useQueryClient();

  const overviewQuery = useQuery({
    queryKey: ['admin-overview'],
    queryFn: fetchAdminOverview,
    retry: false,
  });

  const usersQuery = useQuery({
    queryKey: ['admin-users'],
    queryFn: fetchAdminUsers,
    enabled: Boolean(overviewQuery.data),
  });

  const abuseQuery = useQuery({
    queryKey: ['admin-abuse'],
    queryFn: fetchAdminAbuseReports,
    enabled: Boolean(overviewQuery.data),
  });

  const auditQuery = useQuery({
    queryKey: ['admin-audit-logs'],
    queryFn: () => fetchAdminAuditLogs(40),
    enabled: Boolean(overviewQuery.data),
  });

  const userToggleMutation = useMutation({
    mutationFn: ({ id, isActive }: { id: string; isActive: boolean }) => updateAdminUser(id, { isActive }),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['admin-users'] });
      void queryClient.invalidateQueries({ queryKey: ['admin-overview'] });
      void queryClient.invalidateQueries({ queryKey: ['admin-audit-logs'] });
    },
  });

  const resolveAbuseMutation = useMutation({
    mutationFn: ({ id, suspend }: { id: string; suspend: boolean }) =>
      resolveAbuseReport(id, 'Resolved', suspend ? 'Suspended account by admin' : 'Cleared review', suspend),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['admin-abuse'] });
      void queryClient.invalidateQueries({ queryKey: ['admin-users'] });
      void queryClient.invalidateQueries({ queryKey: ['admin-overview'] });
      void queryClient.invalidateQueries({ queryKey: ['admin-audit-logs'] });
    },
  });

  if (overviewQuery.isError) {
    return (
      <div className="max-w-3xl mx-auto rounded-xl border border-rose-500/30 bg-rose-950/30 p-6 text-sm text-rose-200">
        Administrator privileges are required to view the platform administration portal.
      </div>
    );
  }

  const ov = overviewQuery.data;

  return (
    <div className="max-w-6xl mx-auto space-y-6">
      <div className="flex items-center gap-3">
        <ShieldCheck className="h-6 w-6 text-rose-400" />
        <div>
          <h1 className="text-2xl font-semibold text-slate-100">Platform Admin Portal &amp; Audit Trail</h1>
          <p className="text-xs text-slate-400">
            Users, projects, jobs, storage usage, abuse moderation, and audited administrative actions
          </p>
        </div>
      </div>

      {ov && (
        <section className="grid grid-cols-2 md:grid-cols-4 gap-4">
          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4">
            <span className="text-xs text-slate-400">Users (Active / Suspended)</span>
            <div className="text-lg font-semibold text-slate-100">
              {ov.activeUsers} / {ov.suspendedUsers}
            </div>
          </div>
          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4">
            <span className="text-xs text-slate-400">Projects &amp; Jobs</span>
            <div className="text-lg font-semibold text-slate-100">
              {ov.totalProjects} proj / {ov.totalJobs} jobs ({ov.failedJobs} failed)
            </div>
          </div>
          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4">
            <span className="text-xs text-slate-400">Platform Storage &amp; MRR</span>
            <div className="text-lg font-semibold text-slate-100">
              {(ov.totalStorageBytes / (1024 * 1024)).toFixed(2)} MB • ${(ov.monthlyRecurringRevenueCents / 100).toFixed(0)} MRR
            </div>
          </div>
          <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4">
            <span className="text-xs text-slate-400">Open Abuse Reports</span>
            <div className="text-lg font-semibold text-amber-300">{ov.openAbuseReports}</div>
          </div>
        </section>
      )}

      <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
        <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-3">
          <h2 className="text-sm font-semibold text-slate-100">Users &amp; Account Controls</h2>
          <div className="space-y-2 max-h-72 overflow-y-auto">
            {(usersQuery.data ?? []).map((u) => (
              <div
                key={u.id}
                className="rounded-lg border border-slate-800 bg-slate-950/60 p-3 flex items-center justify-between text-xs"
              >
                <div>
                  <div className="font-medium text-slate-200">
                    {u.email} ({u.platformRole})
                  </div>
                  <div className="text-[11px] text-slate-400">
                    Plan: {u.planCode} • Projects: {u.projectCount} • {u.isActive ? 'Active' : 'Suspended'}
                  </div>
                </div>
                <button
                  type="button"
                  onClick={() => userToggleMutation.mutate({ id: u.id, isActive: !u.isActive })}
                  className="rounded border border-slate-700 px-2.5 py-1 text-[11px] text-slate-200 hover:bg-slate-800 cursor-pointer"
                >
                  {u.isActive ? 'Suspend' : 'Reactivate'}
                </button>
              </div>
            ))}
          </div>
        </section>

        <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-3">
          <div className="flex items-center gap-2">
            <ShieldAlert className="h-4 w-4 text-amber-400" />
            <h2 className="text-sm font-semibold text-slate-100">Abuse Review Queue</h2>
          </div>
          <div className="space-y-2 max-h-72 overflow-y-auto">
            {(abuseQuery.data ?? []).map((rep) => (
              <div
                key={rep.id}
                className="rounded-lg border border-slate-800 bg-slate-950/60 p-3 space-y-2 text-xs"
              >
                <div className="flex items-center justify-between">
                  <span className="font-semibold text-amber-200">{rep.category} ({rep.status})</span>
                  {rep.status === 'Open' && (
                    <div className="flex gap-1.5">
                      <button
                        type="button"
                        onClick={() => resolveAbuseMutation.mutate({ id: rep.id, suspend: true })}
                        className="rounded bg-rose-600 px-2 py-0.5 text-[11px] text-white cursor-pointer"
                      >
                        Resolve &amp; Suspend
                      </button>
                      <button
                        type="button"
                        onClick={() => resolveAbuseMutation.mutate({ id: rep.id, suspend: false })}
                        className="rounded bg-slate-700 px-2 py-0.5 text-[11px] text-slate-100 cursor-pointer"
                      >
                        Dismiss/Resolve
                      </button>
                    </div>
                  )}
                </div>
                <p className="text-slate-300">{rep.description}</p>
              </div>
            ))}
          </div>
        </section>
      </div>

      <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-3">
        <h2 className="text-sm font-semibold text-slate-100">Audited Platform Operations</h2>
        <div className="max-h-56 overflow-y-auto space-y-1.5 text-xs">
          {(auditQuery.data ?? []).map((ev) => (
            <div key={ev.id} className="rounded border border-slate-800 bg-slate-950/50 px-3 py-1.5 flex justify-between">
              <span className="text-indigo-300 font-mono">{ev.action}</span>
              <span className="text-slate-400">{ev.entityType} • {new Date(ev.createdAt).toLocaleString()}</span>
            </div>
          ))}
        </div>
      </section>
    </div>
  );
}
