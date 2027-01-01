import { afterEach, describe, expect, it, vi } from 'vitest';
import { api, ApiError, setCsrfToken } from '../api/client';

describe('api client', () => {
  afterEach(() => {
    setCsrfToken(null);
    vi.restoreAllMocks();
  });

  it('attaches X-CSRF-Token on state-changing requests and omits it on GET', async () => {
    setCsrfToken('csrf-test-token');
    const fetchSpy = vi
      .spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(
        new Response(JSON.stringify({ environments: [], entries: [] }), {
          status: 200,
          headers: { 'content-type': 'application/json' },
        }),
      )
      .mockResolvedValueOnce(
        new Response(
          JSON.stringify({
            environmentSlug: 'dev',
            entryKey: 'flag.a',
            revision: 2,
            override: null,
          }),
          {
            status: 200,
            headers: { 'content-type': 'application/json' },
          },
        ),
      );

    await api.matrix.get();
    const getHeaders = fetchSpy.mock.calls[0][1]?.headers as Headers;
    expect(getHeaders.get('X-CSRF-Token')).toBeNull();

    await api.overrides.set('dev', 'flag.a', { value: true, expectedVersion: 0 });
    const putHeaders = fetchSpy.mock.calls[1][1]?.headers as Headers;
    expect(putHeaders.get('X-CSRF-Token')).toBe('csrf-test-token');
  });

  it('parses RFC 7807 ProblemDetails into ApiError with conflict extensions', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      new Response(
        JSON.stringify({
          type: 'https://httpstatuses.com/409',
          title: 'Concurrency Conflict',
          status: 409,
          detail: 'Override was modified by another user.',
          currentVersion: 5,
          currentValue: { retries: 9 },
        }),
        {
          status: 409,
          headers: { 'content-type': 'application/problem+json' },
        },
      ),
    );

    try {
      await api.overrides.set('prod', 'billing.retries', {
        value: { retries: 4 },
        expectedVersion: 2,
        reason: 'bump retries',
      });
      expect.unreachable('Expected ApiError to be thrown');
    } catch (err) {
      expect(err).toBeInstanceOf(ApiError);
      const apiErr = err as ApiError;
      expect(apiErr.status).toBe(409);
      expect(apiErr.title).toBe('Concurrency Conflict');
      expect(apiErr.detail).toBe('Override was modified by another user.');
      expect(apiErr.currentVersion).toBe(5);
      expect(apiErr.currentValue).toEqual({ retries: 9 });
    }
  });
});
