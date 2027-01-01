import { useCallback, useEffect, useState } from 'react';
import {
  AlertTriangle,
  Check,
  Copy,
  KeyRound,
  Lock,
  Plus,
  RefreshCw,
  ShieldAlert,
  Trash2,
  X,
} from 'lucide-react';
import { api, ApiError } from '../api/client';
import type {
  ApiKeyDto,
  CreateApiKeyResponse,
  EnvironmentDto,
  Role,
} from '../api/types';
import { formatRelativeTime, formatTimestamp } from '../lib/format';
import { canManageApiKeys } from '../lib/rbac';
import { ProtectedBadge } from '../components/Badges';

interface ApiKeysPageProps {
  userRole: Role;
}

export function ApiKeysPage({ userRole }: ApiKeysPageProps) {
  const isAdmin = canManageApiKeys(userRole);

  const [environments, setEnvironments] = useState<EnvironmentDto[]>([]);
  const [selectedEnv, setSelectedEnv] = useState<string>('');
  const [keys, setKeys] = useState<ApiKeyDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  // Create modal state
  const [createOpen, setCreateOpen] = useState(false);
  const [newKeyEnv, setNewKeyEnv] = useState('');
  const [newKeyLabel, setNewKeyLabel] = useState('');
  const [creating, setCreating] = useState(false);
  const [createError, setCreateError] = useState<string | null>(null);
  const [issuedKey, setIssuedKey] = useState<CreateApiKeyResponse | null>(null);
  const [copied, setCopied] = useState(false);
  const [savedConfirmed, setSavedConfirmed] = useState(false);

  // Revoke modal state
  const [revokeTarget, setRevokeTarget] = useState<ApiKeyDto | null>(null);
  const [revoking, setRevoking] = useState(false);
  const [revokeError, setRevokeError] = useState<string | null>(null);

  const loadData = useCallback(async () => {
    if (!isAdmin) {
      setLoading(false);
      return;
    }
    setLoading(true);
    setError(null);

    try {
      const [envs, apiKeys] = await Promise.all([
        api.environments.list(),
        api.apiKeys.list(selectedEnv || undefined),
      ]);
      setEnvironments(envs);
      setKeys(apiKeys);
      if (!newKeyEnv && envs.length > 0) {
        setNewKeyEnv(envs[0].slug);
      }
    } catch (err) {
      setError(err instanceof ApiError ? err.detail || err.title : 'Failed to load API keys.');
    } finally {
      setLoading(false);
    }
  }, [isAdmin, selectedEnv, newKeyEnv]);

  useEffect(() => {
    void loadData();
  }, [loadData]);

  if (!isAdmin) {
    return (
      <div className="mx-auto max-w-lg rounded-xl border border-slate-200 bg-white p-8 text-center shadow-xs">
        <div className="mx-auto flex h-12 w-12 items-center justify-center rounded-full bg-amber-50 text-amber-600">
          <Lock className="h-6 w-6" aria-hidden="true" />
        </div>
        <h1 className="mt-4 text-lg font-semibold text-slate-900">Admin access required</h1>
        <p className="mt-2 text-sm text-slate-500">
          You are currently signed in as <strong>{userRole}</strong>. Issuing and revoking
          environment-scoped SDK API keys is restricted to <strong>Admin</strong> users.
        </p>
      </div>
    );
  }

  const handleCreateSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!newKeyEnv || !newKeyLabel.trim()) return;

    setCreating(true);
    setCreateError(null);

    try {
      const created = await api.apiKeys.create({
        environmentSlug: newKeyEnv,
        label: newKeyLabel.trim(),
      });
      setIssuedKey(created);
      setCopied(false);
      setSavedConfirmed(false);
      setNewKeyLabel('');
      await loadData();
    } catch (err) {
      setCreateError(
        err instanceof ApiError ? err.detail || err.title : 'Failed to create API key.',
      );
    } finally {
      setCreating(false);
    }
  };

  const handleCopyKey = async () => {
    if (!issuedKey) return;
    try {
      await navigator.clipboard.writeText(issuedKey.rawKey);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2000);
    } catch {
      // Clipboard API may be unavailable in restricted contexts
    }
  };

  const handleCloseCreateModal = () => {
    if (issuedKey && !savedConfirmed) return;
    setCreateOpen(false);
    setIssuedKey(null);
    setSavedConfirmed(false);
    setCreateError(null);
  };

  const handleConfirmRevoke = async () => {
    if (!revokeTarget) return;
    setRevoking(true);
    setRevokeError(null);

    try {
      await api.apiKeys.revoke(revokeTarget.id);
      setRevokeTarget(null);
      await loadData();
    } catch (err) {
      setRevokeError(
        err instanceof ApiError ? err.detail || err.title : 'Failed to revoke API key.',
      );
    } finally {
      setRevoking(false);
    }
  };

  const envMap = new Map(environments.map((e) => [e.slug, e]));
  const activeCount = keys.filter((k) => k.revokedAt === null).length;

  return (
    <div className="space-y-5">
      {/* Header */}
      <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h1 className="text-xl font-semibold tracking-tight text-slate-900">API Keys</h1>
          <p className="mt-0.5 text-sm text-slate-500">
            Manage environment-scoped read keys for SDKs. Multiple active keys per environment
            support zero-downtime rotation.
          </p>
        </div>
        <div className="flex items-center gap-2">
          <button
            type="button"
            onClick={() => void loadData()}
            disabled={loading}
            className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-2 text-sm font-medium text-slate-700 shadow-xs hover:bg-slate-50 disabled:opacity-60"
          >
            <RefreshCw className={`h-4 w-4 ${loading ? 'animate-spin' : ''}`} aria-hidden="true" />
            Refresh
          </button>
          <button
            type="button"
            onClick={() => {
              setCreateOpen(true);
              setIssuedKey(null);
              setSavedConfirmed(false);
              setCreateError(null);
              if (!newKeyEnv && environments.length > 0) {
                setNewKeyEnv(selectedEnv || environments[0].slug);
              }
            }}
            className="inline-flex items-center gap-1.5 rounded-lg bg-indigo-600 px-3.5 py-2 text-sm font-semibold text-white shadow-xs hover:bg-indigo-700"
          >
            <Plus className="h-4 w-4" aria-hidden="true" />
            Create API Key
          </button>
        </div>
      </div>

      {/* Environment selector bar */}
      <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-slate-200 bg-white p-3 shadow-xs">
        <div className="flex items-center gap-2">
          <label htmlFor="apikey-env-filter" className="text-sm font-medium text-slate-700">
            Environment:
          </label>
          <select
            id="apikey-env-filter"
            value={selectedEnv}
            onChange={(e) => setSelectedEnv(e.target.value)}
            className="rounded-lg border border-slate-200 bg-white px-3 py-1.5 text-sm text-slate-700 focus:border-indigo-500 focus:outline-none focus:ring-2 focus:ring-indigo-200"
          >
            <option value="">All Environments</option>
            {environments.map((env) => (
              <option key={env.id} value={env.slug}>
                {env.name} ({env.slug})
              </option>
            ))}
          </select>
        </div>
        <span className="text-xs text-slate-500">
          {activeCount} active • {keys.length - activeCount} revoked
        </span>
      </div>

      {error && (
        <div
          className="rounded-lg border border-rose-200 bg-rose-50 px-4 py-3 text-sm text-rose-800"
          role="alert"
        >
          {error}
        </div>
      )}

      {/* Keys Table */}
      <div className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-xs">
        <div className="overflow-x-auto">
          <table className="w-full min-w-[700px] border-collapse text-left text-sm">
            <thead>
              <tr className="border-b border-slate-200 bg-slate-50 text-xs font-semibold uppercase tracking-wide text-slate-500">
                <th className="px-4 py-3">Label</th>
                <th className="px-4 py-3">Environment</th>
                <th className="px-4 py-3">Key Prefix</th>
                <th className="px-4 py-3">Created</th>
                <th className="px-4 py-3">Last Used</th>
                <th className="px-4 py-3">Status</th>
                <th className="px-4 py-3 text-right">Actions</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-200">
              {loading ? (
                <tr>
                  <td colSpan={7} className="px-4 py-10 text-center text-sm text-slate-500">
                    Loading API keys...
                  </td>
                </tr>
              ) : keys.length === 0 ? (
                <tr>
                  <td colSpan={7} className="px-4 py-10 text-center">
                    <KeyRound className="mx-auto h-8 w-8 text-slate-300" aria-hidden="true" />
                    <p className="mt-2 text-sm font-medium text-slate-700">No API keys yet</p>
                    <p className="mt-1 text-xs text-slate-500">
                      Issue a key scoped to an environment so services can poll{' '}
                      <code className="font-mono">/api/sdk/snapshot</code>.
                    </p>
                  </td>
                </tr>
              ) : (
                keys.map((key) => {
                  const isRevoked = key.revokedAt !== null;
                  const env = envMap.get(key.environmentSlug);
                  return (
                    <tr
                      key={key.id}
                      className={isRevoked ? 'bg-slate-50/70 text-slate-500' : 'hover:bg-slate-50/60'}
                    >
                      <td className="px-4 py-3 font-medium text-slate-900">{key.label}</td>
                      <td className="px-4 py-3">
                        <span className="inline-flex items-center gap-1.5 rounded-md bg-slate-100 px-2 py-0.5 font-mono text-xs text-slate-700">
                          {key.environmentSlug}
                          {env?.isProtected && <ProtectedBadge compact />}
                        </span>
                      </td>
                      <td className="px-4 py-3">
                        <code className="rounded bg-slate-100 px-2 py-0.5 font-mono text-xs text-slate-800">
                          {key.keyPrefix}...
                        </code>
                      </td>
                      <td className="px-4 py-3 text-xs text-slate-600" title={formatTimestamp(key.createdAt)}>
                        {formatTimestamp(key.createdAt)}
                      </td>
                      <td className="px-4 py-3 text-xs text-slate-600" title={formatTimestamp(key.lastUsedAt)}>
                        {key.lastUsedAt ? formatRelativeTime(key.lastUsedAt) : 'Never'}
                      </td>
                      <td className="px-4 py-3">
                        {isRevoked ? (
                          <span
                            className="inline-flex items-center rounded-full bg-rose-50 px-2.5 py-0.5 text-xs font-semibold text-rose-700 ring-1 ring-inset ring-rose-200"
                            title={`Revoked ${formatTimestamp(key.revokedAt)}`}
                          >
                            Revoked
                          </span>
                        ) : (
                          <span className="inline-flex items-center rounded-full bg-emerald-50 px-2.5 py-0.5 text-xs font-semibold text-emerald-700 ring-1 ring-inset ring-emerald-200">
                            Active
                          </span>
                        )}
                      </td>
                      <td className="px-4 py-3 text-right">
                        {!isRevoked && (
                          <button
                            type="button"
                            onClick={() => {
                              setRevokeTarget(key);
                              setRevokeError(null);
                            }}
                            className="inline-flex items-center gap-1 rounded-md border border-rose-200 bg-white px-2.5 py-1 text-xs font-semibold text-rose-700 hover:bg-rose-50"
                          >
                            <Trash2 className="h-3.5 w-3.5" aria-hidden="true" />
                            Revoke
                          </button>
                        )}
                      </td>
                    </tr>
                  );
                })
              )}
            </tbody>
          </table>
        </div>
      </div>

      {/* Create API Key Modal */}
      {createOpen && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center p-4"
          role="dialog"
          aria-modal="true"
          aria-labelledby="create-apikey-title"
        >
          <div
            className="fixed inset-0 bg-slate-900/40 backdrop-blur-[1px]"
            onClick={handleCloseCreateModal}
            aria-hidden="true"
          />
          <div className="relative z-10 w-full max-w-lg overflow-hidden rounded-xl bg-white shadow-2xl">
            <div className="flex items-center justify-between border-b border-slate-200 px-6 py-4">
              <h2 id="create-apikey-title" className="text-base font-semibold text-slate-900">
                {issuedKey ? 'Save Your New API Key' : 'Create API Key'}
              </h2>
              {!issuedKey && (
                <button
                  type="button"
                  onClick={handleCloseCreateModal}
                  aria-label="Close modal"
                  className="rounded-lg p-1 text-slate-400 hover:bg-slate-100 hover:text-slate-700"
                >
                  <X className="h-5 w-5" />
                </button>
              )}
            </div>

            {!issuedKey ? (
              <form onSubmit={handleCreateSubmit}>
                <div className="space-y-4 px-6 py-5">
                  {createError && (
                    <div
                      className="rounded-lg border border-rose-200 bg-rose-50 px-3 py-2 text-xs font-medium text-rose-800"
                      role="alert"
                    >
                      {createError}
                    </div>
                  )}

                  <div>
                    <label
                      htmlFor="new-key-env"
                      className="mb-1.5 block text-sm font-medium text-slate-700"
                    >
                      Environment
                    </label>
                    <select
                      id="new-key-env"
                      value={newKeyEnv}
                      onChange={(e) => setNewKeyEnv(e.target.value)}
                      required
                      className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm focus:border-indigo-500 focus:outline-none focus:ring-2 focus:ring-indigo-200"
                    >
                      {environments.map((env) => (
                        <option key={env.id} value={env.slug}>
                          {env.name} ({env.slug})
                        </option>
                      ))}
                    </select>
                  </div>

                  <div>
                    <label
                      htmlFor="new-key-label"
                      className="mb-1.5 block text-sm font-medium text-slate-700"
                    >
                      Label
                    </label>
                    <input
                      id="new-key-label"
                      type="text"
                      value={newKeyLabel}
                      onChange={(e) => setNewKeyLabel(e.target.value)}
                      placeholder="e.g. checkout-api-k8s-prod"
                      required
                      className="w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:border-indigo-500 focus:outline-none focus:ring-2 focus:ring-indigo-200"
                    />
                  </div>
                </div>

                <div className="flex items-center justify-end gap-2 border-t border-slate-200 bg-slate-50 px-6 py-4">
                  <button
                    type="button"
                    onClick={handleCloseCreateModal}
                    className="rounded-lg border border-slate-300 bg-white px-3.5 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50"
                  >
                    Cancel
                  </button>
                  <button
                    type="submit"
                    disabled={creating || !newKeyEnv || !newKeyLabel.trim()}
                    className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-semibold text-white hover:bg-indigo-700 disabled:opacity-50"
                  >
                    {creating ? 'Generating...' : 'Generate Key'}
                  </button>
                </div>
              </form>
            ) : (
              <div>
                <div className="space-y-4 px-6 py-5">
                  <div
                    className="flex items-start gap-2.5 rounded-lg border border-amber-300 bg-amber-50 px-3.5 py-3 text-xs text-amber-900"
                    role="alert"
                  >
                    <ShieldAlert className="mt-0.5 h-4 w-4 shrink-0 text-amber-600" aria-hidden="true" />
                    <p>
                      <strong>Copy this secret key now.</strong> For security, Fickle only stores a
                      SHA-256 hash—you will not be able to view this key again after closing this
                      dialog.
                    </p>
                  </div>

                  <div className="space-y-1.5">
                    <span className="text-xs font-medium text-slate-600">
                      {issuedKey.label} ({issuedKey.environmentSlug})
                    </span>
                    <div className="flex items-center gap-2 rounded-lg border border-slate-200 bg-slate-900 p-3">
                      <code className="flex-1 break-all font-mono text-xs text-emerald-300">
                        {issuedKey.rawKey}
                      </code>
                      <button
                        type="button"
                        onClick={() => void handleCopyKey()}
                        className="inline-flex shrink-0 items-center gap-1 rounded-md bg-slate-700 px-2.5 py-1.5 text-xs font-medium text-white hover:bg-slate-600"
                      >
                        {copied ? (
                          <>
                            <Check className="h-3.5 w-3.5 text-emerald-400" aria-hidden="true" />
                            Copied
                          </>
                        ) : (
                          <>
                            <Copy className="h-3.5 w-3.5" aria-hidden="true" />
                            Copy
                          </>
                        )}
                      </button>
                    </div>
                  </div>

                  <label className="flex cursor-pointer items-center gap-2.5 rounded-lg border border-slate-200 bg-slate-50 px-3.5 py-2.5 text-sm font-medium text-slate-800 select-none">
                    <input
                      type="checkbox"
                      checked={savedConfirmed}
                      onChange={(e) => setSavedConfirmed(e.target.checked)}
                      className="h-4 w-4 rounded border-slate-300 text-indigo-600 focus:ring-indigo-500"
                    />
                    I have saved this key
                  </label>
                </div>

                <div className="flex items-center justify-end border-t border-slate-200 bg-slate-50 px-6 py-4">
                  <button
                    type="button"
                    onClick={handleCloseCreateModal}
                    disabled={!savedConfirmed}
                    className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-semibold text-white hover:bg-indigo-700 disabled:cursor-not-allowed disabled:opacity-50"
                  >
                    Done
                  </button>
                </div>
              </div>
            )}
          </div>
        </div>
      )}

      {/* Revoke Confirmation Modal */}
      {revokeTarget && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center p-4"
          role="dialog"
          aria-modal="true"
          aria-labelledby="revoke-apikey-title"
        >
          <div
            className="fixed inset-0 bg-slate-900/40 backdrop-blur-[1px]"
            onClick={() => !revoking && setRevokeTarget(null)}
            aria-hidden="true"
          />
          <div className="relative z-10 w-full max-w-md overflow-hidden rounded-xl bg-white shadow-2xl">
            <div className="flex items-center justify-between border-b border-slate-200 px-6 py-4">
              <h2 id="revoke-apikey-title" className="text-base font-semibold text-slate-900">
                Revoke API Key
              </h2>
              <button
                type="button"
                onClick={() => setRevokeTarget(null)}
                disabled={revoking}
                aria-label="Close modal"
                className="rounded-lg p-1 text-slate-400 hover:bg-slate-100 hover:text-slate-700"
              >
                <X className="h-5 w-5" />
              </button>
            </div>
            <div className="space-y-3 px-6 py-5 text-sm text-slate-600">
              {revokeError && (
                <div
                  className="rounded-lg border border-rose-200 bg-rose-50 px-3 py-2 text-xs font-medium text-rose-800"
                  role="alert"
                >
                  {revokeError}
                </div>
              )}
              <div className="flex items-start gap-2.5 rounded-lg border border-rose-200 bg-rose-50 px-3.5 py-3 text-xs text-rose-900">
                <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0 text-rose-600" aria-hidden="true" />
                <p>
                  Revoking <strong>{revokeTarget.label}</strong> (
                  <code className="font-mono">{revokeTarget.keyPrefix}...</code>) takes effect{' '}
                  <strong>immediately across all replicas</strong> via PostgreSQL{' '}
                  <code className="font-mono">LISTEN/NOTIFY</code>. Any other active keys for{' '}
                  <strong>{revokeTarget.environmentSlug}</strong> will remain unaffected.
                </p>
              </div>
              <p className="text-xs text-slate-500">
                Consuming services using this key will receive{' '}
                <code className="font-mono">401 Unauthorized</code> on their next poll and fall
                back to their last-known-good snapshot.
              </p>
            </div>
            <div className="flex items-center justify-end gap-2 border-t border-slate-200 bg-slate-50 px-6 py-4">
              <button
                type="button"
                onClick={() => setRevokeTarget(null)}
                disabled={revoking}
                className="rounded-lg border border-slate-300 bg-white px-3.5 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50"
              >
                Cancel
              </button>
              <button
                type="button"
                onClick={() => void handleConfirmRevoke()}
                disabled={revoking}
                className="rounded-lg bg-rose-600 px-4 py-2 text-sm font-semibold text-white hover:bg-rose-700 disabled:opacity-50"
              >
                {revoking ? 'Revoking...' : 'Revoke Key'}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
