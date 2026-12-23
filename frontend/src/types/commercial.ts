import type { ProjectDetail } from './projects';
import type { UserDto } from './auth';

export interface PlanEntitlementDto {
  maxStorageBytes: number;
  maxPagesPerMonth: number;
  maxAiOperationsPerMonth: number;
  maxExportsPerMonth: number;
  maxTeamMembers: number;
  maxApiKeys: number;
  searchablePdfEnabled: boolean;
  groundedQaEnabled: boolean;
  aiRestorationEnabled: boolean;
  batchScaleEnabled: boolean;
  priorityQueueEnabled: boolean;
}

export interface PlanCatalogItemDto {
  planCode: string;
  name: string;
  monthlyPriceCents: number;
  currency: string;
  description: string;
  entitlements: PlanEntitlementDto;
}

export interface UserSubscriptionDto {
  id: string;
  userId: string;
  planCode: string;
  planName: string;
  status: string;
  provider: string;
  providerCustomerId: string;
  providerSubscriptionId: string | null;
  monthlyPriceCents: number;
  currentPeriodStart: string;
  currentPeriodEnd: string;
  cancelAtPeriodEnd: boolean;
  entitlements: PlanEntitlementDto;
}

export interface UsageSummaryDto {
  storageBytesUsed: number;
  pagesProcessedThisMonth: number;
  aiOperationsThisMonth: number;
  exportsThisMonth: number;
  apiRequestsThisMonth: number;
  activeApiKeysCount: number;
  teamMembersCount: number;
}

export interface BillingInvoiceDto {
  id: string;
  planCode: string;
  amountCents: number;
  currency: string;
  status: string;
  providerCheckoutId: string;
  providerInvoiceId: string | null;
  reconciledByWebhookEventId: string | null;
  reconciledAt: string | null;
  issuedAt: string;
  paidAt: string | null;
}

export interface BillingDashboardDto {
  subscription: UserSubscriptionDto;
  usage: UsageSummaryDto;
  availablePlans: PlanCatalogItemDto[];
  invoices: BillingInvoiceDto[];
}

export interface CheckoutSessionDto {
  invoiceId: string;
  checkoutId: string;
  planCode: string;
  amountCents: number;
  currency: string;
  status: string;
  provider: string;
  sessionUrl: string;
}

export interface BillingReconciliationReportDto {
  totalInvoices: number;
  paidInvoices: number;
  reconciledInvoices: number;
  unreconciledPaidInvoices: number;
  verifiedWebhookEventsCount: number;
  duplicateEventsIgnoredCount: number;
  isBalanced: boolean;
  generatedAt: string;
}

export interface TeamMemberDto {
  id: string;
  userId: string;
  email: string;
  displayName: string | null;
  role: string;
  joinedAt: string;
}

export interface TeamInvitationDto {
  id: string;
  workspaceId: string;
  workspaceName: string;
  invitedEmail: string;
  role: string;
  status: string;
  expiresAt: string;
  createdAt: string;
  devInviteToken?: string | null;
}

export interface TeamWorkspaceDto {
  id: string;
  name: string;
  slug: string;
  ownerUserId: string;
  myRole: string;
  members: TeamMemberDto[];
  pendingInvitations: TeamInvitationDto[];
  createdAt: string;
}

export interface ProjectShareDto {
  id: string;
  projectId: string;
  workspaceId: string;
  workspaceName: string;
  minimumRole: string;
  createdAt: string;
}

export interface ReviewAssignmentDto {
  id: string;
  projectId: string;
  pageId: string | null;
  assigneeUserId: string;
  assigneeEmail: string;
  assignedByUserId: string;
  title: string;
  notes: string | null;
  status: string;
  decisionNote: string | null;
  dueAt: string | null;
  reviewedAt: string | null;
  createdAt: string;
  updatedAt: string;
}

export interface AdminOverviewDto {
  totalUsers: number;
  activeUsers: number;
  suspendedUsers: number;
  flaggedUsers: number;
  totalProjects: number;
  totalJobs: number;
  failedJobs: number;
  totalStorageBytes: number;
  activePaidSubscriptions: number;
  monthlyRecurringRevenueCents: number;
  openAbuseReports: number;
  generatedAt: string;
}

export interface AdminUserSummaryDto {
  id: string;
  email: string;
  displayName: string | null;
  platformRole: string;
  isActive: boolean;
  isAbuseFlagged: boolean;
  abuseNotes: string | null;
  planCode: string;
  projectCount: number;
  storageBytesUsed: number;
  createdAt: string;
}

export interface AdminProjectSummaryDto {
  id: string;
  name: string;
  ownerUserId: string;
  ownerEmail: string;
  status: string;
  pageCount: number;
  storageBytesUsed: number;
  updatedAt: string;
}

export interface AbuseReportDto {
  id: string;
  reporterUserId: string | null;
  targetUserId: string | null;
  targetProjectId: string | null;
  category: string;
  description: string;
  status: string;
  resolutionAction: string | null;
  reviewedByAdminUserId: string | null;
  reviewedAt: string | null;
  createdAt: string;
}

export interface AuditLogEntryDto {
  id: string;
  userId: string | null;
  projectId: string | null;
  action: string;
  entityType: string;
  entityId: string | null;
  metadataJson: string;
  correlationId: string | null;
  createdAt: string;
}

export interface ExternalApiKeyDto {
  id: string;
  name: string;
  keyPrefix: string;
  scopes: string[];
  rateLimitPerMinute: number;
  requestsUsedTotal: number;
  lastUsedAt: string | null;
  expiresAt: string | null;
  revokedAt: string | null;
  createdAt: string;
}

export interface CreateApiKeyResponse {
  apiKey: ExternalApiKeyDto;
  plaintextSecretKey: string;
}

export interface ApiDocsEndpointDto {
  method: string;
  path: string;
  authMode: string;
  requiredScope: string;
  description: string;
}

export interface ApiDocsSummaryDto {
  version: string;
  authHeader: string;
  bearerHeader: string;
  webhookSignatureHeader: string;
  availableScopes: string[];
  endpoints: ApiDocsEndpointDto[];
}

export interface ComplianceDataExportDto {
  exportedAt: string;
  profile: UserDto;
  subscription: UserSubscriptionDto;
  usage: UsageSummaryDto;
  projects: ProjectDetail[];
  workspaces: TeamWorkspaceDto[];
  invoices: BillingInvoiceDto[];
  apiKeys: ExternalApiKeyDto[];
  recentAuditEvents: AuditLogEntryDto[];
  removedOriginalSecretsCount: number;
}

export interface AccountDeletionReceiptDto {
  deletedUserId: string;
  anonymizedEmailHash: string;
  deletedProjectsCount: number;
  deletedStorageObjectsCount: number;
  revokedTokensAndKeysCount: number;
  deletedAt: string;
}
