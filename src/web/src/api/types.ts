export type Role = 'Viewer' | 'Editor' | 'Admin';

export type ConfigKind = 'Flag' | 'Config';

export type ConfigValueType = 'Boolean' | 'String' | 'Number' | 'Json';

export type AuditAction =
  | 'CREATED'
  | 'DEFAULT_UPDATED'
  | 'OVERRIDE_SET'
  | 'OVERRIDE_CLEARED'
  | 'ARCHIVED';

export interface AuthUser {
  id: string;
  email: string;
  displayName: string;
  role: Role;
  csrfToken: string;
  devAuthEnabled?: boolean;
  authDisabled?: boolean;
}

export interface DevLoginRequest {
  email: string;
  role: Role;
}

export interface EnvironmentDto {
  id: string;
  slug: string;
  name: string;
  isProtected: boolean;
  revision: number;
  createdAt?: string;
}

export interface CreateEnvironmentRequest {
  slug: string;
  name: string;
  isProtected: boolean;
}

export interface UpdateEnvironmentRequest {
  name?: string;
  isProtected?: boolean;
}

export interface OverrideDto {
  value: unknown;
  version: number;
  updatedBy: string;
  updatedAt: string;
}

export interface MatrixEntryDto {
  id: string;
  key: string;
  kind: ConfigKind;
  valueType: ConfigValueType;
  defaultValue: unknown;
  description: string;
  archivedAt: string | null;
  overrides: Record<string, OverrideDto | null>;
}

export interface MatrixResponse {
  environments: EnvironmentDto[];
  entries: MatrixEntryDto[];
}

export interface MatrixFilterParams {
  kind?: ConfigKind;
  valueType?: ConfigValueType;
  search?: string;
  includeArchived?: boolean;
}

export interface CreateEntryRequest {
  key: string;
  kind: ConfigKind;
  valueType: ConfigValueType;
  defaultValue: unknown;
  description: string;
  reason?: string;
}

export interface UpdateEntryRequest {
  description?: string;
  defaultValue?: unknown;
  reason?: string;
}

export interface ArchiveEntryRequest {
  reason?: string;
}

export interface SetOverrideRequest {
  value: unknown;
  expectedVersion: number;
  reason?: string;
}

export interface DeleteOverrideParams {
  expectedVersion: number;
  reason?: string;
}

export interface RollbackOverrideRequest {
  auditLogId: number;
  expectedVersion: number;
  reason?: string;
}

export interface OverrideMutationResponse {
  environmentSlug: string;
  entryKey: string;
  revision: number;
  override: OverrideDto | null;
}

export interface AuditLogDto {
  id: number;
  occurredAt: string;
  actorId: string;
  actorEmail: string;
  environmentId: string | null;
  environmentSlug: string | null;
  entryKey: string;
  action: AuditAction;
  previousValue: unknown;
  newValue: unknown;
  reason: string | null;
}

export interface AuditFilterParams {
  env?: string;
  key?: string;
  actor?: string;
  action?: AuditAction;
  cursor?: number;
  limit?: number;
}

export interface AuditPageResponse {
  items: AuditLogDto[];
  nextCursor: number | null;
}

export interface ApiKeyDto {
  id: string;
  environmentId: string;
  environmentSlug: string;
  label: string;
  keyPrefix: string;
  createdAt: string;
  lastUsedAt: string | null;
  revokedAt: string | null;
}

export interface CreateApiKeyRequest {
  environmentSlug: string;
  label: string;
}

export interface CreateApiKeyResponse {
  id: string;
  environmentId: string;
  environmentSlug: string;
  label: string;
  keyPrefix: string;
  createdAt: string;
  rawKey: string;
}

export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  instance?: string;
  errors?: Record<string, string[]>;
  currentVersion?: number;
  currentValue?: unknown;
  currentUpdatedBy?: string;
  currentUpdatedAt?: string;
  [key: string]: unknown;
}
