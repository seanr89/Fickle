import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { api, ApiError } from '../api/client';
import type { EnvironmentDto, MatrixEntryDto, OverrideDto } from '../api/types';
import { OverrideDrawer } from '../components/OverrideDrawer';

const devEnv: EnvironmentDto = {
  id: 'env-dev',
  slug: 'dev',
  name: 'Development',
  isProtected: false,
  revision: 12,
};

const prodEnv: EnvironmentDto = {
  id: 'env-prod',
  slug: 'prod',
  name: 'Production',
  isProtected: true,
  revision: 43,
};

function makeEntry(overrides: Partial<MatrixEntryDto> = {}): MatrixEntryDto {
  return {
    id: 'entry-1',
    key: 'checkout.apple_pay_enabled',
    kind: 'Flag',
    valueType: 'Boolean',
    defaultValue: false,
    description: 'Enables Apple Pay in checkout',
    archivedAt: null,
    overrides: {},
    ...overrides,
  };
}

describe('OverrideDrawer', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
  });

  it('supports Boolean toggle switch and saves updated override', async () => {
    const user = userEvent.setup();
    const setSpy = vi.spyOn(api.overrides, 'set').mockResolvedValue({
      environmentSlug: 'dev',
      entryKey: 'checkout.apple_pay_enabled',
      revision: 13,
      override: {
        value: true,
        version: 1,
        updatedBy: 'editor@fickle.local',
        updatedAt: '2027-01-01T10:00:00Z',
      },
    });
    const onSaved = vi.fn();
    const onClose = vi.fn();

    render(
      <OverrideDrawer
        open={true}
        userRole="Editor"
        environment={devEnv}
        entry={makeEntry({ valueType: 'Boolean', defaultValue: false })}
        override={null}
        onClose={onClose}
        onSaved={onSaved}
      />,
    );

    const toggle = screen.getByRole('switch');
    expect(toggle).toHaveAttribute('aria-checked', 'false');

    await user.click(toggle);
    expect(toggle).toHaveAttribute('aria-checked', 'true');
    expect(screen.getByText('Changed')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Save Override' }));

    await waitFor(() => {
      expect(setSpy).toHaveBeenCalledWith('dev', 'checkout.apple_pay_enabled', {
        value: true,
        expectedVersion: 0,
        reason: undefined,
      });
    });
    expect(onSaved).toHaveBeenCalledTimes(1);
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('validates Number input and blocks non-numeric values', async () => {
    const user = userEvent.setup();
    render(
      <OverrideDrawer
        open={true}
        userRole="Editor"
        environment={devEnv}
        entry={makeEntry({
          key: 'billing.retry_limit',
          kind: 'Config',
          valueType: 'Number',
          defaultValue: 3,
        })}
        override={null}
        onClose={vi.fn()}
        onSaved={vi.fn()}
      />,
    );

    const input = screen.getByLabelText(/Override value \(Number\)/i);
    const saveBtn = screen.getByRole('button', { name: 'Save Override' });

    await user.clear(input);
    await user.type(input, 'not-a-number');

    expect(screen.getByText('Value must be a finite number.')).toBeInTheDocument();
    expect(saveBtn).toBeDisabled();

    await user.clear(input);
    await user.type(input, '7');
    expect(saveBtn).toBeEnabled();
  });

  it('shows secret lint warning for suspicious String values', async () => {
    const user = userEvent.setup();
    render(
      <OverrideDrawer
        open={true}
        userRole="Editor"
        environment={devEnv}
        entry={makeEntry({
          key: 'api.endpoint_note',
          kind: 'Config',
          valueType: 'String',
          defaultValue: 'https://example.com',
        })}
        override={null}
        onClose={vi.fn()}
        onSaved={vi.fn()}
      />,
    );

    const input = screen.getByLabelText(/Override value \(String\)/i);
    await user.clear(input);
    await user.type(input, 'sk_live_abc123');

    expect(screen.getByText('Possible secret detected in value')).toBeInTheDocument();
    expect(screen.getByText('sk_live_')).toBeInTheDocument();
  });

  it('validates invalid JSON syntax and disables Save until valid', async () => {
    const user = userEvent.setup();
    render(
      <OverrideDrawer
        open={true}
        userRole="Editor"
        environment={devEnv}
        entry={makeEntry({
          key: 'checkout.limits',
          kind: 'Config',
          valueType: 'Json',
          defaultValue: { maxItems: 10 },
        })}
        override={null}
        onClose={vi.fn()}
        onSaved={vi.fn()}
      />,
    );

    const textarea = screen.getByLabelText(/Override value \(Json\)/i);
    const saveBtn = screen.getByRole('button', { name: 'Save Override' });
    const formatBtn = screen.getByRole('button', { name: 'Format JSON' });

    await user.clear(textarea);
    await user.type(textarea, '{{broken json');

    expect(screen.getByText(/Invalid JSON:/i)).toBeInTheDocument();
    expect(saveBtn).toBeDisabled();
    expect(formatBtn).toBeDisabled();

    await user.clear(textarea);
    await user.click(textarea);
    await user.paste('{"maxItems":25}');

    expect(screen.getByText('Valid JSON payload.')).toBeInTheDocument();
    expect(saveBtn).toBeEnabled();
    expect(formatBtn).toBeEnabled();
  });

  it('enforces mandatory trimmed Reason on protected environments', async () => {
    const user = userEvent.setup();
    const existingOverride: OverrideDto = {
      value: true,
      version: 2,
      updatedBy: 'admin@fickle.local',
      updatedAt: '2027-01-01T09:00:00Z',
    };

    render(
      <OverrideDrawer
        open={true}
        userRole="Admin"
        environment={prodEnv}
        entry={makeEntry()}
        override={existingOverride}
        onClose={vi.fn()}
        onSaved={vi.fn()}
      />,
    );

    const saveBtn = screen.getByRole('button', { name: 'Save Override' });
    const clearBtn = screen.getByRole('button', { name: /Clear Override/i });
    const reasonInput = screen.getByLabelText(/Change reason/i);

    expect(saveBtn).toBeDisabled();
    expect(clearBtn).toBeDisabled();
    expect(screen.getByTestId('reason-required-hint')).toBeInTheDocument();

    // Whitespace-only must stay disabled
    await user.type(reasonInput, '   ');
    expect(saveBtn).toBeDisabled();
    expect(clearBtn).toBeDisabled();

    // Non-empty reason enables both
    await user.type(reasonInput, 'JIRA-404 rolling out Apple Pay');
    expect(saveBtn).toBeEnabled();
    expect(clearBtn).toBeEnabled();
  });

  it('shows 409 Conflict banner and reloads latest version on click', async () => {
    const user = userEvent.setup();
    const initialOverride: OverrideDto = {
      value: false,
      version: 1,
      updatedBy: 'alice@fickle.local',
      updatedAt: '2027-01-01T08:00:00Z',
    };
    const latestOverride: OverrideDto = {
      value: true,
      version: 3,
      updatedBy: 'bob@fickle.local',
      updatedAt: '2027-01-01T09:30:00Z',
    };

    const setSpy = vi
      .spyOn(api.overrides, 'set')
      .mockRejectedValueOnce(
        new ApiError(409, 'Conflict', 'Override version mismatch.', {
          currentVersion: 3,
          currentValue: true,
          currentUpdatedBy: 'bob@fickle.local',
        }),
      )
      .mockResolvedValueOnce({
        environmentSlug: 'dev',
        entryKey: 'checkout.apple_pay_enabled',
        revision: 15,
        override: {
          ...latestOverride,
          version: 4,
          value: false,
        },
      });

    const onReloadLatest = vi.fn().mockResolvedValue(latestOverride);
    const onSaved = vi.fn();

    render(
      <OverrideDrawer
        open={true}
        userRole="Editor"
        environment={devEnv}
        entry={makeEntry()}
        override={initialOverride}
        onClose={vi.fn()}
        onSaved={onSaved}
        onReloadLatest={onReloadLatest}
      />,
    );

    await user.click(screen.getByRole('button', { name: 'Save Override' }));

    const banner = await screen.findByTestId('conflict-banner');
    expect(banner).toHaveTextContent('Version conflict (409 Conflict)');
    expect(banner).toHaveTextContent('Override version mismatch.');
    expect(banner).toHaveTextContent('Latest version: v3');
    expect(banner).toHaveTextContent('Updated by bob@fickle.local');

    await user.click(screen.getByRole('button', { name: 'Reload Latest Value' }));

    await waitFor(() => {
      expect(onReloadLatest).toHaveBeenCalledTimes(1);
      expect(screen.queryByTestId('conflict-banner')).not.toBeInTheDocument();
    });

    expect(screen.getByText('expectedVersion: 3')).toBeInTheDocument();

    // Retry save now sends expectedVersion: 3
    await user.click(screen.getByRole('switch'));
    await user.click(screen.getByRole('button', { name: 'Save Override' }));

    await waitFor(() => {
      expect(setSpy).toHaveBeenLastCalledWith('dev', 'checkout.apple_pay_enabled', {
        value: false,
        expectedVersion: 3,
        reason: undefined,
      });
    });
    expect(onSaved).toHaveBeenCalledTimes(1);
  });

  it('shows read-only notice for Editor on protected environment', () => {
    render(
      <OverrideDrawer
        open={true}
        userRole="Editor"
        environment={prodEnv}
        entry={makeEntry()}
        override={null}
        onClose={vi.fn()}
        onSaved={vi.fn()}
      />,
    );

    expect(screen.getByTestId('readonly-notice')).toHaveTextContent(
      'requires the Admin role',
    );
    expect(screen.queryByRole('button', { name: 'Save Override' })).not.toBeInTheDocument();
    expect(screen.getByRole('switch')).toBeDisabled();
  });
});
