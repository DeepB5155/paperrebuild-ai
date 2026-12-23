import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState, type FormEvent } from 'react';
import { CheckCircle2, ClipboardCheck, Share2, UserPlus, Users } from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import {
  acceptTeamInvitation,
  createReviewAssignment,
  createWorkspace,
  fetchProjectReviews,
  fetchWorkspaces,
  inviteTeamMember,
  shareProjectWithWorkspace,
  updateReviewStatus,
  updateTeamMemberRole,
} from '../../services/commercialApi';
import { fetchProjects } from '../../services/projectsApi';

export function TeamsAndReviewsPage() {
  const queryClient = useQueryClient();
  const [workspaceName, setWorkspaceName] = useState('');
  const [inviteEmail, setInviteEmail] = useState('');
  const [inviteRole, setInviteRole] = useState('Viewer');
  const [selectedWsId, setSelectedWsId] = useState('');
  const [acceptToken, setAcceptToken] = useState('');
  const [selectedProjectId, setSelectedProjectId] = useState('');
  const [reviewTitle, setReviewTitle] = useState('');
  const [assigneeUserId, setAssigneeUserId] = useState('');
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const workspacesQuery = useQuery({
    queryKey: ['team-workspaces'],
    queryFn: fetchWorkspaces,
  });

  const projectsQuery = useQuery({
    queryKey: ['projects-for-teams'],
    queryFn: () => fetchProjects({ page: 1, pageSize: 50 }),
  });

  const reviewsQuery = useQuery({
    queryKey: ['project-reviews', selectedProjectId],
    queryFn: () => fetchProjectReviews(selectedProjectId),
    enabled: Boolean(selectedProjectId),
  });

  const createWsMutation = useMutation({
    mutationFn: (name: string) => createWorkspace(name),
    onSuccess: (ws) => {
      setError(null);
      setWorkspaceName('');
      setSelectedWsId(ws.id);
      setMessage(`Workspace '${ws.name}' created.`);
      void queryClient.invalidateQueries({ queryKey: ['team-workspaces'] });
    },
    onError: (err) => setError(err instanceof ApiClientError ? err.message : 'Unable to create workspace.'),
  });

  const inviteMutation = useMutation({
    mutationFn: ({ wsId, email, role }: { wsId: string; email: string; role: string }) =>
      inviteTeamMember(wsId, email, role),
    onSuccess: (inv) => {
      setError(null);
      setInviteEmail('');
      setMessage(
        `Invitation sent to ${inv.invitedEmail} (${inv.role}).${inv.devInviteToken ? ` Dev token: ${inv.devInviteToken}` : ''}`,
      );
      void queryClient.invalidateQueries({ queryKey: ['team-workspaces'] });
    },
    onError: (err) => setError(err instanceof ApiClientError ? err.message : 'Unable to invite member.'),
  });

  const acceptMutation = useMutation({
    mutationFn: (token: string) => acceptTeamInvitation(token),
    onSuccess: (ws) => {
      setError(null);
      setAcceptToken('');
      setMessage(`Joined workspace '${ws.name}' as ${ws.myRole}.`);
      void queryClient.invalidateQueries({ queryKey: ['team-workspaces'] });
      void queryClient.invalidateQueries({ queryKey: ['projects-for-teams'] });
    },
    onError: (err) => setError(err instanceof ApiClientError ? err.message : 'Unable to accept invitation.'),
  });

  const roleMutation = useMutation({
    mutationFn: ({ wsId, userId, role }: { wsId: string; userId: string; role: string }) =>
      updateTeamMemberRole(wsId, userId, role),
    onSuccess: () => {
      setError(null);
      setMessage('Member role updated.');
      void queryClient.invalidateQueries({ queryKey: ['team-workspaces'] });
    },
    onError: (err) => setError(err instanceof ApiClientError ? err.message : 'Failed to update role.'),
  });

  const shareMutation = useMutation({
    mutationFn: () => shareProjectWithWorkspace(selectedProjectId, selectedWsId, 'Viewer'),
    onSuccess: (s) => {
      setError(null);
      setMessage(`Shared project with workspace '${s.workspaceName}'.`);
    },
    onError: (err) => setError(err instanceof ApiClientError ? err.message : 'Failed to share project.'),
  });

  const createReviewMutation = useMutation({
    mutationFn: () => createReviewAssignment(selectedProjectId, { assigneeUserId, title: reviewTitle }),
    onSuccess: () => {
      setError(null);
      setReviewTitle('');
      setMessage('Review assignment created.');
      void queryClient.invalidateQueries({ queryKey: ['project-reviews', selectedProjectId] });
    },
    onError: (err) => setError(err instanceof ApiClientError ? err.message : 'Failed to assign review.'),
  });

  const reviewStatusMutation = useMutation({
    mutationFn: ({ assignmentId, status }: { assignmentId: string; status: string }) =>
      updateReviewStatus(selectedProjectId, assignmentId, status),
    onSuccess: () => {
      setError(null);
      void queryClient.invalidateQueries({ queryKey: ['project-reviews', selectedProjectId] });
    },
    onError: (err) => setError(err instanceof ApiClientError ? err.message : 'Failed to update review status.'),
  });

  const workspaces = workspacesQuery.data ?? [];
  const activeWs = workspaces.find((w) => w.id === selectedWsId) ?? workspaces[0];
  const projects = projectsQuery.data?.items ?? [];

  function handleCreateWorkspace(e: FormEvent) {
    e.preventDefault();
    if (!workspaceName.trim()) return;
    createWsMutation.mutate(workspaceName.trim());
  }

  function handleInvite(e: FormEvent) {
    e.preventDefault();
    if (!activeWs || !inviteEmail.trim()) return;
    inviteMutation.mutate({ wsId: activeWs.id, email: inviteEmail.trim(), role: inviteRole });
  }

  function handleAccept(e: FormEvent) {
    e.preventDefault();
    if (!acceptToken.trim()) return;
    acceptMutation.mutate(acceptToken.trim());
  }

  return (
    <div className="max-w-6xl mx-auto space-y-6">
      <div className="flex items-center gap-3">
        <Users className="h-6 w-6 text-indigo-400" />
        <div>
          <h1 className="text-2xl font-semibold text-slate-100">Team Workspaces &amp; Collaborative Reviews</h1>
          <p className="text-xs text-slate-400">
            Manage workspaces, invitations, least-privilege roles, project sharing, and review sign-offs
          </p>
        </div>
      </div>

      {message && (
        <div className="rounded-xl border border-emerald-500/30 bg-emerald-950/30 px-4 py-3 text-xs text-emerald-200 flex items-center gap-2">
          <CheckCircle2 className="h-4 w-4 shrink-0 text-emerald-400" />
          <span>{message}</span>
        </div>
      )}

      {error && (
        <div className="rounded-xl border border-rose-500/30 bg-rose-950/30 px-4 py-3 text-xs text-rose-200">
          {error}
        </div>
      )}

      <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
        <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
          <h2 className="text-sm font-semibold text-slate-100">Workspaces &amp; Invitations</h2>
          <form onSubmit={handleCreateWorkspace} className="flex gap-2">
            <input
              type="text"
              value={workspaceName}
              onChange={(e) => setWorkspaceName(e.target.value)}
              placeholder="New workspace name..."
              className="flex-1 rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-xs text-slate-100"
            />
            <button
              type="submit"
              className="rounded-lg bg-indigo-600 hover:bg-indigo-500 px-3.5 py-2 text-xs font-medium text-white cursor-pointer"
            >
              Create Workspace
            </button>
          </form>

          <form onSubmit={handleAccept} className="flex gap-2">
            <input
              type="text"
              value={acceptToken}
              onChange={(e) => setAcceptToken(e.target.value)}
              placeholder="Paste invitation token to join..."
              className="flex-1 rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-xs text-slate-100"
            />
            <button
              type="submit"
              className="rounded-lg border border-sky-500/40 bg-sky-500/15 px-3.5 py-2 text-xs font-medium text-sky-200 cursor-pointer"
            >
              Accept Invite
            </button>
          </form>

          {activeWs && (
            <div className="space-y-3 pt-2 border-t border-slate-800">
              <div className="flex items-center justify-between text-xs">
                <span className="font-semibold text-slate-200">{activeWs.name} ({activeWs.myRole})</span>
                <span className="text-slate-400">{activeWs.members.length} member(s)</span>
              </div>

              <form onSubmit={handleInvite} className="flex flex-wrap gap-2">
                <input
                  type="email"
                  value={inviteEmail}
                  onChange={(e) => setInviteEmail(e.target.value)}
                  placeholder="Colleague email..."
                  className="flex-1 min-w-44 rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
                />
                <select
                  aria-label="Invite role"
                  value={inviteRole}
                  onChange={(e) => setInviteRole(e.target.value)}
                  className="rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-xs text-slate-100"
                >
                  <option value="Viewer">Viewer</option>
                  <option value="Reviewer">Reviewer</option>
                  <option value="Editor">Editor</option>
                  <option value="Admin">Admin</option>
                </select>
                <button
                  type="submit"
                  className="inline-flex items-center gap-1 rounded-lg bg-emerald-600 hover:bg-emerald-500 px-3 py-1.5 text-xs font-medium text-white cursor-pointer"
                >
                  <UserPlus className="h-3.5 w-3.5" />
                  Invite
                </button>
              </form>

              <div className="space-y-1.5">
                {activeWs.members.map((m) => (
                  <div
                    key={m.id}
                    className="flex items-center justify-between rounded border border-slate-800 bg-slate-950/60 px-3 py-2 text-xs"
                  >
                    <span className="text-slate-200">{m.email}</span>
                    <select
                      aria-label={`Role for ${m.email}`}
                      value={m.role}
                      disabled={m.role === 'Owner'}
                      onChange={(e) =>
                        roleMutation.mutate({ wsId: activeWs.id, userId: m.userId, role: e.target.value })
                      }
                      className="rounded border border-slate-700 bg-slate-900 px-2 py-1 text-[11px] text-slate-200"
                    >
                      <option value="Owner">Owner</option>
                      <option value="Admin">Admin</option>
                      <option value="Reviewer">Reviewer</option>
                      <option value="Editor">Editor</option>
                      <option value="Viewer">Viewer</option>
                    </select>
                  </div>
                ))}
              </div>
            </div>
          )}
        </section>

        <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
          <div className="flex items-center gap-2">
            <ClipboardCheck className="h-4 w-4 text-amber-400" />
            <h2 className="text-sm font-semibold text-slate-100">Project Sharing &amp; Review Assignments</h2>
          </div>

          <div className="flex flex-wrap gap-2">
            <select
              aria-label="Select project"
              value={selectedProjectId}
              onChange={(e) => setSelectedProjectId(e.target.value)}
              className="flex-1 rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-xs text-slate-100"
            >
              <option value="">Select a project...</option>
              {projects.map((p) => (
                <option key={p.id} value={p.id}>
                  {p.name}
                </option>
              ))}
            </select>
            <button
              type="button"
              disabled={!selectedProjectId || !activeWs || shareMutation.isPending}
              onClick={() => {
                if (activeWs && !selectedWsId) setSelectedWsId(activeWs.id);
                shareMutation.mutate();
              }}
              className="inline-flex items-center gap-1 rounded-lg border border-indigo-500/40 bg-indigo-500/15 px-3 py-2 text-xs font-medium text-indigo-200 cursor-pointer"
            >
              <Share2 className="h-3.5 w-3.5" />
              Share to Workspace
            </button>
          </div>

          {selectedProjectId && activeWs && (
            <div className="space-y-2 pt-2 border-t border-slate-800">
              <div className="flex flex-wrap gap-2">
                <select
                  aria-label="Select assignee"
                  value={assigneeUserId}
                  onChange={(e) => setAssigneeUserId(e.target.value)}
                  className="rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-xs text-slate-100"
                >
                  <option value="">Assignee...</option>
                  {activeWs.members.map((m) => (
                    <option key={m.userId} value={m.userId}>
                      {m.email} ({m.role})
                    </option>
                  ))}
                </select>
                <input
                  type="text"
                  value={reviewTitle}
                  onChange={(e) => setReviewTitle(e.target.value)}
                  placeholder="Review task title..."
                  className="flex-1 rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
                />
                <button
                  type="button"
                  disabled={!assigneeUserId || !reviewTitle.trim()}
                  onClick={() => createReviewMutation.mutate()}
                  className="rounded-lg bg-amber-600 hover:bg-amber-500 px-3 py-1.5 text-xs font-medium text-white cursor-pointer"
                >
                  Assign Review
                </button>
              </div>

              <div className="space-y-2">
                {(reviewsQuery.data ?? []).map((rev) => (
                  <div
                    key={rev.id}
                    className="rounded-lg border border-slate-800 bg-slate-950/60 p-3 flex flex-wrap items-center justify-between gap-2 text-xs"
                  >
                    <div>
                      <div className="font-medium text-slate-200">{rev.title}</div>
                      <div className="text-[11px] text-slate-400">
                        Assignee: {rev.assigneeEmail} • Status: {rev.status}
                      </div>
                    </div>
                    <div className="flex gap-1.5">
                      <button
                        type="button"
                        onClick={() =>
                          reviewStatusMutation.mutate({ assignmentId: rev.id, status: 'Approved' })
                        }
                        className="rounded bg-emerald-600/80 hover:bg-emerald-600 px-2.5 py-1 text-[11px] text-white cursor-pointer"
                      >
                        Approve
                      </button>
                      <button
                        type="button"
                        onClick={() =>
                          reviewStatusMutation.mutate({ assignmentId: rev.id, status: 'ChangesRequested' })
                        }
                        className="rounded bg-rose-600/80 hover:bg-rose-600 px-2.5 py-1 text-[11px] text-white cursor-pointer"
                      >
                        Request Changes
                      </button>
                    </div>
                  </div>
                ))}
              </div>
            </div>
          )}
        </section>
      </div>
    </div>
  );
}
