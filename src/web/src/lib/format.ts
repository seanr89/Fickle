import type { ConfigValueType } from '../api/types';

export const ENTRY_KEY_REGEX = /^[a-z0-9][a-z0-9._-]{2,99}$/;
export const ENV_SLUG_REGEX = /^[a-z0-9][a-z0-9-]{1,31}$/;

export function formatPrettyJson(value: unknown): string {
  if (value === undefined) {
    return 'null';
  }
  if (typeof value === 'string') {
    return value;
  }
  try {
    return JSON.stringify(value, null, 2);
  } catch {
    return String(value);
  }
}

export function formatValueForDiff(value: unknown): string {
  if (value === undefined) {
    return 'undefined';
  }
  try {
    return JSON.stringify(value, null, 2);
  } catch {
    return String(value);
  }
}

export function formatCellValue(value: unknown, valueType: ConfigValueType): string {
  if (value === null || value === undefined) {
    return 'null';
  }
  switch (valueType) {
    case 'Boolean':
      return value ? 'true' : 'false';
    case 'Number':
      return String(value);
    case 'String': {
      const str = typeof value === 'string' ? value : String(value);
      return str.length > 36 ? `"${str.slice(0, 33)}..."` : `"${str}"`;
    }
    case 'Json': {
      const compact = JSON.stringify(value);
      return compact.length > 38 ? `${compact.slice(0, 35)}...` : compact;
    }
  }
}

export function formatTimestamp(iso: string | null | undefined): string {
  if (!iso) {
    return 'Never';
  }
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) {
    return iso;
  }
  return new Intl.DateTimeFormat(undefined, {
    month: 'short',
    day: 'numeric',
    year: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
  }).format(date);
}

export function formatRelativeTime(iso: string | null | undefined): string {
  if (!iso) {
    return 'Never';
  }
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) {
    return iso;
  }
  const diffSec = Math.round((Date.now() - date.getTime()) / 1000);
  if (Math.abs(diffSec) < 45) return 'just now';
  const diffMin = Math.round(diffSec / 60);
  if (Math.abs(diffMin) < 60) return diffMin >= 0 ? `${diffMin}m ago` : `in ${-diffMin}m`;
  const diffHr = Math.round(diffMin / 60);
  if (Math.abs(diffHr) < 24) return diffHr >= 0 ? `${diffHr}h ago` : `in ${-diffHr}h`;
  const diffDay = Math.round(diffHr / 24);
  if (Math.abs(diffDay) < 30) return diffDay >= 0 ? `${diffDay}d ago` : `in ${-diffDay}d`;
  return formatTimestamp(iso);
}

export function getDefaultValueForType(valueType: ConfigValueType): unknown {
  switch (valueType) {
    case 'Boolean':
      return false;
    case 'Number':
      return 0;
    case 'String':
      return '';
    case 'Json':
      return {};
  }
}

export function valuesAreEqual(a: unknown, b: unknown): boolean {
  try {
    return JSON.stringify(canonicalize(a)) === JSON.stringify(canonicalize(b));
  } catch {
    return Object.is(a, b);
  }
}

function canonicalize(value: unknown): unknown {
  if (Array.isArray(value)) {
    return value.map(canonicalize);
  }
  if (value !== null && typeof value === 'object') {
    const obj = value as Record<string, unknown>;
    const sorted: Record<string, unknown> = {};
    for (const key of Object.keys(obj).sort()) {
      sorted[key] = canonicalize(obj[key]);
    }
    return sorted;
  }
  return value;
}
