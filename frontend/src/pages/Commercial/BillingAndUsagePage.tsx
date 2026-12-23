import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { CheckCircle2, CreditCard, ShieldCheck } from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import {
  createCheckoutSession,
  fetchBillingDashboard,
  fetchBillingReconciliation,
} from '../../services/commercialApi';

export function BillingAndUsagePage() {
  const queryClient = useQueryClient();
  const [statusMessage, setStatusMessage] = useState<string | null>(null);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  const dashboardQuery = useQuery({
    queryKey: ['billing-dashboard'],
    queryFn: fetchBillingDashboard,
  });

  const reconciliationQuery = useQuery({
    queryKey: ['billing-reconciliation'],
    queryFn: fetchBillingReconciliation,
  });

  const checkoutMutation = useMutation({
    mutationFn: (planCode: string) => createCheckoutSession(planCode),
    onSuccess: (session) => {
      setErrorMessage(null);
      setStatusMessage(
        `Checkout session ${session.checkoutId} created for ${session.planCode.toUpperCase()} ($${(session.amountCents / 100).toFixed(2)} ${session.currency}). Pending webhook reconciliation.`,
      );
      void queryClient.invalidateQueries({ queryKey: ['billing-dashboard'] });
      void queryClient.invalidateQueries({ queryKey: ['billing-reconciliation'] });
    },
    onError: (err) => {
      setStatusMessage(null);
      setErrorMessage(err instanceof ApiClientError ? err.message : 'Unable to start checkout.');
    },
  });

  if (dashboardQuery.isLoading) {
    return <div className="p-6 text-sm text-slate-400">Loading billing and metered usage...</div>;
  }

  const dash = dashboardQuery.data;
  if (!dash) {
    return <div className="p-6 text-sm text-rose-300">Unable to load billing dashboard.</div>;
  }

  const recon = reconciliationQuery.data;
  const sub = dash.subscription;
  const usage = dash.usage;
  const mbUsed = (usage.storageBytesUsed / (1024 * 1024)).toFixed(2);
  const gbLimit = (sub.entitlements.maxStorageBytes / (1024 * 1024 * 1024)).toFixed(0);

  return (
    <div className="max-w-6xl mx-auto space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div className="flex items-center gap-3">
          <CreditCard className="h-6 w-6 text-emerald-400" />
          <div>
            <h1 className="text-2xl font-semibold text-slate-100">Subscription, Plans &amp; Metered Usage</h1>
            <p className="text-xs text-slate-400">
              Plan entitlements, resource metering, invoice history, and webhook reconciliation
            </p>
          </div>
        </div>
        <span className="rounded-full border border-emerald-500/40 bg-emerald-500/15 px-3 py-1 text-xs font-medium text-emerald-200">
          Active Plan: {sub.planName} ({sub.status})
        </span>
      </div>

      {statusMessage && (
        <div className="rounded-xl border border-emerald-500/30 bg-emerald-950/30 px-4 py-3 text-xs text-emerald-200 flex items-center gap-2">
          <CheckCircle2 className="h-4 w-4 text-emerald-400 shrink-0" />
          <span>{statusMessage}</span>
        </div>
      )}

      {errorMessage && (
        <div className="rounded-xl border border-rose-500/30 bg-rose-950/30 px-4 py-3 text-xs text-rose-200">
          {errorMessage}
        </div>
      )}

      {/* Usage metering summary */}
      <section className="grid grid-cols-2 lg:grid-cols-4 gap-4">
        <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-1">
          <span className="text-xs text-slate-400">Storage Used</span>
          <div className="text-lg font-semibold text-slate-100">{mbUsed} MB</div>
          <div className="text-[11px] text-slate-500">Quota: {gbLimit} GB</div>
        </div>
        <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-1">
          <span className="text-xs text-slate-400">Processing Jobs (Month)</span>
          <div className="text-lg font-semibold text-slate-100">{usage.pagesProcessedThisMonth}</div>
          <div className="text-[11px] text-slate-500">Quota: {sub.entitlements.maxPagesPerMonth}/mo</div>
        </div>
        <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-1">
          <span className="text-xs text-slate-400">AI &amp; Search Operations</span>
          <div className="text-lg font-semibold text-slate-100">{usage.aiOperationsThisMonth}</div>
          <div className="text-[11px] text-slate-500">Quota: {sub.entitlements.maxAiOperationsPerMonth}/mo</div>
        </div>
        <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-4 space-y-1">
          <span className="text-xs text-slate-400">Exports &amp; API Calls</span>
          <div className="text-lg font-semibold text-slate-100">
            {usage.exportsThisMonth} / {usage.apiRequestsThisMonth} API
          </div>
          <div className="text-[11px] text-slate-500">Export Quota: {sub.entitlements.maxExportsPerMonth}/mo</div>
        </div>
      </section>

      {/* Plans catalog */}
      <section className="grid grid-cols-1 md:grid-cols-3 gap-4">
        {dash.availablePlans.map((plan) => {
          const isCurrent = plan.planCode === sub.planCode;
          return (
            <div
              key={plan.planCode}
              className={`rounded-xl border p-5 space-y-4 ${
                isCurrent ? 'border-emerald-500/50 bg-emerald-950/20' : 'border-slate-800 bg-slate-900/60'
              }`}
            >
              <div className="flex items-center justify-between">
                <h2 className="text-base font-semibold text-slate-100">{plan.name}</h2>
                <span className="text-sm font-bold text-emerald-300">
                  ${(plan.monthlyPriceCents / 100).toFixed(0)}/mo
                </span>
              </div>
              <p className="text-xs text-slate-400">{plan.description}</p>
              <ul className="text-xs text-slate-300 space-y-1">
                <li>Max Team Seats: {plan.entitlements.maxTeamMembers}</li>
                <li>Max API Keys: {plan.entitlements.maxApiKeys}</li>
                <li>Searchable PDF &amp; Grounded Q&amp;A: {plan.entitlements.searchablePdfEnabled ? 'Included' : 'Pro/Team'}</li>
                <li>Opt-in AI Restoration: {plan.entitlements.aiRestorationEnabled ? 'Included' : 'Pro/Team'}</li>
              </ul>
              <button
                type="button"
                disabled={isCurrent || plan.monthlyPriceCents <= 0 || checkoutMutation.isPending}
                onClick={() => checkoutMutation.mutate(plan.planCode)}
                className="w-full rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:bg-slate-800 disabled:text-slate-500 px-3 py-2 text-xs font-medium text-white transition cursor-pointer"
              >
                {isCurrent ? 'Current Plan' : plan.monthlyPriceCents <= 0 ? 'Free Base Plan' : `Upgrade to ${plan.name}`}
              </button>
            </div>
          );
        })}
      </section>

      {/* Invoices & Reconciliation */}
      <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
        <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-3">
          <h2 className="text-sm font-semibold text-slate-100">Invoices ({dash.invoices.length})</h2>
          {dash.invoices.length === 0 ? (
            <p className="text-xs text-slate-400">No invoices issued yet.</p>
          ) : (
            <div className="space-y-2">
              {dash.invoices.map((inv) => (
                <div
                  key={inv.id}
                  className="rounded-lg border border-slate-800 bg-slate-950/60 p-3 flex items-center justify-between text-xs"
                >
                  <div>
                    <div className="font-medium text-slate-200">
                      {inv.planCode.toUpperCase()} — ${(inv.amountCents / 100).toFixed(2)} {inv.currency}
                    </div>
                    <div className="text-[11px] text-slate-500">
                      Checkout: {inv.providerCheckoutId}
                      {inv.reconciledByWebhookEventId ? ` • Event: ${inv.reconciledByWebhookEventId}` : ''}
                    </div>
                  </div>
                  <span
                    className={`rounded-full px-2 py-0.5 text-[11px] font-medium ${
                      inv.status === 'paid'
                        ? 'bg-emerald-500/20 text-emerald-300'
                        : 'bg-amber-500/20 text-amber-300'
                    }`}
                  >
                    {inv.status}
                  </span>
                </div>
              ))}
            </div>
          )}
        </section>

        <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-3">
          <div className="flex items-center gap-2">
            <ShieldCheck className="h-4 w-4 text-emerald-400" />
            <h2 className="text-sm font-semibold text-slate-100">Provider Webhook Reconciliation</h2>
          </div>
          {recon ? (
            <div className="grid grid-cols-2 gap-3 text-xs">
              <div className="rounded border border-slate-800 bg-slate-950/60 p-3">
                <span className="text-slate-400">Status</span>
                <div className={recon.isBalanced ? 'text-emerald-300 font-semibold' : 'text-rose-300 font-semibold'}>
                  {recon.isBalanced ? 'Balanced (0 discrepancies)' : `${recon.unreconciledPaidInvoices} Unreconciled`}
                </div>
              </div>
              <div className="rounded border border-slate-800 bg-slate-950/60 p-3">
                <span className="text-slate-400">Verified Webhook Events</span>
                <div className="text-slate-100 font-semibold">
                  {recon.verifiedWebhookEventsCount} ({recon.duplicateEventsIgnoredCount} replays ignored)
                </div>
              </div>
            </div>
          ) : (
            <p className="text-xs text-slate-400">Loading reconciliation report...</p>
          )}
        </section>
      </div>
    </div>
  );
}
