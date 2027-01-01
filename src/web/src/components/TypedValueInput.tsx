import { Braces } from 'lucide-react';
import type { ConfigValueType } from '../api/types';

export interface TypedDraftState {
  boolValue: boolean;
  stringValue: string;
  numberText: string;
  jsonText: string;
}

export function createDraftFromValue(valueType: ConfigValueType, value: unknown): TypedDraftState {
  return {
    boolValue: Boolean(value),
    stringValue: typeof value === 'string' ? value : value == null ? '' : String(value),
    numberText: typeof value === 'number' && Number.isFinite(value) ? String(value) : value == null ? '' : String(value),
    jsonText:
      valueType === 'Json'
        ? value === undefined
          ? '{}'
          : JSON.stringify(value, null, 2)
        : '{}',
  };
}

export interface ParsedDraftResult {
  valid: boolean;
  value: unknown;
  error: string | null;
}

export function parseDraftValue(
  valueType: ConfigValueType,
  draft: TypedDraftState,
): ParsedDraftResult {
  switch (valueType) {
    case 'Boolean':
      return { valid: true, value: draft.boolValue, error: null };
    case 'String':
      return { valid: true, value: draft.stringValue, error: null };
    case 'Number': {
      const trimmed = draft.numberText.trim();
      if (!trimmed) {
        return { valid: false, value: undefined, error: 'Please enter a valid number.' };
      }
      const num = Number(trimmed);
      if (!Number.isFinite(num)) {
        return { valid: false, value: undefined, error: 'Value must be a finite number.' };
      }
      return { valid: true, value: num, error: null };
    }
    case 'Json': {
      const trimmed = draft.jsonText.trim();
      if (!trimmed) {
        return { valid: false, value: undefined, error: 'JSON value cannot be empty.' };
      }
      try {
        const parsed: unknown = JSON.parse(trimmed);
        if (parsed === null || typeof parsed !== 'object') {
          return {
            valid: false,
            value: undefined,
            error: 'JSON value must be an object ({}) or array ([]).',
          };
        }
        return { valid: true, value: parsed, error: null };
      } catch (err) {
        const msg = err instanceof Error ? err.message : 'Invalid JSON syntax.';
        return { valid: false, value: undefined, error: `Invalid JSON: ${msg}` };
      }
    }
  }
}

interface TypedValueInputProps {
  idPrefix: string;
  valueType: ConfigValueType;
  draft: TypedDraftState;
  onChange: (next: TypedDraftState) => void;
  disabled?: boolean;
  label?: string;
}

export function TypedValueInput({
  idPrefix,
  valueType,
  draft,
  onChange,
  disabled = false,
  label = 'Value',
}: TypedValueInputProps) {
  const parsed = parseDraftValue(valueType, draft);

  const handleFormatJson = () => {
    try {
      const obj: unknown = JSON.parse(draft.jsonText);
      onChange({ ...draft, jsonText: JSON.stringify(obj, null, 2) });
    } catch {
      // Inline validation already shows syntax error
    }
  };

  if (valueType === 'Boolean') {
    return (
      <div className="flex items-center justify-between rounded-lg border border-slate-200 bg-slate-50 px-4 py-3">
        <div>
          <label
            htmlFor={`${idPrefix}-bool`}
            className="block text-sm font-medium text-slate-900"
          >
            {label}
          </label>
          <p className="font-mono text-xs text-slate-500">
            {draft.boolValue ? 'true (Enabled)' : 'false (Disabled)'}
          </p>
        </div>
        <button
          id={`${idPrefix}-bool`}
          type="button"
          role="switch"
          aria-checked={draft.boolValue}
          aria-label={label}
          disabled={disabled}
          onClick={() => onChange({ ...draft, boolValue: !draft.boolValue })}
          className={`relative inline-flex h-6 w-11 shrink-0 items-center rounded-full border-2 border-transparent transition-colors focus:outline-none focus:ring-2 focus:ring-indigo-500 focus:ring-offset-2 disabled:cursor-not-allowed disabled:opacity-50 ${
            draft.boolValue ? 'bg-indigo-600' : 'bg-slate-300'
          }`}
        >
          <span
            className={`inline-block h-5 w-5 transform rounded-full bg-white shadow transition-transform ${
              draft.boolValue ? 'translate-x-5' : 'translate-x-0'
            }`}
          />
        </button>
      </div>
    );
  }

  if (valueType === 'Number') {
    return (
      <div>
        <label
          htmlFor={`${idPrefix}-number`}
          className="mb-1.5 block text-sm font-medium text-slate-700"
        >
          {label}
        </label>
        <input
          id={`${idPrefix}-number`}
          type="text"
          inputMode="decimal"
          value={draft.numberText}
          disabled={disabled}
          onChange={(e) => onChange({ ...draft, numberText: e.target.value })}
          placeholder="e.g. 42 or 3.14"
          className={`w-full rounded-lg border px-3 py-2 font-mono text-sm shadow-xs focus:outline-none focus:ring-2 disabled:bg-slate-100 disabled:text-slate-500 ${
            !parsed.valid
              ? 'border-rose-300 focus:border-rose-500 focus:ring-rose-200'
              : 'border-slate-300 focus:border-indigo-500 focus:ring-indigo-200'
          }`}
          aria-invalid={!parsed.valid}
        />
        {!parsed.valid && (
          <p className="mt-1.5 text-xs font-medium text-rose-600" role="alert">
            {parsed.error}
          </p>
        )}
      </div>
    );
  }

  if (valueType === 'String') {
    return (
      <div>
        <label
          htmlFor={`${idPrefix}-string`}
          className="mb-1.5 block text-sm font-medium text-slate-700"
        >
          {label}
        </label>
        <textarea
          id={`${idPrefix}-string`}
          rows={3}
          value={draft.stringValue}
          disabled={disabled}
          onChange={(e) => onChange({ ...draft, stringValue: e.target.value })}
          placeholder="Enter string value..."
          className="w-full rounded-lg border border-slate-300 px-3 py-2 text-sm shadow-xs focus:border-indigo-500 focus:outline-none focus:ring-2 focus:ring-indigo-200 disabled:bg-slate-100 disabled:text-slate-500"
        />
      </div>
    );
  }

  return (
    <div>
      <div className="mb-1.5 flex items-center justify-between">
        <label
          htmlFor={`${idPrefix}-json`}
          className="flex items-center gap-1.5 text-sm font-medium text-slate-700"
        >
          <Braces className="h-4 w-4 text-fuchsia-600" aria-hidden="true" />
          {label}
        </label>
        <button
          type="button"
          onClick={handleFormatJson}
          disabled={disabled || !parsed.valid}
          className="rounded-md border border-slate-200 bg-white px-2.5 py-1 text-xs font-medium text-slate-700 hover:bg-slate-50 disabled:cursor-not-allowed disabled:opacity-50"
        >
          Format JSON
        </button>
      </div>
      <textarea
        id={`${idPrefix}-json`}
        rows={7}
        spellCheck={false}
        value={draft.jsonText}
        disabled={disabled}
        onChange={(e) => onChange({ ...draft, jsonText: e.target.value })}
        placeholder='{\n  "key": "value"\n}'
        className={`w-full rounded-lg border px-3 py-2 font-mono text-xs leading-5 shadow-xs focus:outline-none focus:ring-2 disabled:bg-slate-100 disabled:text-slate-500 ${
          !parsed.valid
            ? 'border-rose-300 focus:border-rose-500 focus:ring-rose-200'
            : 'border-slate-300 focus:border-indigo-500 focus:ring-indigo-200'
        }`}
        aria-invalid={!parsed.valid}
      />
      {!parsed.valid ? (
        <p className="mt-1.5 text-xs font-medium text-rose-600" role="alert">
          {parsed.error}
        </p>
      ) : (
        <p className="mt-1 text-xs text-slate-500">Valid JSON payload.</p>
      )}
    </div>
  );
}
