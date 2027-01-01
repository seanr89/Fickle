import { useCallback, useEffect, useState } from 'react';
import {
  Archive,
  ExternalLink,
  Pencil,
  Plus,
  RefreshCw,
  Search,
  ShieldCheck,
  X,
} from 'lucide-react';
import { api, ApiError } from '../api/client';
import type {
  ConfigKind,
  ConfigValueType,
  EnvironmentDto,
  MatrixEntryDto,
  MatrixResponse,
  OverrideDto,
  Role,
} from '../api/types';
import { formatCellValue, formatRelativeTime } from '../lib/format';
import { canCreateOrEditEntries } from '../lib/rbac';
import { KindBadge, ProtectedBadge, ValueTypeBadge } from '../components/Badges';
import { EntryModal } from '../components/EntryModal';
import { OverrideDrawer } from '../components/OverrideDrawer';

interface MatrixPageProps {
  userRole: Role;
  onNavigateAudit: (key?: string, envSlug?: string) => void;
}

export function MatrixPage({ userRole, onNavigateAudit }: MatrixPageProps) {
  const [data, setData] = useState<MatrixResponse>({ environments: [], entries: [] });
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [search, setSearch] = useState('');
  const [kindFilter, setKindFilter] = useState<ConfigKind | ''>('');
  const [valueTypeFilter, setValueTypeFilter] = useState<ConfigValueType | ''>('');
  const [includeArchived, setIncludeArchived] = useState(false);

  const [entryModal, setEntryModal] = useState<{
    open: boolean;
    mode: 'create' | 'edit';
    entry?: MatrixEntryDto;
  }>({ open: false, mode: 'create' });

  const [archiveTarget, setArchiveTarget] = useState<MatrixEntryDto | null>(null);
  const [archiveReason, setArchiveReason] = useState('');
  const [archiving, setArchiving] = useState(false);
  const [archiveError, setArchiveError] = useState<string | null>(null);

  const [drawerState, setDrawerState] = useState<{
    open: boolean;
    entry: MatrixEntryDto;
    environment: EnvironmentDto;
    override: OverrideDto | null;
  } | null>(null);

  const canManageEntries = canCreateOrEditEntries(userRole);
  const hasProtectedEnvs = data.environments.some((e) => e.isProtected);

  const fetchMatrix = useCallback(
    async (isBackground = false) => {
      if (isBackground) {
        setRefreshing(true);
      } else {
        setLoading(true);
      }
      setError(null);

      try {
        const res = await api.matrix.get({
          kind: kindFilter || undefined,
          valueType: valueTypeFilter || undefined,
          search: search || undefined,
          includeArchived,
        });
        setData(res);
        return res;
      } catch (err) {
        setError(
          err instanceof ApiError ? err.detail || err.title : 'Failed to load configuration matrix.',
        );
        return null;
      } finally {
        setLoading(false);
        setRefreshing(false);
      }
    },
    [kindFilter, valueTypeFilter, search, includeArchived],
  );

  useEffect(() => {
    const timer = window.setTimeout(() => {
      void fetchMatrix(data.entries.length > 0 || data.environments.length > 0);
    }, 150);
    return () => window.clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [kindFilter, valueTypeFilter, search, includeArchived]);

  const handleConfirmArchive = async () => {
    if (!archiveTarget) return;
    if (hasProtectedEnvs && archiveReason.trim().length === 0) return;

    setArchiving(true);
    setArchiveError(null);

    try {
      await api.entries.archive(archiveTarget.key, {
        reason: archiveReason.trim() || undefined,
      });
      setArchiveTarget(null);
      setArchiveReason('');
      await fetchMatrix(true);
    } catch (err) {
      setArchiveError(
        err instanceof ApiError ? err.detail || err.title : 'Failed to archive entry.',
      );
    } finally {
      setArchiving(false);
    }
  };

  return (
    <div className="space-y-5">
      {/* Page header */}
      <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h1 className="text-xl font-semibold tracking-tight text-slate-900">
            Environment Matrix
          </h1>
          <p className="mt-0.5 text-sm text-slate-500">
            Compare defaults and explicit overrides across every environment. Click any cell to
            inspect or edit.
          </p>
        </div>
        <div className="flex items-center gap-2">
          <button
            type="button"
            onClick={() => void fetchMatrix(true)}
            disabled={refreshing}
            className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-2 text-sm font-medium text-slate-700 shadow-xs hover:bg-slate-50 disabled:opacity-60"
          >
            <RefreshCw
              className={`h-4 w-4 ${refreshing ? 'animate-spin' : ''}`}
              aria-hidden="true"
            />
            Refresh
          </button>
          {canManageEntries && (
            <button
              type="button"
              onClick={() => setEntryModal({ open: true, mode: 'create' })}
              className="inline-flex items-center gap-1.5 rounded-lg bg-indigo-600 px-3.5 py-2 text-sm font-semibold text-white shadow-xs hover:bg-indigo-700"
            >
              <Plus className="h-4 w-4" aria-hidden="true" />
              New Entry
            </button>
          )}
        </div>
      </div>

      {/* Filter bar */}
      <div className="flex flex-col gap-3 rounded-xl border border-slate-200 bg-white p-3 shadow-xs lg:flex-row lg:items-center">
        <div className="relative flex-1">
          <Search
            className="pointer-events-none absolute top-1/2 left-3 h-4 w-4 -translate-y-1/2 text-slate-400"
            aria-hidden="true"
          />
          <input
            type="search"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            placeholder="Search by key or description..."
            aria-label="Search entries"
            className="w-full rounded-lg border border-slate-200 bg-slate-50 py-2 pr-3 pl-9 text-sm text-slate-900 placeholder:text-slate-400 focus:border-indigo-500 focus:bg-white focus:outline-none focus:ring-2 focus:ring-indigo-200"
          />
        </div>

        <div className="flex flex-wrap items-center gap-2">
          <select
            aria-label="Filter by kind"
            value={kindFilter}
            onChange={(e) => setKindFilter(e.target.value as ConfigKind | '')}
            className="rounded-lg border border-slate-200 bg-white px-3 py-2 text-sm text-slate-700 focus:border-indigo-500 focus:outline-none focus:ring-2 focus:ring-indigo-200"
          >
            <option value="">All Kinds</option>
            <option value="Flag">Flag</option>
            <option value="Config">Config</option>
          </select>

          <select
            aria-label="Filter by value type"
            value={valueTypeFilter}
            onChange={(e) => setValueTypeFilter(e.target.value as ConfigValueType | '')}
            className="rounded-lg border border-slate-200 bg-white px-3 py-2 text-sm text-slate-700 focus:border-indigo-500 focus:outline-none focus:ring-2 focus:ring-indigo-200"
          >
            <option value="">All Types</option>
            <option value="Boolean">Boolean</option>
            <option value="String">String</option>
            <option value="Number">Number</option>
            <option value="Json">Json</option>
          </select>

          <label className="inline-flex cursor-pointer items-center gap-2 rounded-lg border border-slate-200 bg-white px-3 py-2 text-sm text-slate-700 select-none hover:bg-slate-50">
            <input
              type="checkbox"
              checked={includeArchived}
              onChange={(e) => setIncludeArchived(e.target.checked)}
              className="h-4 w-4 rounded border-slate-300 text-indigo-600 focus:ring-indigo-500"
            />
            Include archived
          </label>
        </div>
      </div>

      {/* Error */}
      {error && (
        <div
          className="rounded-lg border border-rose-200 bg-rose-50 px-4 py-3 text-sm text-rose-800"
          role="alert"
        >
          {error}
        </div>
      )}

      {/* Matrix table */}
      <div className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-xs">
        <div className="max-h-[calc(100vh-270px)] overflow-auto">
          <table className="w-full min-w-[760px] border-collapse text-left text-sm">
            <thead className="sticky top-0 z-20 bg-slate-50">
              <tr className="border-b border-slate-200">
                <th className="sticky left-0 z-30 w-[340px] min-w-[280px] border-r border-slate-200 bg-slate-50 px-4 py-3 text-xs font-semibold uppercase tracking-wide text-slate-500">
                  Entry ({data.entries.length})
                </th>
                {data.environments.map((env) => (
                  <th
                    key={env.id}
                    className="min-w-[190px] border-r border-slate-200 px-4 py-3 align-top last:border-r-0"
                  >
                    <div className="flex items-center justify-between gap-2">
                      <span className="text-sm font-semibold text-slate-900">{env.name}</span>
                      {env.isProtected && <ProtectedBadge compact />}
                    </div>
                    <div className="mt-1 flex items-center gap-2 font-mono text-[11px] font-normal text-slate-500">
                      <span>{env.slug}</span>
                      <span className="rounded bg-slate-200/70 px-1.5 py-0.5 text-[10px] font-semibold text-slate-600">
                        rev {env.revision}
                      </span>
                    </div>
                  </th>
                ))}
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-200">
              {loading ? (
                <tr>
                  <td
                    colSpan={Math.max(data.environments.length + 1, 2)}
                    className="px-4 py-12 text-center text-sm text-slate-500"
                  >
                    Loading configuration matrix...
                  </td>
                </tr>
              ) : data.entries.length === 0 ? (
                <tr>
                  <td
                    colSpan={Math.max(data.environments.length + 1, 2)}
                    className="px-4 py-12 text-center"
                  >
                    <p className="text-sm font-medium text-slate-700">No entries found</p>
                    <p className="mt-1 text-xs text-slate-500">
                      Try adjusting your filters
                      {canManageEntries ? ' or create a new flag/config entry.' : '.'}
                    </p>
                  </td>
                </tr>
              ) : (
                data.entries.map((entry) => {
                  const isArchived = entry.archivedAt !== null;
                  return (
                    <tr
                      key={entry.id}
                      className={`group transition-colors hover:bg-slate-50/70 ${
                        isArchived ? 'bg-slate-50/60 opacity-75' : 'bg-white'
                      }`}
                    >
                      {/* Sticky entry metadata column */}
                      <td className="sticky left-0 z-10 border-r border-slate-200 bg-white px-4 py-3 align-top group-hover:bg-slate-50/70">
                        <div className="flex items-start justify-between gap-2">
                          <div className="min-w-0">
                            <div className="flex flex-wrap items-center gap-1.5">
                              <span className="truncate font-mono text-xs font-semibold text-slate-900">
                                {entry.key}
                              </span>
                              {isArchived && (
                                <span className="rounded bg-rose-100 px-1.5 py-0.5 text-[10px] font-semibold text-rose-700">
                                  Archived
                                </span>
                              )}
                            </div>
                            <div className="mt-1.5 flex flex-wrap items-center gap-1.5">
                              <KindBadge kind={entry.kind} />
                              <ValueTypeBadge valueType={entry.valueType} />
                              <span className="font-mono text-[11px] text-slate-400">
                                default: {formatCellValue(entry.defaultValue, entry.valueType)}
                              </span>
                            </div>
                            {entry.description && (
                              <p className="mt-1 line-clamp-2 text-xs text-slate-500">
                                {entry.description}
                              </p>
                            )}
                          </div>

                          <div className="flex shrink-0 items-center gap-0.5">
                            <button
                              type="button"
                              onClick={() => onNavigateAudit(entry.key)}
                              title="View audit history"
                              aria-label={`View audit history for ${entry.key}`}
                              className="rounded p-1 text-slate-400 hover:bg-slate-100 hover:text-indigo-600"
                            >
                              <ExternalLink className="h-3.5 w-3.5" />
                            </button>
                            {canManageEntries && !isArchived && (
                              <>
                                <button
                                  type="button"
                                  onClick={() =>
                                    setEntryModal({ open: true, mode: 'edit', entry })
                                  }
                                  title="Edit entry metadata & default"
                                  aria-label={`Edit ${entry.key}`}
                                  className="rounded p-1 text-slate-400 hover:bg-slate-100 hover:text-slate-700"
                                >
                                  <Pencil className="h-3.5 w-3.5" />
                                </button>
                                <button
                                  type="button"
                                  onClick={() => {
                                    setArchiveTarget(entry);
                                    setArchiveReason('');
                                    setArchiveError(null);
                                  }}
                                  title="Archive entry"
                                  aria-label={`Archive ${entry.key}`}
                                  className="rounded p-1 text-slate-400 hover:bg-rose-50 hover:text-rose-600"
                                >
                                  <Archive className="h-3.5 w-3.5" />
                                </button>
                              </>
                            )}
                          </div>
                        </div>
                      </td>

                      {/* Environment cells */}
                      {data.environments.map((env) => {
                        const override = entry.overrides[env.slug] ?? null;
                        const isOverridden = override !== null;
                        const effectiveValue = isOverridden ? override.value : entry.defaultValue;

                        return (
                          <td
                            key={env.id}
                            className="border-r border-slate-200 p-2 align-top last:border-r-0"
                          >
                            <div className="flex flex-col gap-1">
                              <button
                                type="button"
                                onClick={() =>
                                  setDrawerState({
                                    open: true,
                                    entry,
                                    environment: env,
                                    override,
                                  })
                                }
                                className={`w-full rounded-lg border px-3 py-2 text-left transition-all focus:outline-none focus:ring-2 focus:ring-indigo-500 ${
                                  isOverridden
                                    ? 'border-indigo-200 bg-indigo-50/70 hover:border-indigo-300 hover:bg-indigo-50'
                                    : 'border-transparent bg-slate-50/80 hover:border-slate-200 hover:bg-slate-100/80'
                                }`}
                              >
                                <div className="flex items-center justify-between gap-2">
                                  <span
                                    className={`inline-flex items-center rounded-full px-2 py-0.5 text-[10px] font-semibold ${
                                      isOverridden
                                        ? 'bg-indigo-600 text-white'
                                        : 'bg-slate-200/80 text-slate-600'
                                    }`}
                                  >
                                    {isOverridden ? `Override v${override.version}` : 'Default'}
                                  </span>
                                  {entry.valueType === 'Boolean' && (
                                    <span
                                      className={`h-2 w-2 rounded-full ${
                                        effectiveValue ? 'bg-emerald-500' : 'bg-slate-300'
                                      }`}
                                      aria-hidden="true"
                                    />
                                  )}
                                </div>
                                <div
                                  className={`mt-1.5 truncate font-mono text-xs font-medium ${
                                    isOverridden ? 'text-indigo-950' : 'text-slate-600'
                                  }`}
                                >
                                  {formatCellValue(effectiveValue, entry.valueType)}
                                </div>
                                {isOverridden && (
                                  <div className="mt-1 truncate text-[10px] text-indigo-700/80">
                                    {override.updatedBy} • {formatRelativeTime(override.updatedAt)}
                                  </div>
                                )}
                              </button>

                              {isOverridden && (
                                <button
                                  type="button"
                                  onClick={() => onNavigateAudit(entry.key, env.slug)}
                                  className="self-end px-1 text-[10px] text-slate-400 hover:text-indigo-600 hover:underline"
                                >
                                  Audit
                                </button>
                              )}
                            </div>
                          </td>
                        );
                      })}
                    </tr>
                  );
                })
              )}
            </tbody>
          </table>
        </div>
      </div>

      {/* Create/Edit Entry Modal */}
      <EntryModal
        open={entryModal.open}
        mode={entryModal.mode}
        entry={entryModal.entry}
        hasProtectedEnvironments={hasProtectedEnvs}
        onClose={() => setEntryModal((s) => ({ ...s, open: false }))}
        onSaved={async () => {
          await fetchMatrix(true);
        }}
      />

      {/* Override Editor Drawer */}
      {drawerState && (
        <OverrideDrawer
          open={drawerState.open}
          userRole={userRole}
          environment={drawerState.environment}
          entry={drawerState.entry}
          override={drawerState.override}
          onClose={() => setDrawerState(null)}
          onSaved={async () => {
            await fetchMatrix(true);
          }}
          onReloadLatest={async () => {
            const fresh = await fetchMatrix(true);
            const matched = fresh?.entries.find((e) => e.key === drawerState.entry.key);
            return matched?.overrides[drawerState.environment.slug] ?? null;
          }}
          onNavigateAudit={(key, envSlug) => onNavigateAudit(key, envSlug)}
        />
      )}

      {/* Archive confirmation modal */}
      {archiveTarget && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center p-4"
          role="dialog"
          aria-modal="true"
          aria-labelledby="archive-modal-title"
        >
          <div
            className="fixed inset-0 bg-slate-900/40 backdrop-blur-[1px]"
            onClick={() => !archiving && setArchiveTarget(null)}
            aria-hidden="true"
          />
          <div className="relative z-10 w-full max-w-md overflow-hidden rounded-xl bg-white shadow-2xl">
            <div className="flex items-center justify-between border-b border-slate-200 px-6 py-4">
              <h2 id="archive-modal-title" className="text-base font-semibold text-slate-900">
                Archive Entry
              </h2>
              <button
                type="button"
                onClick={() => setArchiveTarget(null)}
                disabled={archiving}
                aria-label="Close modal"
                className="rounded-lg p-1 text-slate-400 hover:bg-slate-100 hover:text-slate-700"
              >
                <X className="h-5 w-5" />
              </button>
            </div>
            <div className="space-y-4 px-6 py-5 text-sm text-slate-600">
              {archiveError && (
                <div
                  className="rounded-lg border border-rose-200 bg-rose-50 px-3 py-2 text-xs font-medium text-rose-800"
                  role="alert"
                >
                  {archiveError}
                </div>
              )}
              <p>
                Archive <code className="font-mono font-semibold text-slate-900">{archiveTarget.key}</code>?
                It will be removed from all SDK snapshots and hidden from the matrix by default.
                Audit history is preserved permanently.
              </p>
              <div>
                <div className="mb-1.5 flex items-center justify-between">
                  <label htmlFor="archive-reason" className="flex items-center gap-1.5 font-medium text-slate-700">
                    {hasProtectedEnvs && <ShieldCheck className="h-4 w-4 text-amber-600" aria-hidden="true" />}
                    Reason
                  </label>
                  <span className={`text-xs ${hasProtectedEnvs ? 'font-medium text-amber-700' : 'text-slate-400'}`}>
                    {hasProtectedEnvs ? 'Required (protected env exists)' : 'Optional'}
                  </span>
                </div>
                <input
                  id="archive-reason"
                  type="text"
                  value={archiveReason}
                  onChange={(e) => setArchiveReason(e.target.value)}
                  placeholder="Why is this entry being retired?"
                  className="w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:border-indigo-500 focus:outline-none focus:ring-2 focus:ring-indigo-200"
                />
              </div>
            </div>
            <div className="flex items-center justify-end gap-2 border-t border-slate-200 bg-slate-50 px-6 py-4">
              <button
                type="button"
                onClick={() => setArchiveTarget(null)}
                disabled={archiving}
                className="rounded-lg border border-slate-300 bg-white px-3.5 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50"
              >
                Cancel
              </button>
              <button
                type="button"
                onClick={handleConfirmArchive}
                disabled={archiving || (hasProtectedEnvs && archiveReason.trim().length === 0)}
                className="rounded-lg bg-rose-600 px-4 py-2 text-sm font-semibold text-white hover:bg-rose-700 disabled:cursor-not-allowed disabled:opacity-50"
              >
                {archiving ? 'Archiving...' : 'Archive Entry'}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
