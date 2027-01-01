import { useEffect, useMemo, useState } from 'react';
import {
  AlertTriangle,
  ExternalLink,
  Lock,
  RefreshCw,
  RotateCcw,
  ShieldCheck,
  Trash2,
  X,
} from 'lucide-react';
import { api, ApiError } from '../api/client';
import type {
  EnvironmentDto,
  MatrixEntryDto,
  OverrideDto,
  Role,
} from '../api/types';
import { formatTimestamp } from '../lib/format';
import { canEditEnvironment } from '../lib/rbac';
import { KindBadge, ProtectedBadge, ValueTypeBadge } from './Badges';
import { JsonDiffView } from './JsonDiffView';
import { SecretWarningBanner } from './SecretWarningBanner';
import {
  createDraftFromValue,
  parseDraftValue,
  TypedValueInput,
  type TypedDraftState,
} from './TypedValueInput';

export interface ConflictState {
  message: string;
  currentVersion?: number;
  currentUpdatedBy?: string;
  currentUpdatedAt?: string;
  hasServerValue: boolean;
  serverValue: unknown;
}

export interface OverrideDrawerProps {
  open: boolean;
  userRole: Role;
  environment: EnvironmentDto;
  entry: MatrixEntryDto;
  override: OverrideDto | null;
  rollbackAuditId?: number;
  initialValue?: unknown;
  initialReason?: string;
  onClose: () => void;
  onSaved: () => Promise<void> | void;
  onReloadLatest?: () => Promise<OverrideDto | null>;
  onNavigateAudit?: (key: string, envSlug: string) => void;
}

export function OverrideDrawer({
  open,
  userRole,
  environment,
  entry,
  override,
  rollbackAuditId,
  initialValue,
  initialReason,
  onClose,
  onSaved,
  onReloadLatest,
  onNavigateAudit,
}: OverrideDrawerProps) {
  const isRollback = rollbackAuditId !== undefined;
  const isArchived = entry.archivedAt !== null;
  const canEdit = canEditEnvironment(userRole, environment.isProtected) && !isArchived;

  const [currentOverride, setCurrentOverride] = useState<OverrideDto | null>(override);
  const [expectedVersion, setExpectedVersion] = useState<number>(override?.version ?? 0);

  const resolvedCurrentValue = currentOverride ? currentOverride.value : entry.defaultValue;
  const currentLabel = currentOverride
    ? `Override v${currentOverride.version}`
    : 'Default (inherited)';

  const startValue = useMemo(() => {
    if (isRollback) {
      return initialValue === null || initialValue === undefined
        ? entry.defaultValue
        : initialValue;
    }
    return override ? override.value : entry.defaultValue;
  }, [entry.defaultValue, initialValue, isRollback, override]);

  const [draft, setDraft] = useState<TypedDraftState>(() =>
    createDraftFromValue(entry.valueType, startValue),
  );
  const [reason, setReason] = useState<string>(
    initialReason ?? (isRollback ? `Rollback to audit #${rollbackAuditId}` : ''),
  );
  const [submitting, setSubmitting] = useState(false);
  const [reloading, setReloading] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [conflict, setConflict] = useState<ConflictState | null>(null);

  useEffect(() => {
    if (!open) return;
    setCurrentOverride(override);
    setExpectedVersion(override?.version ?? 0);
    setDraft(createDraftFromValue(entry.valueType, startValue));
    setReason(initialReason ?? (isRollback ? `Rollback to audit #${rollbackAuditId}` : ''));
    setErrorMessage(null);
    setConflict(null);
  }, [open, entry.key, entry.valueType, environment.slug, override, startValue, initialReason, isRollback, rollbackAuditId]);

  useEffect(() => {
    if (!open) return;
    const handleKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && !submitting) {
        onClose();
      }
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [open, onClose, submitting]);

  if (!open) return null;

  const parsedDraft = parseDraftValue(entry.valueType, draft);
  const trimmedReason = reason.trim();
  const reasonRequired = environment.isProtected;
  const reasonMissing = reasonRequired && trimmedReason.length === 0;

  const isRollbackToDefault = isRollback && (initialValue === null || initialValue === undefined);

  const secretCheckValue = parsedDraft.valid
    ? parsedDraft.value
    : entry.valueType === 'Json'
      ? draft.jsonText
      : draft.stringValue;

  const handleSave = async () => {
    if (!canEdit) return;
    if (!isRollbackToDefault && !parsedDraft.valid) return;
    if (reasonMissing) return;

    setSubmitting(true);
    setErrorMessage(null);
    setConflict(null);

    try {
      if (isRollback && rollbackAuditId !== undefined) {
        await api.overrides.rollback(environment.slug, entry.key, {
          auditLogId: rollbackAuditId,
          expectedVersion,
          reason: trimmedReason || undefined,
        });
      } else {
        await api.overrides.set(environment.slug, entry.key, {
          value: parsedDraft.value,
          expectedVersion,
          reason: trimmedReason || undefined,
        });
      }
      await onSaved();
      onClose();
    } catch (err) {
      if (err instanceof ApiError && err.status === 409) {
        setConflict({
          message:
            err.detail ||
            'Another engineer updated this override while you were editing. Reload the latest value before saving.',
          currentVersion: err.currentVersion,
          currentUpdatedBy: err.currentUpdatedBy,
          currentUpdatedAt: err.currentUpdatedAt,
          hasServerValue: err.hasCurrentValue,
          serverValue: err.currentValue,
        });
      } else if (err instanceof ApiError) {
        setErrorMessage(err.detail || err.title);
      } else {
        setErrorMessage(err instanceof Error ? err.message : 'Failed to save override.');
      }
    } finally {
      setSubmitting(false);
    }
  };

  const handleClear = async () => {
    if (!canEdit || !currentOverride || reasonMissing) return;

    setSubmitting(true);
    setErrorMessage(null);
    setConflict(null);

    try {
      await api.overrides.clear(environment.slug, entry.key, {
        expectedVersion,
        reason: trimmedReason || undefined,
      });
      await onSaved();
      onClose();
    } catch (err) {
      if (err instanceof ApiError && err.status === 409) {
        setConflict({
          message:
            err.detail ||
            'Another engineer modified this override. Reload the latest value before clearing.',
          currentVersion: err.currentVersion,
          currentUpdatedBy: err.currentUpdatedBy,
          currentUpdatedAt: err.currentUpdatedAt,
          hasServerValue: err.hasCurrentValue,
          serverValue: err.currentValue,
        });
      } else if (err instanceof ApiError) {
        setErrorMessage(err.detail || err.title);
      } else {
        setErrorMessage(err instanceof Error ? err.message : 'Failed to clear override.');
      }
    } finally {
      setSubmitting(false);
    }
  };

  const handleReloadLatest = async () => {
    setReloading(true);
    setErrorMessage(null);

    try {
      let latest: OverrideDto | null;
      if (onReloadLatest) {
        latest = await onReloadLatest();
      } else {
        const matrix = await api.matrix.get({ search: entry.key, includeArchived: true });
        const matchedEntry = matrix.entries.find((e) => e.key === entry.key);
        latest = matchedEntry?.overrides?.[environment.slug] ?? null;
      }

      setCurrentOverride(latest);
      setExpectedVersion(latest?.version ?? 0);
      if (!isRollback) {
        setDraft(
          createDraftFromValue(entry.valueType, latest ? latest.value : entry.defaultValue),
        );
      }
      setConflict(null);
    } catch (err) {
      setErrorMessage(
        err instanceof ApiError
          ? err.detail || err.title
          : 'Failed to reload latest override value.',
      );
    } finally {
      setReloading(false);
    }
  };

  const readOnlyReason = isArchived
    ? 'This entry is archived and cannot be overridden.'
    : userRole === 'Viewer'
      ? 'You are signed in as a Viewer (read-only access).'
      : environment.isProtected && userRole === 'Editor'
        ? `Protected environment: editing ${environment.name} requires the Admin role.`
        : null;

  return (
    <div
      className="fixed inset-0 z-50 flex justify-end"
      role="dialog"
      aria-modal="true"
      aria-labelledby="override-drawer-title"
    >
      <div
        className="fixed inset-0 bg-slate-900/35 backdrop-blur-[1px]"
        onClick={() => !submitting && onClose()}
        aria-hidden="true"
      />

      <div className="relative z-10 flex h-full w-full max-w-xl flex-col bg-white shadow-2xl">
        {/* Header */}
        <div className="flex items-start justify-between border-b border-slate-200 px-6 py-4">
          <div className="min-w-0 pr-4">
            <div className="flex flex-wrap items-center gap-2">
              <h2
                id="override-drawer-title"
                className="truncate font-mono text-sm font-semibold text-slate-900"
              >
                {entry.key}
              </h2>
              <KindBadge kind={entry.kind} />
              <ValueTypeBadge valueType={entry.valueType} />
            </div>
            <div className="mt-1.5 flex flex-wrap items-center gap-2 text-xs text-slate-600">
              <span className="inline-flex items-center gap-1 rounded-md bg-slate-100 px-2 py-0.5 font-medium text-slate-800">
                {environment.name}
                <span className="font-mono text-slate-500">({environment.slug})</span>
              </span>
              {environment.isProtected && <ProtectedBadge />}
              <span className="font-mono text-slate-400">rev {environment.revision}</span>
              {onNavigateAudit && (
                <button
                  type="button"
                  onClick={() => {
                    onClose();
                    onNavigateAudit(entry.key, environment.slug);
                  }}
                  className="inline-flex items-center gap-1 text-indigo-600 hover:text-indigo-800 hover:underline"
                >
                  Audit history
                  <ExternalLink className="h-3 w-3" aria-hidden="true" />
                </button>
              )}
            </div>
            {entry.description && (
              <p className="mt-2 text-xs text-slate-500">{entry.description}</p>
            )}
          </div>
          <button
            type="button"
            onClick={onClose}
            disabled={submitting}
            aria-label="Close drawer"
            className="rounded-lg p-1.5 text-slate-400 hover:bg-slate-100 hover:text-slate-700 disabled:opacity-50"
          >
            <X className="h-5 w-5" />
          </button>
        </div>

        {/* Body */}
        <div className="flex-1 space-y-5 overflow-y-auto px-6 py-5">
          {isRollback && (
            <div className="flex items-start gap-2.5 rounded-lg border border-indigo-200 bg-indigo-50 px-3.5 py-2.5 text-xs text-indigo-900">
              <RotateCcw className="mt-0.5 h-4 w-4 shrink-0 text-indigo-600" aria-hidden="true" />
              <div>
                <p className="font-semibold">
                  Rollback preview (from audit #{rollbackAuditId})
                </p>
                <p className="mt-0.5 text-indigo-800">
                  {isRollbackToDefault
                    ? 'Rolling back this change will clear the explicit override and revert to the entry default.'
                    : 'Confirming will apply the previous value as a new forward write and record a new audit entry.'}
                </p>
              </div>
            </div>
          )}

          {readOnlyReason && (
            <div
              className="flex items-start gap-2.5 rounded-lg border border-slate-200 bg-slate-100 px-3.5 py-2.5 text-xs text-slate-700"
              role="note"
              data-testid="readonly-notice"
            >
              <Lock className="mt-0.5 h-4 w-4 shrink-0 text-slate-500" aria-hidden="true" />
              <p>
                <strong className="font-semibold">Read-only view:</strong> {readOnlyReason}
              </p>
            </div>
          )}

          {conflict && (
            <div
              className="rounded-lg border border-rose-300 bg-rose-50 p-4 text-xs text-rose-900"
              role="alert"
              data-testid="conflict-banner"
            >
              <div className="flex items-start gap-2.5">
                <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0 text-rose-600" aria-hidden="true" />
                <div className="min-w-0 flex-1">
                  <p className="font-semibold">Version conflict (409 Conflict)</p>
                  <p className="mt-1">{conflict.message}</p>
                  {(conflict.currentUpdatedBy || conflict.currentVersion !== undefined) && (
                    <p className="mt-1.5 font-mono text-[11px] text-rose-800">
                      {conflict.currentVersion !== undefined && `Latest version: v${conflict.currentVersion}`}
                      {conflict.currentVersion !== undefined && conflict.currentUpdatedBy && ' • '}
                      {conflict.currentUpdatedBy && `Updated by ${conflict.currentUpdatedBy}`}
                      {conflict.currentUpdatedAt && ` (${formatTimestamp(conflict.currentUpdatedAt)})`}
                    </p>
                  )}
                  <button
                    type="button"
                    onClick={handleReloadLatest}
                    disabled={reloading}
                    className="mt-3 inline-flex items-center gap-1.5 rounded-md bg-rose-600 px-3 py-1.5 text-xs font-semibold text-white shadow-xs hover:bg-rose-700 disabled:opacity-60"
                  >
                    <RefreshCw
                      className={`h-3.5 w-3.5 ${reloading ? 'animate-spin' : ''}`}
                      aria-hidden="true"
                    />
                    {reloading ? 'Reloading...' : 'Reload Latest Value'}
                  </button>
                </div>
              </div>
            </div>
          )}

          {errorMessage && (
            <div
              className="rounded-lg border border-rose-200 bg-rose-50 px-3.5 py-2.5 text-xs font-medium text-rose-800"
              role="alert"
            >
              {errorMessage}
            </div>
          )}

          {/* Current metadata */}
          <div className="rounded-lg border border-slate-200 bg-slate-50/70 px-3.5 py-2.5 text-xs text-slate-600">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <span>
                Status:{' '}
                <strong className="font-semibold text-slate-900">
                  {currentOverride
                    ? `Explicit override (v${currentOverride.version})`
                    : 'Inheriting entry default'}
                </strong>
              </span>
              <span className="font-mono text-[11px] text-slate-400">
                expectedVersion: {expectedVersion}
              </span>
            </div>
            {currentOverride && (
              <p className="mt-1 text-[11px] text-slate-500">
                Last updated by {currentOverride.updatedBy} on{' '}
                {formatTimestamp(currentOverride.updatedAt)}
              </p>
            )}
          </div>

          {/* Non-secret warning + lint */}
          <SecretWarningBanner value={secretCheckValue} />

          {/* Value Editor */}
          {!isRollbackToDefault && (
            <TypedValueInput
              idPrefix="override"
              valueType={entry.valueType}
              draft={draft}
              onChange={setDraft}
              disabled={!canEdit || submitting}
              label={`Override value (${entry.valueType})`}
            />
          )}

          {/* Live diff */}
          <div>
            <p className="mb-1.5 text-xs font-semibold uppercase tracking-wide text-slate-500">
              Live diff preview
            </p>
            <JsonDiffView
              previousValue={resolvedCurrentValue}
              newValue={
                isRollbackToDefault
                  ? entry.defaultValue
                  : parsedDraft.valid
                    ? parsedDraft.value
                    : resolvedCurrentValue
              }
              previousLabel={currentLabel}
              nextLabel={
                isRollbackToDefault
                  ? 'Default (revert)'
                  : isRollback
                    ? 'Rollback target'
                    : 'Draft'
              }
            />
          </div>

          {/* Reason */}
          <div>
            <div className="mb-1.5 flex items-center justify-between">
              <label
                htmlFor="override-reason"
                className="flex items-center gap-1.5 text-sm font-medium text-slate-700"
              >
                {reasonRequired && (
                  <ShieldCheck className="h-4 w-4 text-amber-600" aria-hidden="true" />
                )}
                Change reason
              </label>
              <span
                className={`text-xs font-medium ${
                  reasonRequired ? 'text-amber-700' : 'text-slate-400'
                }`}
              >
                {reasonRequired ? 'Required for protected env' : 'Optional'}
              </span>
            </div>
            <textarea
              id="override-reason"
              rows={2}
              value={reason}
              disabled={!canEdit || submitting}
              onChange={(e) => setReason(e.target.value)}
              placeholder={
                reasonRequired
                  ? `Explain why you are changing ${environment.name} (e.g. Ticket #1234)...`
                  : 'Optional note recorded in audit log...'
              }
              className={`w-full rounded-lg border px-3 py-2 text-sm shadow-xs focus:outline-none focus:ring-2 disabled:bg-slate-100 disabled:text-slate-500 ${
                reasonMissing && canEdit
                  ? 'border-amber-300 focus:border-amber-500 focus:ring-amber-200'
                  : 'border-slate-300 focus:border-indigo-500 focus:ring-indigo-200'
              }`}
              aria-required={reasonRequired}
            />
            {reasonMissing && canEdit && (
              <p className="mt-1 text-xs font-medium text-amber-700" data-testid="reason-required-hint">
                A non-empty reason is required to save or clear overrides in protected environment{' '}
                <strong>{environment.name}</strong>.
              </p>
            )}
          </div>
        </div>

        {/* Footer */}
        <div className="flex flex-wrap items-center justify-between gap-2 border-t border-slate-200 bg-slate-50 px-6 py-4">
          <div>
            {!isRollback && currentOverride && canEdit && (
              <button
                type="button"
                onClick={handleClear}
                disabled={submitting || reasonMissing}
                className="inline-flex items-center gap-1.5 rounded-lg border border-rose-200 bg-white px-3 py-2 text-xs font-semibold text-rose-700 hover:bg-rose-50 disabled:cursor-not-allowed disabled:opacity-50"
              >
                <Trash2 className="h-3.5 w-3.5" aria-hidden="true" />
                Clear Override (Revert to Default)
              </button>
            )}
          </div>

          <div className="flex items-center gap-2">
            <button
              type="button"
              onClick={onClose}
              disabled={submitting}
              className="rounded-lg border border-slate-300 bg-white px-3.5 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-50"
            >
              Cancel
            </button>
            {canEdit && (
              <button
                type="button"
                onClick={handleSave}
                disabled={submitting || reasonMissing || (!isRollbackToDefault && !parsedDraft.valid)}
                className="inline-flex items-center gap-1.5 rounded-lg bg-indigo-600 px-4 py-2 text-sm font-semibold text-white shadow-xs hover:bg-indigo-700 disabled:cursor-not-allowed disabled:opacity-50"
              >
                {submitting
                  ? 'Saving...'
                  : isRollback
                    ? isRollbackToDefault
                      ? 'Confirm Revert to Default'
                      : 'Confirm Rollback'
                    : 'Save Override'}
              </button>
            )}
          </div>
        </div>
      </div>
    </div>
  );
}
