import type {
  ApiKeyDto,
  ArchiveEntryRequest,
  AuditFilterParams,
  AuditPageResponse,
  AuthUser,
  CreateApiKeyRequest,
  CreateApiKeyResponse,
  CreateEntryRequest,
  CreateEnvironmentRequest,
  DeleteOverrideParams,
  DevLoginRequest,
  EnvironmentDto,
  MatrixEntryDto,
  MatrixFilterParams,
  MatrixResponse,
  OverrideMutationResponse,
  ProblemDetails,
  RollbackOverrideRequest,
  SetOverrideRequest,
  UpdateEntryRequest,
  UpdateEnvironmentRequest,
} from './types';

export class ApiError extends Error {
  public readonly status: number;
  public readonly title: string;
  public readonly detail: string;
  public readonly extensions: Record<string, unknown>;

  constructor(
    status: number,
    title: string,
    detail: string,
    extensions: Record<string, unknown> = {},
  ) {
    super(detail || title || `HTTP ${status}`);
    this.name = 'ApiError';
    this.status = status;
    this.title = title;
    this.detail = detail;
    this.extensions = extensions;
  }

  get currentVersion(): number | undefined {
    const val = this.extensions.currentVersion;
    return typeof val === 'number' ? val : undefined;
  }

  get currentValue(): unknown {
    return this.extensions.currentValue;
  }

  get hasCurrentValue(): boolean {
    return Object.prototype.hasOwnProperty.call(this.extensions, 'currentValue');
  }

  get currentUpdatedBy(): string | undefined {
    const val = this.extensions.currentUpdatedBy;
    return typeof val === 'string' ? val : undefined;
  }

  get currentUpdatedAt(): string | undefined {
    const val = this.extensions.currentUpdatedAt;
    return typeof val === 'string' ? val : undefined;
  }

  get fieldErrors(): Record<string, string[]> | undefined {
    const errs = this.extensions.errors;
    if (errs && typeof errs === 'object' && !Array.isArray(errs)) {
      return errs as Record<string, string[]>;
    }
    return undefined;
  }
}

const STATE_CHANGING_METHODS = new Set(['POST', 'PUT', 'PATCH', 'DELETE']);

let csrfToken: string | null = null;
let onUnauthorizedHandler: (() => void) | null = null;

export function setCsrfToken(token: string | null): void {
  csrfToken = token;
}

export function getCsrfToken(): string | null {
  return csrfToken;
}

export function setUnauthorizedHandler(handler: (() => void) | null): void {
  onUnauthorizedHandler = handler;
}

interface RequestOptions extends Omit<RequestInit, 'body'> {
  body?: unknown;
  skipUnauthorizedHandler?: boolean;
}

function buildQuery(params: Record<string, string | number | boolean | undefined>): string {
  const qs = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== '' && value !== false) {
      qs.set(key, String(value));
    }
  }
  const str = qs.toString();
  return str ? `?${str}` : '';
}

async function parseErrorResponse(response: Response): Promise<ApiError> {
  const fallbackTitle = response.statusText || `Request failed (${response.status})`;
  const contentType = response.headers.get('content-type') ?? '';

  if (
    contentType.includes('application/problem+json') ||
    contentType.includes('application/json')
  ) {
    try {
      const data = (await response.json()) as ProblemDetails;
      const { type: _type, title, status, detail, instance: _instance, ...extensions } = data;
      const resolvedStatus = typeof status === 'number' ? status : response.status;
      const resolvedTitle = typeof title === 'string' && title ? title : fallbackTitle;

      let resolvedDetail = typeof detail === 'string' ? detail : '';
      if (!resolvedDetail && extensions.errors && typeof extensions.errors === 'object') {
        const firstMessages = Object.values(extensions.errors as Record<string, string[]>)
          .flat()
          .filter(Boolean);
        if (firstMessages.length > 0) {
          resolvedDetail = firstMessages.join(' ');
        }
      }

      return new ApiError(resolvedStatus, resolvedTitle, resolvedDetail || resolvedTitle, extensions);
    } catch {
      return new ApiError(response.status, fallbackTitle, fallbackTitle);
    }
  }

  try {
    const text = (await response.text()).trim();
    return new ApiError(response.status, fallbackTitle, text || fallbackTitle);
  } catch {
    return new ApiError(response.status, fallbackTitle, fallbackTitle);
  }
}

async function request<T>(path: string, options: RequestOptions = {}): Promise<T> {
  const method = (options.method ?? 'GET').toUpperCase();
  const headers = new Headers(options.headers);
  headers.set('Accept', 'application/json, application/problem+json');

  let body: BodyInit | undefined;
  if (options.body !== undefined) {
    headers.set('Content-Type', 'application/json');
    body = JSON.stringify(options.body);
  }

  if (STATE_CHANGING_METHODS.has(method) && csrfToken) {
    headers.set('X-CSRF-Token', csrfToken);
  }

  const response = await fetch(path, {
    ...options,
    method,
    headers,
    body,
    credentials: 'same-origin',
  });

  if (!response.ok) {
    const error = await parseErrorResponse(response);
    if (error.status === 401 && !options.skipUnauthorizedHandler && onUnauthorizedHandler) {
      onUnauthorizedHandler();
    }
    throw error;
  }

  if (response.status === 204) {
    return undefined as T;
  }

  const text = await response.text();
  if (!text) {
    return undefined as T;
  }

  return JSON.parse(text) as T;
}

export const api = {
  auth: {
    async me(): Promise<AuthUser> {
      const user = await request<AuthUser>('/api/auth/me', {
        skipUnauthorizedHandler: true,
      });
      setCsrfToken(user.csrfToken ?? null);
      return user;
    },
    getLoginUrl(returnUrl = '/'): string {
      return `/api/auth/login?returnUrl=${encodeURIComponent(returnUrl)}`;
    },
    async logout(): Promise<void> {
      await request<void>('/api/auth/logout', {
        method: 'POST',
        skipUnauthorizedHandler: true,
      });
      setCsrfToken(null);
    },
    async devLogin(payload: DevLoginRequest): Promise<AuthUser> {
      const user = await request<AuthUser>('/api/auth/dev-login', {
        method: 'POST',
        body: payload,
        skipUnauthorizedHandler: true,
      });
      setCsrfToken(user.csrfToken ?? null);
      return user;
    },
  },

  matrix: {
    get(params: MatrixFilterParams = {}): Promise<MatrixResponse> {
      const query = buildQuery({
        kind: params.kind,
        valueType: params.valueType,
        search: params.search?.trim() || undefined,
        includeArchived: params.includeArchived,
      });
      return request<MatrixResponse>(`/api/admin/matrix${query}`);
    },
  },

  environments: {
    list(): Promise<EnvironmentDto[]> {
      return request<EnvironmentDto[]>('/api/admin/environments');
    },
    create(payload: CreateEnvironmentRequest): Promise<EnvironmentDto> {
      return request<EnvironmentDto>('/api/admin/environments', {
        method: 'POST',
        body: payload,
      });
    },
    update(slug: string, payload: UpdateEnvironmentRequest): Promise<EnvironmentDto> {
      return request<EnvironmentDto>(`/api/admin/environments/${encodeURIComponent(slug)}`, {
        method: 'PATCH',
        body: payload,
      });
    },
  },

  entries: {
    create(payload: CreateEntryRequest): Promise<MatrixEntryDto> {
      return request<MatrixEntryDto>('/api/admin/entries', {
        method: 'POST',
        body: payload,
      });
    },
    update(key: string, payload: UpdateEntryRequest): Promise<MatrixEntryDto> {
      return request<MatrixEntryDto>(`/api/admin/entries/${encodeURIComponent(key)}`, {
        method: 'PATCH',
        body: payload,
      });
    },
    archive(key: string, payload: ArchiveEntryRequest = {}): Promise<void> {
      return request<void>(`/api/admin/entries/${encodeURIComponent(key)}/archive`, {
        method: 'POST',
        body: payload,
      });
    },
  },

  overrides: {
    set(
      slug: string,
      key: string,
      payload: SetOverrideRequest,
    ): Promise<OverrideMutationResponse> {
      return request<OverrideMutationResponse>(
        `/api/admin/environments/${encodeURIComponent(slug)}/overrides/${encodeURIComponent(key)}`,
        {
          method: 'PUT',
          body: payload,
        },
      );
    },
    clear(
      slug: string,
      key: string,
      params: DeleteOverrideParams,
    ): Promise<OverrideMutationResponse> {
      const query = buildQuery({
        expectedVersion: params.expectedVersion,
        reason: params.reason?.trim() || undefined,
      });
      return request<OverrideMutationResponse>(
        `/api/admin/environments/${encodeURIComponent(slug)}/overrides/${encodeURIComponent(key)}${query}`,
        {
          method: 'DELETE',
        },
      );
    },
    rollback(
      slug: string,
      key: string,
      payload: RollbackOverrideRequest,
    ): Promise<OverrideMutationResponse> {
      return request<OverrideMutationResponse>(
        `/api/admin/environments/${encodeURIComponent(slug)}/overrides/${encodeURIComponent(key)}/rollback`,
        {
          method: 'POST',
          body: payload,
        },
      );
    },
  },

  audit: {
    list(params: AuditFilterParams = {}): Promise<AuditPageResponse> {
      const query = buildQuery({
        env: params.env || undefined,
        key: params.key?.trim() || undefined,
        actor: params.actor?.trim() || undefined,
        action: params.action || undefined,
        cursor: params.cursor,
        limit: params.limit ?? 50,
      });
      return request<AuditPageResponse>(`/api/admin/audit${query}`);
    },
  },

  apiKeys: {
    list(env?: string): Promise<ApiKeyDto[]> {
      const query = buildQuery({ env: env || undefined });
      return request<ApiKeyDto[]>(`/api/admin/api-keys${query}`);
    },
    create(payload: CreateApiKeyRequest): Promise<CreateApiKeyResponse> {
      return request<CreateApiKeyResponse>('/api/admin/api-keys', {
        method: 'POST',
        body: payload,
      });
    },
    revoke(id: string): Promise<void> {
      return request<void>(`/api/admin/api-keys/${encodeURIComponent(id)}`, {
        method: 'DELETE',
      });
    },
  },
};
