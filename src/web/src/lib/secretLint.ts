export interface SecretLintMatch {
  label: string;
  pattern: string;
}

const SECRET_PATTERNS: ReadonlyArray<{ label: string; regex: RegExp; pattern: string }> = [
  {
    label: 'Stripe live secret key prefix',
    regex: /sk_live_/i,
    pattern: 'sk_live_',
  },
  {
    label: 'AWS access key prefix',
    regex: /\bAKIA[0-9A-Z]{0,16}/,
    pattern: 'AKIA',
  },
  {
    label: 'PEM private key or certificate header',
    regex: /-----BEGIN\s+[A-Z0-9\s-]*-----/i,
    pattern: '-----BEGIN',
  },
];

export function detectPotentialSecrets(input: unknown): SecretLintMatch[] {
  let serialized: string;
  if (typeof input === 'string') {
    serialized = input;
  } else if (input === undefined || input === null) {
    return [];
  } else {
    try {
      serialized = JSON.stringify(input);
    } catch {
      return [];
    }
  }

  const matches: SecretLintMatch[] = [];
  for (const rule of SECRET_PATTERNS) {
    if (rule.regex.test(serialized)) {
      matches.push({ label: rule.label, pattern: rule.pattern });
    }
  }
  return matches;
}
