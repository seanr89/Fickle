import { ArrowRight } from 'lucide-react';
import { formatValueForDiff, valuesAreEqual } from '../lib/format';

interface JsonDiffViewProps {
  previousValue: unknown;
  newValue: unknown;
  previousLabel?: string;
  nextLabel?: string;
  className?: string;
}

interface DiffLine {
  kind: 'same' | 'removed' | 'added';
  text: string;
}

function computeLineDiff(beforeLines: string[], afterLines: string[]): DiffLine[] {
  // Fast path for identical content
  if (
    beforeLines.length === afterLines.length &&
    beforeLines.every((line, i) => line === afterLines[i])
  ) {
    return beforeLines.map((text) => ({ kind: 'same', text }));
  }

  // Guard LCS table size for very large payloads
  const maxCells = 40000;
  if (beforeLines.length * afterLines.length > maxCells) {
    return [
      ...beforeLines.map((text) => ({ kind: 'removed' as const, text })),
      ...afterLines.map((text) => ({ kind: 'added' as const, text })),
    ];
  }

  const n = beforeLines.length;
  const m = afterLines.length;
  const dp: number[][] = Array.from({ length: n + 1 }, () => new Array<number>(m + 1).fill(0));

  for (let i = n - 1; i >= 0; i--) {
    for (let j = m - 1; j >= 0; j--) {
      if (beforeLines[i] === afterLines[j]) {
        dp[i][j] = dp[i + 1][j + 1] + 1;
      } else {
        dp[i][j] = Math.max(dp[i + 1][j], dp[i][j + 1]);
      }
    }
  }

  const result: DiffLine[] = [];
  let i = 0;
  let j = 0;
  while (i < n && j < m) {
    if (beforeLines[i] === afterLines[j]) {
      result.push({ kind: 'same', text: beforeLines[i] });
      i++;
      j++;
    } else if (dp[i + 1][j] >= dp[i][j + 1]) {
      result.push({ kind: 'removed', text: beforeLines[i] });
      i++;
    } else {
      result.push({ kind: 'added', text: afterLines[j] });
      j++;
    }
  }
  while (i < n) {
    result.push({ kind: 'removed', text: beforeLines[i++] });
  }
  while (j < m) {
    result.push({ kind: 'added', text: afterLines[j++] });
  }
  return result;
}

export function JsonDiffView({
  previousValue,
  newValue,
  previousLabel = 'Previous',
  nextLabel = 'New',
  className = '',
}: JsonDiffViewProps) {
  const unchanged = valuesAreEqual(previousValue, newValue);
  const beforeText = previousValue === undefined ? '' : formatValueForDiff(previousValue);
  const afterText = newValue === undefined ? '' : formatValueForDiff(newValue);

  const beforeLines = beforeText === '' ? [] : beforeText.split('\n');
  const afterLines = afterText === '' ? [] : afterText.split('\n');
  const isSingleLine = beforeLines.length <= 1 && afterLines.length <= 1;

  const diffLines = isSingleLine ? [] : computeLineDiff(beforeLines, afterLines);

  return (
    <div
      className={`overflow-hidden rounded-lg border border-slate-200 bg-white ${className}`}
      data-testid="json-diff-view"
    >
      <div className="flex items-center justify-between border-b border-slate-200 bg-slate-50 px-3 py-1.5 text-xs">
        <div className="flex items-center gap-1.5 font-medium text-slate-600">
          <span className="text-slate-700">{previousLabel}</span>
          <ArrowRight className="h-3.5 w-3.5 text-slate-400" aria-hidden="true" />
          <span className="text-slate-700">{nextLabel}</span>
        </div>
        <span
          className={`rounded-full px-2 py-0.5 text-[10px] font-semibold uppercase tracking-wide ${
            unchanged ? 'bg-slate-200/70 text-slate-600' : 'bg-indigo-100 text-indigo-700'
          }`}
        >
          {unchanged ? 'No change' : 'Changed'}
        </span>
      </div>

      {isSingleLine ? (
        <div className="grid grid-cols-1 divide-y divide-slate-200 sm:grid-cols-2 sm:divide-x sm:divide-y-0">
          <div
            className={`px-3 py-2 font-mono text-xs break-all ${
              unchanged ? 'bg-white text-slate-700' : 'bg-rose-50/70 text-rose-900'
            }`}
            data-testid="diff-previous"
          >
            <div className="mb-1 font-sans text-[10px] font-semibold uppercase tracking-wider text-slate-400">
              {previousLabel}
            </div>
            {previousValue === undefined ? (
              <span className="italic text-slate-400">none</span>
            ) : (
              beforeText
            )}
          </div>
          <div
            className={`px-3 py-2 font-mono text-xs break-all ${
              unchanged ? 'bg-white text-slate-700' : 'bg-emerald-50/70 text-emerald-900'
            }`}
            data-testid="diff-next"
          >
            <div className="mb-1 font-sans text-[10px] font-semibold uppercase tracking-wider text-slate-400">
              {nextLabel}
            </div>
            {newValue === undefined ? (
              <span className="italic text-slate-400">none</span>
            ) : (
              afterText
            )}
          </div>
        </div>
      ) : (
        <pre
          className="max-h-64 overflow-auto p-2 font-mono text-xs leading-5"
          data-testid="diff-multiline"
        >
          {diffLines.map((line, index) => {
            const rowStyle =
              line.kind === 'removed'
                ? 'bg-rose-50 text-rose-900'
                : line.kind === 'added'
                  ? 'bg-emerald-50 text-emerald-900'
                  : 'text-slate-600';
            const prefix = line.kind === 'removed' ? '-' : line.kind === 'added' ? '+' : ' ';
            return (
              <div
                key={`${index}-${line.kind}`}
                className={`whitespace-pre-wrap break-all px-2 py-0.5 rounded-sm ${rowStyle}`}
                data-diff-kind={line.kind}
              >
                <span className="mr-2 inline-block w-3 select-none opacity-60">{prefix}</span>
                {line.text}
              </div>
            );
          })}
        </pre>
      )}
    </div>
  );
}
