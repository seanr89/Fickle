import { useEffect, useState } from 'react';
import { ShieldCheck, X } from 'lucide-react';
import { api, ApiError } from '../api/client';
import type { ConfigKind, ConfigValueType, MatrixEntryDto } from '../api/types';
import {
  ENTRY_KEY_REGEX,
  getDefaultValueForType,
  valuesAreEqual,
} from '../lib/format';
import { SecretWarningBanner } from './SecretWarningBanner';
import {
  createDraftFromValue,
  parseDraftValue,
  TypedValueInput,
  type TypedDraftState,
} from './TypedValueInput';

interface EntryModalProps {
  open: boolean;
  mode: 'create' | 'edit';
  entry?: MatrixEntryDto;
  hasProtectedEnvironments: boolean;
  onClose: () => void;
  onSaved: () => Promise<void> | void;
}

export function EntryModal({
  open,
  mode,
  entry,
  hasProtectedEnvironments,
  onClose,
  onSaved,
}: EntryModalProps) {
  const isEdit = mode === 'edit' && entry !== undefined;

  const [key, setKey] = useState(entry?.key ?? '');
  const [kind, setKind] = useState<ConfigKind>(entry?.kind ?? 'Flag');
  const [valueType, setValueType] = useState<ConfigValueType>(entry?.valueType ?? 'Boolean');
  const [description, setDescription] = useState(entry?.description ?? '');
  const [draft, setDraft] = useState<TypedDraftState>(() =>
    createDraftFromValue(
      entry?.valueType ?? 'Boolean',
      entry?.defaultValue ?? getDefaultValueForType('Boolean'),
    ),
  );
  const [reason, setReason] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  useEffect(() => {
    if (!open) return;
    setKey(entry?.key ?? '');
    setKind(entry?.kind ?? 'Flag');
    const vt = entry?.valueType ?? 'Boolean';
    setValueType(vt);
    setDescription(entry?.description ?? '');
    setDraft(createDraftFromValue(vt, entry ? entry.defaultValue : getDefaultValueForType(vt)));
    setReason('');
    setErrorMessage(null);
  }, [open, mode, entry]);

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

  const parsedDefault = parseDraftValue(valueType, draft);
  const trimmedKey = key.trim();
  const keyValid = isEdit || ENTRY_KEY_REGEX.test(trimmedKey);
  const defaultChanged =
    isEdit && parsedDefault.valid && !valuesAreEqual(parsedDefault.value, entry.defaultValue);
  const reasonRequired = isEdit && defaultChanged && hasProtectedEnvironments;
  const reasonMissing = reasonRequired && reason.trim().length === 0;

  const handleKindChange = (nextKind: ConfigKind) => {
    setKind(nextKind);
    if (!isEdit && nextKind === 'Flag' && valueType !== 'Boolean') {
      setValueType('Boolean');
      setDraft(createDraftFromValue('Boolean', false));
    }
  };

  const handleValueTypeChange = (nextType: ConfigValueType) => {
    setValueType(nextType);
    setDraft(createDraftFromValue(nextType, getDefaultValueForType(nextType)));
  };

  const secretCheckValue = parsedDefault.valid
    ? parsedDefault.value
    : valueType === 'Json'
      ? draft.jsonText
      : draft.stringValue;

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!keyValid || !parsedDefault.valid || reasonMissing) return;

    setSubmitting(true);
    setErrorMessage(null);

    try {
      if (isEdit && entry) {
        await api.entries.update(entry.key, {
          description: description.trim(),
          ...(defaultChanged ? { defaultValue: parsedDefault.value } : {}),
          reason: reason.trim() || undefined,
        });
      } else {
        await api.entries.create({
          key: trimmedKey,
          kind,
          valueType,
          defaultValue: parsedDefault.value,
          description: description.trim(),
          reason: reason.trim() || undefined,
        });
      }
      await onSaved();
      onClose();
    } catch (err) {
      setErrorMessage(
        err instanceof ApiError ? err.detail || err.title : 'Failed to save entry.',
      );
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center p-4"
      role="dialog"
      aria-modal="true"
      aria-labelledby="entry-modal-title"
    >
      <div
        className="fixed inset-0 bg-slate-900/40 backdrop-blur-[1px]"
        onClick={() => !submitting && onClose()}
        aria-hidden="true"
      />

      <form
        onSubmit={handleSubmit}
        className="relative z-10 flex max-h-[90vh] w-full max-w-lg flex-col overflow-hidden rounded-xl bg-white shadow-2xl"
      >
        <div className="flex items-center justify-between border-b border-slate-200 px-6 py-4">
          <div>
            <h2 id="entry-modal-title" className="text-base font-semibold text-slate-900">
              {isEdit ? 'Edit Config Entry' : 'Create New Entry'}
            </h2>
            {isEdit && (
              <p className="mt-0.5 font-mono text-xs text-slate-500">{entry.key}</p>
            )}
          </div>
          <button
            type="button"
            onClick={onClose}
            disabled={submitting}
            aria-label="Close modal"
            className="rounded-lg p-1.5 text-slate-400 hover:bg-slate-100 hover:text-slate-700"
          >
            <X className="h-5 w-5" />
          </button>
        </div>

        <div className="flex-1 space-y-4 overflow-y-auto px-6 py-5">
          {errorMessage && (
            <div
              className="rounded-lg border border-rose-200 bg-rose-50 px-3.5 py-2.5 text-xs font-medium text-rose-800"
              role="alert"
            >
              {errorMessage}
            </div>
          )}

          <SecretWarningBanner value={secretCheckValue} />

          {!isEdit && (
            <>
              <div>
                <label
                  htmlFor="entry-key"
                  className="mb-1.5 block text-sm font-medium text-slate-700"
                >
                  Key
                </label>
                <input
                  id="entry-key"
                  type="text"
                  value={key}
                  onChange={(e) => setKey(e.target.value)}
                  placeholder="checkout.apple_pay_enabled"
                  className={`w-full rounded-lg border px-3 py-2 font-mono text-sm shadow-xs focus:outline-none focus:ring-2 ${
                    trimmedKey.length > 0 && !keyValid
                      ? 'border-rose-300 focus:border-rose-500 focus:ring-rose-200'
                      : 'border-slate-300 focus:border-indigo-500 focus:ring-indigo-200'
                  }`}
                  required
                />
                <p
                  className={`mt-1 text-xs ${
                    trimmedKey.length > 0 && !keyValid ? 'text-rose-600' : 'text-slate-500'
                  }`}
                >
                  Lowercase letters, digits, dots, underscores, or hyphens (3–100 chars). Immutable
                  after creation.
                </p>
              </div>

              <div className="grid grid-cols-2 gap-3">
                <div>
                  <label
                    htmlFor="entry-kind"
                    className="mb-1.5 block text-sm font-medium text-slate-700"
                  >
                    Kind
                  </label>
                  <select
                    id="entry-kind"
                    value={kind}
                    onChange={(e) => handleKindChange(e.target.value as ConfigKind)}
                    className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm shadow-xs focus:border-indigo-500 focus:outline-none focus:ring-2 focus:ring-indigo-200"
                  >
                    <option value="Flag">Flag (Feature Toggle)</option>
                    <option value="Config">Config (Typed Setting)</option>
                  </select>
                </div>

                <div>
                  <label
                    htmlFor="entry-value-type"
                    className="mb-1.5 block text-sm font-medium text-slate-700"
                  >
                    Value Type
                  </label>
                  <select
                    id="entry-value-type"
                    value={valueType}
                    onChange={(e) => handleValueTypeChange(e.target.value as ConfigValueType)}
                    className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm shadow-xs focus:border-indigo-500 focus:outline-none focus:ring-2 focus:ring-indigo-200"
                  >
                    <option value="Boolean">Boolean</option>
                    <option value="String">String</option>
                    <option value="Number">Number</option>
                    <option value="Json">Json</option>
                  </select>
                </div>
              </div>
            </>
          )}

          <div>
            <label
              htmlFor="entry-description"
              className="mb-1.5 block text-sm font-medium text-slate-700"
            >
              Description
            </label>
            <textarea
              id="entry-description"
              rows={2}
              value={description}
              onChange={(e) => setDescription(e.target.value)}
              placeholder="Describe what this flag or setting controls..."
              className="w-full rounded-lg border border-slate-300 px-3 py-2 text-sm shadow-xs focus:border-indigo-500 focus:outline-none focus:ring-2 focus:ring-indigo-200"
            />
          </div>

          <TypedValueInput
            idPrefix="entry-default"
            valueType={valueType}
            draft={draft}
            onChange={setDraft}
            disabled={submitting}
            label={`Default value (${valueType})`}
          />

          <div>
            <div className="mb-1.5 flex items-center justify-between">
              <label
                htmlFor="entry-reason"
                className="flex items-center gap-1.5 text-sm font-medium text-slate-700"
              >
                {reasonRequired && (
                  <ShieldCheck className="h-4 w-4 text-amber-600" aria-hidden="true" />
                )}
                Audit reason
              </label>
              <span
                className={`text-xs font-medium ${
                  reasonRequired ? 'text-amber-700' : 'text-slate-400'
                }`}
              >
                {reasonRequired ? 'Required (affects protected env)' : 'Optional'}
              </span>
            </div>
            <input
              id="entry-reason"
              type="text"
              value={reason}
              onChange={(e) => setReason(e.target.value)}
              placeholder={
                reasonRequired
                  ? 'Reason for updating default value...'
                  : 'Optional note for audit log...'
              }
              className={`w-full rounded-lg border px-3 py-2 text-sm shadow-xs focus:outline-none focus:ring-2 ${
                reasonMissing
                  ? 'border-amber-300 focus:border-amber-500 focus:ring-amber-200'
                  : 'border-slate-300 focus:border-indigo-500 focus:ring-indigo-200'
              }`}
            />
          </div>
        </div>

        <div className="flex items-center justify-end gap-2 border-t border-slate-200 bg-slate-50 px-6 py-4">
          <button
            type="button"
            onClick={onClose}
            disabled={submitting}
            className="rounded-lg border border-slate-300 bg-white px-3.5 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50"
          >
            Cancel
          </button>
          <button
            type="submit"
            disabled={submitting || !keyValid || !parsedDefault.valid || reasonMissing}
            className="rounded-lg bg-indigo-600 px-4 py-2 text-sm font-semibold text-white shadow-xs hover:bg-indigo-700 disabled:cursor-not-allowed disabled:opacity-50"
          >
            {submitting ? 'Saving...' : isEdit ? 'Save Changes' : 'Create Entry'}
          </button>
        </div>
      </form>
    </div>
  );
}
