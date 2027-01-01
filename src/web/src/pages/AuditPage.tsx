import { useCallback, useEffect, useState } from 'react';
import { Clock, Filter, Quote, RefreshCw, RotateCcw, User } from 'lucide-react';
import { api, ApiError } from '../api/client';
import type {
  AuditAction,
  AuditLogDto,
  EnvironmentDto,
  MatrixEntryDto,
  OverrideDto,
  Role,
} from '../api/types';
import { formatRelativeTime, formatTimestamp } from '../lib/format';
import { canEditEnvironment } from '../lib/rbac';
import { ActionBadge, ProtectedBadge } from '../components/Badges';
import { JsonDiffView } from '../components/JsonDiffView';
import { OverrideDrawer } from '../components/OverrideDrawer';

interface AuditPageProps {
  userRole: Role;
  search: string;
  onUpdateSearch: (nextSearch: string) => void;
}

const AUDIT_ACTIONS: AuditAction[] = [
  'CREATED',
  'DEFAULT_UPDATED',
  'OVERRIDE_SET',
  'OVERRIDE_CLEARED',
  'ARCHIVED',
];

function parseFilters(search: string): {
  env: string;
  key: string;
  actor: string;
  action: AuditAction | '';
} {
  const qs = new URLSearchParams(search);
  const rawAction = qs.get('action') ?? '';
  const action: AuditAction | '' = AUDIT_ACTIONS.includes(rawAction as AuditAction)
    ? (rawAction as AuditAction)
    : '';
  return {
    env: qs.get('env') ?? '',
    key: qs.get('key') ?? '',
    actor: qs.get('actor') ?? '',
    action,
  };
}

function buildSearch(filters: {
  env: string;
  key: string;
  actor: string;
  action: AuditAction | '';
}): string {
  const qs = new URLSearchParams();
  if (filters.env) qs.set('env', filters.env);
  if (filters.key.trim()) qs.set('key', filters.key.trim());
  if (filters.actor.trim()) qs.set('actor', filters.actor.trim());
  if (filters.action) qs.set('action', filters.action);
  const str = qs.toString();
  return str ? `?${str}` : '';
}

export function AuditPage({ userRole, search, onUpdateSearch }: AuditPageProps) {
  const initial = parseFilters(search);
  const [envFilter, setEnvFilter] = useState(initial.env);
  const [keyFilter, setKeyFilter] = useState(initial.key);
  const [actorFilter, setActorFilter] = useState(initial.actor);
  const [actionFilter, setActionFilter] = useState<AuditAction | ''>(initial.action);

  const [environments, setEnvironments] = useState<EnvironmentDto[]>([]);
  const [items, setItems] = useState<AuditLogDto[]>([]);
  const [nextCursor, setNextCursor] = useState<number | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [rollbackContext, setRollbackContext] = useState<{
    auditLog: AuditLogDto;
    environment: EnvironmentDto;
    entry: MatrixEntryDto;
    override: OverrideDto | null;
  } | null>(null);
  const [loadingRollback, setLoadingRollback] = useState<number | null>(null);

  // Sync local filter inputs when URL changes externally (e.g. browser back/forward or deep link)
  useEffect(() => {
    const parsed = parseFilters(search);
    setEnvFilter(parsed.env);
    setKeyFilter(parsed.key);
    setActorFilter(parsed.actor);
    setActionFilter(parsed.action);
  }, [search]);

  useEffect(() => {
    void api.environments
      .list()
      .then(setEnvironments)
      .catch(() => {
        // Non-fatal: env filter falls back to free selection
      });
  }, []);

  const fetchAudit = useCallback(
    async (cursor?: number) => {
      const isLoadMore = cursor !== undefined;
      if (isLoadMore) {
        setLoadingMore(true);
      } else {
        setLoading(true);
      }
      setError(null);

      try {
        const res = await api.audit.list({
          env: envFilter || undefined,
          key: keyFilter || undefined,
          actor: actorFilter || undefined,
          action: actionFilter || undefined,
          cursor,
          limit: 50,
        });
        setItems((prev) => (isLoadMore ? [...prev, ...res.items] : res.items));
        setNextCursor(res.nextCursor);
      } catch (err) {
        setError(
          err instanceof ApiError ? err.detail || err.title : 'Failed to load audit timeline.',
        );
      } finally {
        setLoading(false);
        setLoadingMore(false);
      }
    },
    [envFilter, keyFilter, actorFilter, actionFilter],
  );

  // Sync URL query params and fetch when filters change
  useEffect(() => {
    const nextSearch = buildSearch({
      env: envFilter,
      key: keyFilter,
      actor: actorFilter,
      action: actionFilter,
    });
    if (nextSearch !== search) {
      onUpdateSearch(nextSearch);
    }

    const timer = window.setTimeout(() => {
      void fetchAudit();
    }, 150);
    return () => window.clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [envFilter, keyFilter, actorFilter, actionFilter]);

  const handleOpenRollback = async (log: AuditLogDto) => {
    if (!log.environmentSlug) return;
    setLoadingRollback(log.id);
    setError(null);

    try {
      const matrix = await api.matrix.get({ search: log.entryKey, includeArchived: true });
      const env = matrix.environments.find((e) => e.slug === log.environmentSlug);
      const entry = matrix.entries.find((e) => e.key === log.entryKey);
      if (!env || !entry) {
        setError(`Could not locate ${log.entryKey} in ${log.environmentSlug} for rollback.`);
        return;
      }
      setRollbackContext({
        auditLog: log,
        environment: env,
        entry,
        override: entry.overrides[env.slug] ?? null,
      });
    } catch (err) {
      setError(
        err instanceof ApiError ? err.detail || err.title : 'Failed to load rollback context.',
      );
    } finally {
      setLoadingRollback(null);
    }
  };

  const hasActiveFilters = Boolean(envFilter || keyFilter || actorFilter || actionFilter);

  const envMap = new Map(environments.map((e) => [e.slug, e]));

  return (
    <div className="space-y-5">
      {/* Header */}
      <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h1 className="text-xl font-semibold tracking-tight text-slate-900">Audit Log</h1>
          <p className="mt-0.5 text-sm text-slate-500">
            Immutable append-only ledger of every flag and configuration change with one-click
            rollback.
          </p>
        </div>
        <button
          type="button"
          onClick={() => void fetchAudit()}
          disabled={loading}
          className="inline-flex items-center gap-1.5 self-start rounded-lg border border-slate-200 bg-white px-3 py-2 text-sm font-medium text-slate-700 shadow-xs hover:bg-slate-50 disabled:opacity-60"
        >
          <RefreshCw className={`h-4 w-4 ${loading ? 'animate-spin' : ''}`} aria-hidden="true" />
          Refresh
        </button>
      </div>

      {/* Filter Bar */}
      <div className="grid grid-cols-1 gap-3 rounded-xl border border-slate-200 bg-white p-3 shadow-xs sm:grid-cols-2 lg:grid-cols-5">
        <select
          aria-label="Filter by environment"
          value={envFilter}
          onChange={(e) => setEnvFilter(e.target.value)}
          className="rounded-lg border border-slate-200 bg-white px-3 py-2 text-sm text-slate-700 focus:border-indigo-500 focus:outline-none focus:ring-2 focus:ring-indigo-200"
        >
          <option value="">All Environments</option>
          {environments.map((env) => (
            <option key={env.id} value={env.slug}>
              {env.name} ({env.slug})
            </option>
          ))}
        </select>

        <input
          type="text"
          aria-label="Filter by entry key"
          value={keyFilter}
          onChange={(e) => setKeyFilter(e.target.value)}
          placeholder="Entry key..."
          className="rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 font-mono text-sm text-slate-900 placeholder:font-sans placeholder:text-slate-400 focus:border-indigo-500 focus:bg-white focus:outline-none focus:ring-2 focus:ring-indigo-200"
        />

        <input
          type="text"
          aria-label="Filter by actor"
          value={actorFilter}
          onChange={(e) => setActorFilter(e.target.value)}
          placeholder="Actor email or ID..."
          className="rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 text-sm text-slate-900 placeholder:text-slate-400 focus:border-indigo-500 focus:bg-white focus:outline-none focus:ring-2 focus:ring-indigo-200"
        />

        <select
          aria-label="Filter by action"
          value={actionFilter}
          onChange={(e) => setActionFilter(e.target.value as AuditAction | '')}
          className="rounded-lg border border-slate-200 bg-white px-3 py-2 text-sm text-slate-700 focus:border-indigo-500 focus:outline-none focus:ring-2 focus:ring-indigo-200"
        >
          <option value="">All Actions</option>
          {AUDIT_ACTIONS.map((a) => (
            <option key={a} value={a}>
              {a}
            </option>
          ))}
        </select>

        <button
          type="button"
          onClick={() => {
            setEnvFilter('');
            setKeyFilter('');
            setActorFilter('');
            setActionFilter('');
          }}
          disabled={!hasActiveFilters}
          className="inline-flex items-center justify-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-2 text-sm font-medium text-slate-600 hover:bg-slate-50 disabled:cursor-not-allowed disabled:opacity-40"
        >
          <Filter className="h-3.5 w-3.5" aria-hidden="true" />
          Clear Filters
        </button>
      </div>

      {error && (
        <div
          className="rounded-lg border border-rose-200 bg-rose-50 px-4 py-3 text-sm text-rose-800"
          role="alert"
        >
          {error}
        </div>
      )}

      {/* Timeline */}
      {loading ? (
        <div className="rounded-xl border border-slate-200 bg-white px-6 py-12 text-center text-sm text-slate-500">
          Loading audit history...
        </div>
      ) : items.length === 0 ? (
        <div className="rounded-xl border border-slate-200 bg-white px-6 py-12 text-center">
          <p className="text-sm font-medium text-slate-700">No audit events match your filters</p>
          <p className="mt-1 text-xs text-slate-500">
            Changes to entries and environment overrides will appear here chronologically.
          </p>
        </div>
      ) : (
        <div className="space-y-3">
          {items.map((log) => {
            const envMeta = log.environmentSlug ? envMap.get(log.environmentSlug) : undefined;
            const isOverrideMutation =
              (log.action === 'OVERRIDE_SET' || log.action === 'OVERRIDE_CLEARED') &&
              log.environmentSlug !== null;
            const canRollback =
              isOverrideMutation &&
              canEditEnvironment(userRole, envMeta?.isProtected ?? false);

            return (
              <article
                key={log.id}
                className="rounded-xl border border-slate-200 bg-white p-4 shadow-xs transition-colors hover:border-slate-300"
              >
                <div className="flex flex-col gap-3 sm:flex-row sm:items-start sm:justify-between">
                  <div className="space-y-1.5">
                    <div className="flex flex-wrap items-center gap-2">
                      <ActionBadge action={log.action} />
                      <span className="font-mono text-sm font-semibold text-slate-900">
                        {log.entryKey}
                      </span>
                      {log.environmentSlug ? (
                        <span className="inline-flex items-center gap-1 rounded-md bg-slate-100 px-2 py-0.5 font-mono text-xs font-medium text-slate-700">
                          {log.environmentSlug}
                          {envMeta?.isProtected && <ProtectedBadge compact />}
                        </span>
                      ) : (
                        <span className="rounded-md bg-slate-100 px-2 py-0.5 text-xs font-medium text-slate-500">
                          Global
                        </span>
                      )}
                      <span className="font-mono text-[11px] text-slate-400">#{log.id}</span>
                    </div>

                    <div className="flex flex-wrap items-center gap-x-4 gap-y-1 text-xs text-slate-500">
                      <span className="inline-flex items-center gap-1">
                        <User className="h-3.5 w-3.5 text-slate-400" aria-hidden="true" />
                        <span className="font-medium text-slate-700">{log.actorEmail}</span>
                      </span>
                      <span className="inline-flex items-center gap-1" title={formatTimestamp(log.occurredAt)}>
                        <Clock className="h-3.5 w-3.5 text-slate-400" aria-hidden="true" />
                        {formatTimestamp(log.occurredAt)} ({formatRelativeTime(log.occurredAt)})
                      </span>
                    </div>
                  </div>

                  {isOverrideMutation && (
                    <button
                      type="button"
                      onClick={() => void handleOpenRollback(log)}
                      disabled={!canRollback || loadingRollback === log.id}
                      title={
                        canRollback
                          ? `Open drawer pre-filled with previous value from audit #${log.id}`
                          : envMeta?.isProtected
                            ? 'Admin role required to roll back protected environment overrides'
                            : 'Editor or Admin role required to roll back overrides'
                      }
                      className="inline-flex shrink-0 items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-1.5 text-xs font-semibold text-slate-700 hover:border-indigo-200 hover:bg-indigo-50 hover:text-indigo-700 disabled:cursor-not-allowed disabled:opacity-45"
                    >
                      <RotateCcw className="h-3.5 w-3.5" aria-hidden="true" />
                      {loadingRollback === log.id ? 'Loading...' : 'Rollback to this value'}
                    </button>
                  )}
                </div>

                {log.reason && (
                  <blockquote className="mt-3 flex items-start gap-2 rounded-lg border-l-2 border-indigo-300 bg-slate-50 px-3 py-2 text-xs italic text-slate-700">
                    <Quote className="mt-0.5 h-3.5 w-3.5 shrink-0 text-slate-400" aria-hidden="true" />
                    <span>{log.reason}</span>
                  </blockquote>
                )}

                <div className="mt-3">
                  <JsonDiffView
                    previousValue={log.previousValue === null && log.action === 'CREATED' ? undefined : log.previousValue}
                    newValue={log.newValue === null && log.action === 'OVERRIDE_CLEARED' ? undefined : log.newValue}
                    previousLabel="PreviousValue"
                    nextLabel={log.action === 'OVERRIDE_CLEARED' ? 'Reverted to default' : 'NewValue'}
                  />
                </div>
              </article>
            );
          })}

          {nextCursor !== null && (
            <div className="flex justify-center pt-2">
              <button
                type="button"
                onClick={() => void fetchAudit(nextCursor)}
                disabled={loadingMore}
                className="inline-flex items-center gap-2 rounded-lg border border-slate-200 bg-white px-5 py-2 text-sm font-medium text-slate-700 shadow-xs hover:bg-slate-50 disabled:opacity-60"
              >
                {loadingMore ? 'Loading more...' : 'Load more'}
              </button>
            </div>
          )}
        </div>
      )}

      {/* Rollback OverrideDrawer */}
      {rollbackContext && (
        <OverrideDrawer
          open={true}
          userRole={userRole}
          environment={rollbackContext.environment}
          entry={rollbackContext.entry}
          override={rollbackContext.override}
          rollbackAuditId={rollbackContext.auditLog.id}
          initialValue={rollbackContext.auditLog.previousValue}
          initialReason={`Rollback to audit #${rollbackContext.auditLog.id}`}
          onClose={() => setRollbackContext(null)}
          onSaved={async () => {
            await fetchAudit();
          }}
          onReloadLatest={async () => {
            const matrix = await api.matrix.get({
              search: rollbackContext.entry.key,
              includeArchived: true,
            });
            const matched = matrix.entries.find((e) => e.key === rollbackContext.entry.key);
            return matched?.overrides[rollbackContext.environment.slug] ?? null;
          }}
        />
      )}
    </div>
  );
}
