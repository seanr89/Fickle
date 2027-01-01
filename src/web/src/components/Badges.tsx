import { Flag, Lock, SlidersHorizontal } from 'lucide-react';
import type { AuditAction, ConfigKind, ConfigValueType, Role } from '../api/types';

export function RoleBadge({ role }: { role: Role }) {
  const styles: Record<Role, string> = {
    Viewer: 'bg-slate-100 text-slate-700 ring-slate-200',
    Editor: 'bg-sky-50 text-sky-700 ring-sky-200',
    Admin: 'bg-indigo-50 text-indigo-700 ring-indigo-200',
  };
  return (
    <span
      className={`inline-flex items-center rounded-full px-2.5 py-0.5 text-xs font-semibold ring-1 ring-inset ${styles[role]}`}
    >
      {role}
    </span>
  );
}

export function KindBadge({ kind }: { kind: ConfigKind }) {
  if (kind === 'Flag') {
    return (
      <span className="inline-flex items-center gap-1 rounded-md bg-violet-50 px-1.5 py-0.5 text-[11px] font-medium text-violet-700 ring-1 ring-inset ring-violet-200">
        <Flag className="h-3 w-3" aria-hidden="true" />
        Flag
      </span>
    );
  }
  return (
    <span className="inline-flex items-center gap-1 rounded-md bg-slate-100 px-1.5 py-0.5 text-[11px] font-medium text-slate-700 ring-1 ring-inset ring-slate-200">
      <SlidersHorizontal className="h-3 w-3" aria-hidden="true" />
      Config
    </span>
  );
}

export function ValueTypeBadge({ valueType }: { valueType: ConfigValueType }) {
  const styles: Record<ConfigValueType, string> = {
    Boolean: 'bg-emerald-50 text-emerald-700 ring-emerald-200',
    String: 'bg-blue-50 text-blue-700 ring-blue-200',
    Number: 'bg-amber-50 text-amber-800 ring-amber-200',
    Json: 'bg-fuchsia-50 text-fuchsia-700 ring-fuchsia-200',
  };
  return (
    <span
      className={`inline-flex items-center rounded-md px-1.5 py-0.5 font-mono text-[11px] font-medium ring-1 ring-inset ${styles[valueType]}`}
    >
      {valueType}
    </span>
  );
}

export function ProtectedBadge({ compact = false }: { compact?: boolean }) {
  return (
    <span
      className="inline-flex items-center gap-1 rounded-full bg-amber-50 px-2 py-0.5 text-[11px] font-semibold text-amber-800 ring-1 ring-inset ring-amber-200"
      title="Protected environment: requires Admin role and a change reason"
    >
      <Lock className="h-3 w-3" aria-hidden="true" />
      {!compact && 'Protected'}
    </span>
  );
}

export function ActionBadge({ action }: { action: AuditAction }) {
  const styles: Record<AuditAction, string> = {
    CREATED: 'bg-emerald-50 text-emerald-700 ring-emerald-200',
    DEFAULT_UPDATED: 'bg-sky-50 text-sky-700 ring-sky-200',
    OVERRIDE_SET: 'bg-indigo-50 text-indigo-700 ring-indigo-200',
    OVERRIDE_CLEARED: 'bg-amber-50 text-amber-800 ring-amber-200',
    ARCHIVED: 'bg-rose-50 text-rose-700 ring-rose-200',
  };
  return (
    <span
      className={`inline-flex items-center rounded-full px-2.5 py-0.5 font-mono text-[11px] font-semibold ring-1 ring-inset ${styles[action]}`}
    >
      {action}
    </span>
  );
}
