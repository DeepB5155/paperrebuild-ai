import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState, type FormEvent } from 'react';
import { BookOpen, KeyRound, Trash2 } from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import {
  createApiKey,
  fetchApiKeys,
  fetchDeveloperDocs,
  revokeApiKey,
} from '../../services/commercialApi';

export function DeveloperApiPage() {
  const queryClient = useQueryClient();
  const [name, setName] = useState('');
  const [rateLimit, setRateLimit] = useState(60);
  const [newSecret, setNewSecret] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const keysQuery = useQuery({
    queryKey: ['external-api-keys'],
    queryFn: fetchApiKeys,
  });

  const docsQuery = useQuery({
    queryKey: ['developer-docs'],
    queryFn: fetchDeveloperDocs,
  });

  const createMutation = useMutation({
    mutationFn: () => createApiKey(name.trim(), ['projects:read', 'intelligence:search', 'exports:read'], rateLimit),
    onSuccess: (res) => {
      setError(null);
      setName('');
      setNewSecret(res.plaintextSecretKey);
      void queryClient.invalidateQueries({ queryKey: ['external-api-keys'] });
    },
    onError: (err) => setError(err instanceof ApiClientError ? err.message : 'Unable to create API key.'),
  });

  const revokeMutation = useMutation({
    mutationFn: (id: string) => revokeApiKey(id),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: ['external-api-keys'] }),
  });

  function handleCreate(e: FormEvent) {
    e.preventDefault();
    if (!name.trim()) return;
    createMutation.mutate();
  }

  return (
    <div className="max-w-6xl mx-auto space-y-6">
      <div className="flex items-center gap-3">
        <KeyRound className="h-6 w-6 text-sky-400" />
        <div>
          <h1 className="text-2xl font-semibold text-slate-100">External API Keys &amp; Developer Docs</h1>
          <p className="text-xs text-slate-400">
            Scoped API tokens, per-minute rate quotas, usage counters, and REST API documentation
          </p>
        </div>
      </div>

      {error && (
        <div className="rounded-xl border border-rose-500/30 bg-rose-950/30 px-4 py-3 text-xs text-rose-200">
          {error}
        </div>
      )}

      {newSecret && (
        <div className="rounded-xl border border-amber-500/40 bg-amber-950/30 p-4 space-y-1">
          <div className="text-xs font-semibold text-amber-200">
            Copy your API key now — it is hashed and never shown again:
          </div>
          <code className="block rounded bg-slate-950 px-3 py-2 text-xs text-emerald-300 select-all">
            {newSecret}
          </code>
        </div>
      )}

      <div className="grid grid-cols-1 lg:grid-cols-2 gap-6">
        <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
          <h2 className="text-sm font-semibold text-slate-100">Manage API Keys</h2>
          <form onSubmit={handleCreate} className="flex flex-wrap gap-2">
            <input
              type="text"
              value={name}
              onChange={(e) => setName(e.target.value)}
              placeholder="Key label (e.g. Archive Pipeline)..."
              className="flex-1 rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-xs text-slate-100"
            />
            <input
              type="number"
              aria-label="Rate limit per minute"
              min={5}
              max={1000}
              value={rateLimit}
              onChange={(e) => setRateLimit(Number(e.target.value) || 60)}
              className="w-24 rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-2 text-xs text-slate-100"
            />
            <button
              type="submit"
              disabled={createMutation.isPending}
              className="rounded-lg bg-sky-600 hover:bg-sky-500 px-3.5 py-2 text-xs font-medium text-white cursor-pointer"
            >
              Create Key
            </button>
          </form>

          <div className="space-y-2">
            {(keysQuery.data ?? []).map((k) => (
              <div
                key={k.id}
                className="rounded-lg border border-slate-800 bg-slate-950/60 p-3 flex items-center justify-between text-xs"
              >
                <div>
                  <div className="font-medium text-slate-200">
                    {k.name} (<code className="text-sky-300">{k.keyPrefix}...</code>)
                  </div>
                  <div className="text-[11px] text-slate-400">
                    Limit: {k.rateLimitPerMinute}/min • Requests: {k.requestsUsedTotal} •{' '}
                    {k.revokedAt ? 'Revoked' : 'Active'}
                  </div>
                </div>
                {!k.revokedAt && (
                  <button
                    type="button"
                    onClick={() => revokeMutation.mutate(k.id)}
                    className="inline-flex items-center gap-1 rounded border border-rose-500/30 px-2.5 py-1 text-[11px] text-rose-300 hover:bg-rose-950/40 cursor-pointer"
                  >
                    <Trash2 className="h-3 w-3" />
                    Revoke
                  </button>
                )}
              </div>
            ))}
          </div>
        </section>

        <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
          <div className="flex items-center gap-2">
            <BookOpen className="h-4 w-4 text-emerald-400" />
            <h2 className="text-sm font-semibold text-slate-100">Developer API Reference</h2>
          </div>

          {docsQuery.data && (
            <div className="space-y-3 text-xs">
              <div className="rounded-lg border border-slate-800 bg-slate-950/70 p-3 space-y-1 text-slate-300">
                <div><strong>API Key Header:</strong> <code>{docsQuery.data.authHeader}</code></div>
                <div><strong>JWT Header:</strong> <code>{docsQuery.data.bearerHeader}</code></div>
                <div><strong>Webhook HMAC:</strong> <code>{docsQuery.data.webhookSignatureHeader}</code></div>
              </div>

              <div className="space-y-2 max-h-72 overflow-y-auto">
                {docsQuery.data.endpoints.map((ep) => (
                  <div
                    key={`${ep.method}-${ep.path}`}
                    className="rounded border border-slate-800 bg-slate-950/50 p-2.5 space-y-1"
                  >
                    <div className="flex items-center justify-between">
                      <code className="text-sky-300 font-semibold">{ep.method} {ep.path}</code>
                      <span className="text-[10px] text-slate-400">{ep.requiredScope}</span>
                    </div>
                    <p className="text-[11px] text-slate-400">{ep.description}</p>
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
