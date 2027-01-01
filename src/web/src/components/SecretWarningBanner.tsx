import { AlertTriangle, ShieldAlert } from 'lucide-react';
import { detectPotentialSecrets } from '../lib/secretLint';

interface SecretWarningBannerProps {
  value: unknown;
}

export function SecretWarningBanner({ value }: SecretWarningBannerProps) {
  const matches = detectPotentialSecrets(value);

  return (
    <div className="space-y-2">
      <div
        className="flex items-start gap-2.5 rounded-lg border border-amber-200 bg-amber-50/80 px-3 py-2.5 text-xs text-amber-900"
        role="note"
      >
        <ShieldAlert className="mt-0.5 h-4 w-4 shrink-0 text-amber-600" aria-hidden="true" />
        <p>
          <strong className="font-semibold">Non-secret configuration only.</strong> All values are
          readable by Viewers and environment SDK keys. Store passwords, tokens, and private keys in
          your secrets manager instead.
        </p>
      </div>

      {matches.length > 0 && (
        <div
          className="flex items-start gap-2.5 rounded-lg border border-rose-300 bg-rose-50 px-3 py-2.5 text-xs text-rose-900"
          role="alert"
        >
          <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0 text-rose-600" aria-hidden="true" />
          <div>
            <p className="font-semibold">Possible secret detected in value</p>
            <ul className="mt-1 list-disc space-y-0.5 pl-4">
              {matches.map((m) => (
                <li key={m.pattern}>
                  Matches <code className="font-mono font-semibold">{m.pattern}</code> ({m.label})
                </li>
              ))}
            </ul>
          </div>
        </div>
      )}
    </div>
  );
}
