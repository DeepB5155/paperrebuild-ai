import { apiRequest } from './apiClient';
import type {
  AbuseReportDto,
  AccountDeletionReceiptDto,
  AdminOverviewDto,
  AdminProjectSummaryDto,
  AdminUserSummaryDto,
  ApiDocsSummaryDto,
  AuditLogEntryDto,
  BillingDashboardDto,
  BillingReconciliationReportDto,
  CheckoutSessionDto,
  ComplianceDataExportDto,
  CreateApiKeyResponse,
  ExternalApiKeyDto,
  ProjectShareDto,
  ReviewAssignmentDto,
  TeamInvitationDto,
  TeamMemberDto,
  TeamWorkspaceDto,
} from '../types/commercial';

export function fetchBillingDashboard(): Promise<BillingDashboardDto> {
  return apiRequest<BillingDashboardDto>('/api/v1/billing/dashboard');
}

export function createCheckoutSession(planCode: string): Promise<CheckoutSessionDto> {
  return apiRequest<CheckoutSessionDto>('/api/v1/billing/checkout', {
    method: 'POST',
    body: JSON.stringify({ planCode }),
  });
}

export function fetchBillingReconciliation(): Promise<BillingReconciliationReportDto> {
  return apiRequest<BillingReconciliationReportDto>('/api/v1/billing/reconciliation');
}

export function fetchWorkspaces(): Promise<TeamWorkspaceDto[]> {
  return apiRequest<TeamWorkspaceDto[]>('/api/v1/teams');
}

export function createWorkspace(name: string): Promise<TeamWorkspaceDto> {
  return apiRequest<TeamWorkspaceDto>('/api/v1/teams', {
    method: 'POST',
    body: JSON.stringify({ name }),
  });
}

export function inviteTeamMember(
  workspaceId: string,
  email: string,
  role: string,
): Promise<TeamInvitationDto> {
  return apiRequest<TeamInvitationDto>(`/api/v1/teams/${workspaceId}/invitations`, {
    method: 'POST',
    body: JSON.stringify({ email, role }),
  });
}

export function acceptTeamInvitation(token: string): Promise<TeamWorkspaceDto> {
  return apiRequest<TeamWorkspaceDto>('/api/v1/teams/invitations/accept', {
    method: 'POST',
    body: JSON.stringify({ token }),
  });
}

export function updateTeamMemberRole(
  workspaceId: string,
  memberUserId: string,
  role: string,
): Promise<TeamMemberDto> {
  return apiRequest<TeamMemberDto>(
    `/api/v1/teams/${workspaceId}/members/${memberUserId}/role`,
    {
      method: 'PATCH',
      body: JSON.stringify({ role }),
    },
  );
}

export function shareProjectWithWorkspace(
  projectId: string,
  workspaceId: string,
  minimumRole = 'Viewer',
): Promise<ProjectShareDto> {
  return apiRequest<ProjectShareDto>(`/api/v1/projects/${projectId}/shares`, {
    method: 'POST',
    body: JSON.stringify({ workspaceId, minimumRole }),
  });
}

export function fetchProjectReviews(projectId: string): Promise<ReviewAssignmentDto[]> {
  return apiRequest<ReviewAssignmentDto[]>(`/api/v1/projects/${projectId}/reviews`);
}

export function createReviewAssignment(
  projectId: string,
  payload: { assigneeUserId: string; title: string; notes?: string },
): Promise<ReviewAssignmentDto> {
  return apiRequest<ReviewAssignmentDto>(`/api/v1/projects/${projectId}/reviews`, {
    method: 'POST',
    body: JSON.stringify(payload),
  });
}

export function updateReviewStatus(
  projectId: string,
  assignmentId: string,
  status: string,
  decisionNote?: string,
): Promise<ReviewAssignmentDto> {
  return apiRequest<ReviewAssignmentDto>(
    `/api/v1/projects/${projectId}/reviews/${assignmentId}`,
    {
      method: 'PATCH',
      body: JSON.stringify({ status, decisionNote }),
    },
  );
}

export function fetchApiKeys(): Promise<ExternalApiKeyDto[]> {
  return apiRequest<ExternalApiKeyDto[]>('/api/v1/api-keys');
}

export function createApiKey(
  name: string,
  scopes: string[],
  rateLimitPerMinute = 60,
): Promise<CreateApiKeyResponse> {
  return apiRequest<CreateApiKeyResponse>('/api/v1/api-keys', {
    method: 'POST',
    body: JSON.stringify({ name, scopes, rateLimitPerMinute }),
  });
}

export function revokeApiKey(keyId: string): Promise<void> {
  return apiRequest<void>(`/api/v1/api-keys/${keyId}`, { method: 'DELETE' });
}

export function fetchDeveloperDocs(): Promise<ApiDocsSummaryDto> {
  return apiRequest<ApiDocsSummaryDto>('/api/v1/developer/docs');
}

export function exportPersonalData(): Promise<ComplianceDataExportDto> {
  return apiRequest<ComplianceDataExportDto>('/api/v1/compliance/data-export');
}

export function deleteAccount(
  confirmEmail: string,
  password: string,
): Promise<AccountDeletionReceiptDto> {
  return apiRequest<AccountDeletionReceiptDto>('/api/v1/compliance/delete-account', {
    method: 'POST',
    body: JSON.stringify({ confirmEmail, password }),
  });
}

export function fetchAdminOverview(): Promise<AdminOverviewDto> {
  return apiRequest<AdminOverviewDto>('/api/v1/admin/overview');
}

export function fetchAdminUsers(): Promise<AdminUserSummaryDto[]> {
  return apiRequest<AdminUserSummaryDto[]>('/api/v1/admin/users');
}

export function updateAdminUser(
  targetUserId: string,
  payload: { isActive?: boolean; isAbuseFlagged?: boolean; abuseNotes?: string | null },
): Promise<AdminUserSummaryDto> {
  return apiRequest<AdminUserSummaryDto>(`/api/v1/admin/users/${targetUserId}`, {
    method: 'PATCH',
    body: JSON.stringify(payload),
  });
}

export function fetchAdminProjects(): Promise<AdminProjectSummaryDto[]> {
  return apiRequest<AdminProjectSummaryDto[]>('/api/v1/admin/projects');
}

export function fetchAdminAbuseReports(): Promise<AbuseReportDto[]> {
  return apiRequest<AbuseReportDto[]>('/api/v1/admin/abuse-reports');
}

export function resolveAbuseReport(
  reportId: string,
  status: string,
  resolutionAction: string,
  suspendTargetUser = false,
): Promise<AbuseReportDto> {
  return apiRequest<AbuseReportDto>(`/api/v1/admin/abuse-reports/${reportId}`, {
    method: 'PATCH',
    body: JSON.stringify({ status, resolutionAction, suspendTargetUser }),
  });
}

export function fetchAdminAuditLogs(limit = 100): Promise<AuditLogEntryDto[]> {
  return apiRequest<AuditLogEntryDto[]>(`/api/v1/admin/audit-logs?limit=${limit}`);
}
