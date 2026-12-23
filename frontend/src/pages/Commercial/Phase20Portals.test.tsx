import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { BillingAndUsagePage } from './BillingAndUsagePage';
import { TeamsAndReviewsPage } from './TeamsAndReviewsPage';
import { DeveloperApiPage } from './DeveloperApiPage';
import { AdminPortalPage } from './AdminPortalPage';
import * as commercialApi from '../../services/commercialApi';
import * as projectsApi from '../../services/projectsApi';

vi.mock('../../services/commercialApi');
vi.mock('../../services/projectsApi');

function renderWithQuery(ui: React.ReactElement) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={qc}>
      <MemoryRouter>{ui}</MemoryRouter>
    </QueryClientProvider>,
  );
}

describe('Phase 20 Commercial Portals', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('renders billing plans, usage metrics, reconciliation, and triggers checkout', async () => {
    vi.mocked(commercialApi.fetchBillingDashboard).mockResolvedValue({
      subscription: {
        id: 'sub1',
        userId: 'u1',
        planCode: 'free',
        planName: 'Starter',
        status: 'active',
        provider: 'stripe_compatible',
        providerCustomerId: 'cus_1',
        providerSubscriptionId: null,
        monthlyPriceCents: 0,
        currentPeriodStart: '2026-12-01T00:00:00Z',
        currentPeriodEnd: '2027-01-01T00:00:00Z',
        cancelAtPeriodEnd: false,
        entitlements: {
          maxStorageBytes: 1073741824,
          maxPagesPerMonth: 50,
          maxAiOperationsPerMonth: 200,
          maxExportsPerMonth: 20,
          maxTeamMembers: 3,
          maxApiKeys: 2,
          searchablePdfEnabled: false,
          groundedQaEnabled: false,
          aiRestorationEnabled: false,
          batchScaleEnabled: false,
          priorityQueueEnabled: false,
        },
      },
      usage: {
        storageBytesUsed: 1048576,
        pagesProcessedThisMonth: 5,
        aiOperationsThisMonth: 12,
        exportsThisMonth: 2,
        apiRequestsThisMonth: 40,
        activeApiKeysCount: 1,
        teamMembersCount: 1,
      },
      availablePlans: [
        {
          planCode: 'free',
          name: 'Starter',
          monthlyPriceCents: 0,
          currency: 'USD',
          description: 'Starter plan',
          entitlements: {
            maxStorageBytes: 1073741824,
            maxPagesPerMonth: 50,
            maxAiOperationsPerMonth: 200,
            maxExportsPerMonth: 20,
            maxTeamMembers: 3,
            maxApiKeys: 2,
            searchablePdfEnabled: false,
            groundedQaEnabled: false,
            aiRestorationEnabled: false,
            batchScaleEnabled: false,
            priorityQueueEnabled: false,
          },
        },
        {
          planCode: 'pro',
          name: 'Pro Researcher',
          monthlyPriceCents: 2900,
          currency: 'USD',
          description: 'Pro plan',
          entitlements: {
            maxStorageBytes: 26843545600,
            maxPagesPerMonth: 1000,
            maxAiOperationsPerMonth: 5000,
            maxExportsPerMonth: 500,
            maxTeamMembers: 10,
            maxApiKeys: 10,
            searchablePdfEnabled: true,
            groundedQaEnabled: true,
            aiRestorationEnabled: true,
            batchScaleEnabled: true,
            priorityQueueEnabled: false,
          },
        },
      ],
      invoices: [],
    });
    vi.mocked(commercialApi.fetchBillingReconciliation).mockResolvedValue({
      totalInvoices: 1,
      paidInvoices: 1,
      reconciledInvoices: 1,
      unreconciledPaidInvoices: 0,
      verifiedWebhookEventsCount: 1,
      duplicateEventsIgnoredCount: 1,
      isBalanced: true,
      generatedAt: '2026-12-16T00:00:00Z',
    });
    vi.mocked(commercialApi.createCheckoutSession).mockResolvedValue({
      invoiceId: 'inv1',
      checkoutId: 'cs_test_1',
      planCode: 'pro',
      amountCents: 2900,
      currency: 'USD',
      status: 'pending',
      provider: 'stripe_compatible',
      sessionUrl: 'https://checkout.local/cs_test_1',
    });

    renderWithQuery(<BillingAndUsagePage />);
    expect(await screen.findByText(/Balanced \(0 discrepancies\)/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Upgrade to Pro Researcher/i }));
    await waitFor(() => expect(commercialApi.createCheckoutSession).toHaveBeenCalledWith('pro'));
  });

  it('renders Teams workspaces, invitations, Developer API keys, and Admin abuse queue', async () => {
    vi.mocked(commercialApi.fetchWorkspaces).mockResolvedValue([
      {
        id: 'ws1',
        name: 'Archival Guild',
        slug: 'archival-guild',
        ownerUserId: 'u1',
        myRole: 'Owner',
        members: [
          {
            id: 'm1',
            userId: 'u1',
            email: 'owner@example.local',
            displayName: 'Owner',
            role: 'Owner',
            joinedAt: '2026-12-16T00:00:00Z',
          },
        ],
        pendingInvitations: [],
        createdAt: '2026-12-16T00:00:00Z',
      },
    ]);
    vi.mocked(projectsApi.fetchProjects).mockResolvedValue({
      items: [],
      page: 1,
      pageSize: 50,
      totalCount: 0,
      totalPages: 0,
      hasNextPage: false,
      hasPreviousPage: false,
    });
    renderWithQuery(<TeamsAndReviewsPage />);
    expect(await screen.findByText(/Archival Guild \(Owner\)/)).toBeInTheDocument();

    vi.mocked(commercialApi.fetchApiKeys).mockResolvedValue([]);
    vi.mocked(commercialApi.fetchDeveloperDocs).mockResolvedValue({
      version: 'v1',
      authHeader: 'X-API-Key: prb_live_...',
      bearerHeader: 'Authorization: Bearer <jwt>',
      webhookSignatureHeader: 'X-Billing-Signature: t=<unix_ts>,v1=<hmac_sha256_hex>',
      availableScopes: ['projects:read'],
      endpoints: [
        {
          method: 'GET',
          path: '/api/v1/projects',
          authMode: 'Bearer or X-API-Key',
          requiredScope: 'projects:read',
          description: 'List owned and shared projects.',
        },
      ],
    });
    renderWithQuery(<DeveloperApiPage />);
    expect(await screen.findByText(/GET \/api\/v1\/projects/)).toBeInTheDocument();

    vi.mocked(commercialApi.fetchAdminOverview).mockResolvedValue({
      totalUsers: 5,
      activeUsers: 4,
      suspendedUsers: 1,
      flaggedUsers: 1,
      totalProjects: 8,
      totalJobs: 15,
      failedJobs: 0,
      totalStorageBytes: 2048000,
      activePaidSubscriptions: 2,
      monthlyRecurringRevenueCents: 12800,
      openAbuseReports: 1,
      generatedAt: '2026-12-16T00:00:00Z',
    });
    vi.mocked(commercialApi.fetchAdminUsers).mockResolvedValue([]);
    vi.mocked(commercialApi.fetchAdminAbuseReports).mockResolvedValue([
      {
        id: 'ab1',
        reporterUserId: 'u1',
        targetUserId: 'u2',
        targetProjectId: null,
        category: 'quota_abuse',
        description: 'Automated scraping spike',
        status: 'Open',
        resolutionAction: null,
        reviewedByAdminUserId: null,
        reviewedAt: null,
        createdAt: '2026-12-16T00:00:00Z',
      },
    ]);
    vi.mocked(commercialApi.fetchAdminAuditLogs).mockResolvedValue([]);
    renderWithQuery(<AdminPortalPage />);
    expect(await screen.findByText(/Automated scraping spike/)).toBeInTheDocument();
  });
});
