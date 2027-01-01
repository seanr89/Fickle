import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { JsonDiffView } from '../components/JsonDiffView';

describe('JsonDiffView', () => {
  it('renders unchanged primitive values with "No change" badge', () => {
    render(
      <JsonDiffView
        previousValue={false}
        newValue={false}
        previousLabel="Default"
        nextLabel="Draft"
      />,
    );

    expect(screen.getByText('No change')).toBeInTheDocument();
    expect(screen.getByTestId('diff-previous')).toHaveTextContent('false');
    expect(screen.getByTestId('diff-next')).toHaveTextContent('false');
  });

  it('renders changed primitive values with "Changed" badge', () => {
    render(
      <JsonDiffView
        previousValue="v1"
        newValue="v2"
        previousLabel="Override v1"
        nextLabel="Draft"
      />,
    );

    expect(screen.getByText('Changed')).toBeInTheDocument();
    expect(screen.getByTestId('diff-previous')).toHaveTextContent('"v1"');
    expect(screen.getByTestId('diff-next')).toHaveTextContent('"v2"');
  });

  it('renders line-by-line diff for multi-line JSON objects', () => {
    const before = { timeoutMs: 3000, retries: 2, enabled: true };
    const after = { timeoutMs: 5000, retries: 2, enabled: true };

    render(
      <JsonDiffView
        previousValue={before}
        newValue={after}
        previousLabel="PreviousValue"
        nextLabel="NewValue"
      />,
    );

    expect(screen.getByText('Changed')).toBeInTheDocument();
    const diffContainer = screen.getByTestId('diff-multiline');
    const removed = diffContainer.querySelectorAll('[data-diff-kind="removed"]');
    const added = diffContainer.querySelectorAll('[data-diff-kind="added"]');
    const same = diffContainer.querySelectorAll('[data-diff-kind="same"]');

    expect(removed.length).toBe(1);
    expect(removed[0]).toHaveTextContent('"timeoutMs": 3000');
    expect(added.length).toBe(1);
    expect(added[0]).toHaveTextContent('"timeoutMs": 5000');
    expect(same.length).toBeGreaterThan(0);
  });

  it('renders none placeholder when value is undefined', () => {
    render(
      <JsonDiffView
        previousValue={undefined}
        newValue={true}
        previousLabel="PreviousValue"
        nextLabel="NewValue"
      />,
    );

    expect(screen.getByTestId('diff-previous')).toHaveTextContent('none');
    expect(screen.getByTestId('diff-next')).toHaveTextContent('true');
  });
});
