# Fickle — Self-Service Config & Feature Flag Service Implementation Plan

This document defines the end-to-end engineering implementation plan for **Fickle** (`FlagService`), translating [system_architecture.md](system_architecture.md) and [supplementary_design_steps.md](supplementary_design_steps.md) into a dependency-ordered execution roadmap, concrete API and data contracts, critical concurrency/caching resolutions, and automated verification gates.

---

## 1. Executive Summary & Baseline Decisions

Fickle is a single-host **modular monolith** built on **.NET Minimal APIs** and **PostgreSQL (`jsonb` + `LISTEN/NOTIFY`)**, paired with a compiled **React + TypeScript Admin SPA** served from `/wwwroot` and lightweight **`.NET` and `TypeScript` Client SDKs**.

### Technology Stack Baseline
| Layer | Technology | Rationale |
| :--- | :--- | :--- |
| **Host & APIs** | .NET 10 (`net10.0`) ASP.NET Core Minimal API | Low ceremony, direct `ConfigDbContext` injection (no repository wrapper), built-in RFC 7807 `ProblemDetails` & rate limiting. |
| **Persistence** | PostgreSQL 17 + EF Core 10 (`Npgsql.EntityFrameworkCore.PostgreSQL`) | Code-First migrations, native `jsonb` storage, ACID multi-table write transactions, `pg_notify` cross-replica invalidation. |
| **Admin UI** | React 19 + TypeScript + Vite + Tailwind CSS | Thin SPA compiled into `src/FlagService.Api/wwwroot`; zero separate frontend hosting infrastructure. |
| **Control Plane Auth** | OIDC + BFF Cookie Auth (`SameSite=Strict`, `HttpOnly`, `Secure`) | Same-origin SPA avoids `localStorage` token exposure; RBAC policies enforce `Viewer`, `Editor`, and `Admin` roles. |
| **Data Plane Auth** | Scoped API Keys (`X-Api-Key`, SHA-256 hashed) | Environment-scoped keys cached in memory with instant cross-replica revocation via `pg_notify`. |
| **Client SDKs** | `FlagService.Sdk` (.NET) & `@fickle/sdk` (TypeScript) | Polling `GET /api/sdk/snapshot` with `If-None-Match` (`ETag`), fail-open startup, local lock-free evaluation. |
| **Observability** | OpenTelemetry (`System.Diagnostics.Metrics`) + Health Checks | `/health/live` & `/health/ready` probes plus counters/histograms for `200`/`304`/`401` polls, cache hits, and mutations. |
| **Testing** | xUnit + `WebApplicationFactory` + `Testcontainers.PostgreSql` + Vitest | Real PostgreSQL container testing for `jsonb`, optimistic concurrency, transactions, and multi-replica `LISTEN/NOTIFY`. |

---

## 2. Target Repository & Solution Layout

Expanding Section 7 of `system_architecture.md` into the complete repository layout:

```text
/
├── Fickle.sln
├── Directory.Build.props                       # Shared net10.0 settings, Nullable=enable, TreatWarningsAsErrors=true
├── Dockerfile                                  # Multi-stage build (Vite SPA -> .NET publish + efbundle -> runtime)
├── docker-compose.yml                          # Local PostgreSQL 17 + optional multi-replica test profile
├── .github/workflows/ci.yml                    # Build, lint, unit + Testcontainers integration tests, efbundle check
├── src/
│   ├── FlagService.Api/
│   │   ├── Program.cs                          # DI, OIDC/BFF auth, Minimal API groups, health checks, SPA fallback
│   │   ├── appsettings.json
│   │   ├── Data/
│   │   │   ├── ConfigDbContext.cs              # DbSets, Fluent API (snake_case, jsonb, indexes, append-only guard)
│   │   │   ├── DatabaseSeeder.cs               # Idempotent bootstrap of default environments (dev, staging, prod)
│   │   │   ├── Entities/
│   │   │   │   ├── ConfigEnvironment.cs
│   │   │   │   ├── ConfigEntry.cs
│   │   │   │   ├── ConfigOverride.cs
│   │   │   │   ├── AuditLog.cs
│   │   │   │   └── ApiKey.cs
│   │   │   └── Migrations/                     # EF Core Code-First migrations + audit_logs immutability trigger
│   │   ├── Domain/
│   │   │   ├── Enums.cs                        # ConfigKind, ConfigValueType, AuditAction
│   │   │   ├── KeyValidator.cs                 # Key & slug regex validation + max jsonb payload size checks
│   │   │   ├── ValueTypeValidator.cs           # Strict System.Text.Json verification & canonicalization
│   │   │   └── SnapshotBuilder.cs              # Single-query AsNoTracking() merge -> raw UTF-8 JSON + quoted ETag
│   │   ├── Cache/
│   │   │   ├── SnapshotCache.cs                # ConcurrentDictionary + per-env single-flight stampede lock
│   │   │   ├── ApiKeyCache.cs                  # key_hash -> (ApiKeyId, EnvironmentId) cache
│   │   │   ├── ApiKeyUsageFlusher.cs           # BackgroundService flushing LastUsedAt every 5 minutes
│   │   │   └── SnapshotInvalidationListener.cs # BackgroundService running Npgsql LISTEN (env_changed, api_key_revoked)
│   │   ├── Auth/
│   │   │   ├── ApiKeyAuthFilter.cs             # EndpointFilter for /api/sdk/*
│   │   │   ├── RolePolicies.cs                 # Viewer, Editor, Admin authorization policies
│   │   │   └── BffAuthEndpoints.cs             # /api/auth/login, /api/auth/logout, /api/auth/me (+ DevAuthHandler)
│   │   ├── Endpoints/
│   │   │   ├── AdminEnvironmentsEndpoints.cs   # GET / POST / PATCH /api/admin/environments
│   │   │   ├── AdminMatrixEndpoints.cs         # GET /api/admin/matrix
│   │   │   ├── AdminEntriesEndpoints.cs        # POST / PATCH / ARCHIVE /api/admin/entries
│   │   │   ├── AdminOverridesEndpoints.cs      # PUT / DELETE / POST rollback /api/admin/environments/{slug}/overrides/{key}
│   │   │   ├── AdminAuditEndpoints.cs          # GET /api/admin/audit (cursor-paginated)
│   │   │   ├── AdminApiKeysEndpoints.cs        # GET / POST / DELETE /api/admin/api-keys
│   │   │   └── SdkSnapshotEndpoints.cs         # GET /api/sdk/snapshot (ETag / 304 fast path)
│   │   ├── Observability/
│   │   │   ├── FlagServiceMetrics.cs           # OpenTelemetry Meter instruments
│   │   │   └── ListenerHealthCheck.cs          # Readiness probe checking DB + active LISTEN socket
│   │   └── wwwroot/                            # Compiled Vite React SPA output (gitignored, built in CI/Docker)
│   ├── FlagService.Sdk/                        # .NET Client SDK NuGet package
│   │   ├── IFlagClient.cs
│   │   ├── FlagClient.cs                       # Background ETag poller + atomic FrozenDictionary swap
│   │   ├── FlagClientOptions.cs
│   │   ├── LocalFlagClient.cs                  # In-memory / JSON file test double for consuming app tests
│   │   └── ServiceCollectionExtensions.cs
│   ├── sdk-ts/                                 # Zero-dependency TypeScript/Node Client SDK (@fickle/sdk)
│   │   ├── package.json
│   │   ├── tsconfig.json
│   │   └── src/
│   │       ├── client.ts
│   │       └── index.ts
│   └── web/                                    # React + TypeScript Admin SPA source
│       ├── package.json
│       ├── vite.config.ts
│       └── src/
│           ├── api/client.ts                   # Typed wrapper for /api/admin/* + ProblemDetails error parsing
│           ├── pages/
│           │   ├── MatrixPage.tsx              # Keys × Environments grid, search/filters, New Entry modal
│           │   ├── AuditPage.tsx               # Cursor-paginated audit feed, filters, one-click rollback trigger
│           │   └── ApiKeysPage.tsx             # Scoped key list, one-time secret modal, instant revocation
│           └── components/
│               ├── OverrideDrawer.tsx          # Type-aware input, live diff, required reason, 409 reload banner
│               ├── EntryModal.tsx              # Create / edit entry metadata & default value
│               └── JsonDiffView.tsx            # Side-by-side / inline JSON diff visualizer
└── tests/
    ├── FlagService.UnitTests/                  # Fast unit tests (validators, snapshot merging, SDK typed getters)
    └── FlagService.IntegrationTests/           # xUnit + WebApplicationFactory + Testcontainers.PostgreSql
```

---

## 3. Critical Architectural Refinements & Design Resolutions

Before implementation begins, six subtle edge cases implied by the architecture and supplementary design notes must be locked down consistently across all modules:

### 3.1 Separating Override Concurrency from Environment Revision Bumps
* **Nuance:** `ConfigOverride.Version` protects concurrent edits to the **same** `(EntryId, EnvironmentId)` cell (`409 Conflict`). Meanwhile, `ConfigEnvironment.Revision` is the monotonic `ETag` source for the entire environment. If two engineers simultaneously edit **different** keys in `dev`, tracking `ConfigEnvironment.Revision` via an EF Core in-memory `.IsConcurrencyToken()` check on the loaded entity would cause one request to fail falsely with `409 Conflict`.
* **Resolution:**
  1. Keep `ConfigOverride.Version` as an EF Core concurrency token validated against `expectedVersion` (`0` when creating a brand-new override; current `Version` when updating/deleting an existing override, returning `409 ProblemDetails` with the latest override state on mismatch).
  2. Increment `ConfigEnvironment.Revision` atomically in SQL inside the active transaction (`UPDATE environments SET revision = revision + 1 WHERE id = {envId} RETURNING revision`), serializing revision bumps cleanly at the row level without rejecting concurrent edits to unrelated keys.

### 3.2 Global Entry Mutations Must Bump Affected Environment Revisions
* **Nuance:** Creating an active `ConfigEntry`, updating an entry's `DefaultValue`, or archiving an entry (`ArchivedAt`) alters the resolved snapshot for environments that inherit the default (or all environments on create/archive).
* **Resolution:**
  * `POST /api/admin/entries`, `PATCH /api/admin/entries/{key}` (when `DefaultValue` changes), and `POST /api/admin/entries/{key}/archive` execute inside a transaction that increments `Revision` across all affected environments and executes `pg_notify('env_changed', envId)` for each.
  * When `DefaultValue` is modified or an active key is archived while any `IsProtected == true` environment exists (and inherits that key), enforce the same `Admin` role + non-empty `Reason` guardrail as protected override edits.

### 3.3 Dual-Layer Immutable Audit Ledger Enforcement
* **Nuance:** Fickle's core guarantee is an append-only ledger proving who changed every value.
* **Resolution:** Enforce immutability in depth:
  1. **Application Layer:** Override `ConfigDbContext.SaveChanges` / `SaveChangesAsync` to throw `InvalidOperationException` if `ChangeTracker` contains any `AuditLog` in `EntityState.Modified` or `EntityState.Deleted`.
  2. **Database Layer:** Include a PostgreSQL trigger in the initial EF Core migration (`BEFORE UPDATE OR DELETE ON audit_logs FOR EACH ROW EXECUTE FUNCTION prevent_audit_log_mutation()`) that raises a SQL exception, preventing accidental mutation even via raw SQL.
  3. **Audit Actions Enum:** `CREATED`, `DEFAULT_UPDATED`, `OVERRIDE_SET`, `OVERRIDE_CLEARED`, `ARCHIVED` (plus API key lifecycle events or structured metadata where appropriate).

### 3.4 Zero-Allocation Raw `jsonb` Snapshot Serialization
* **Nuance:** Values stored as `jsonb` strings in C# entities must never be double-serialized as escaped strings in API payloads, and `GET /api/sdk/snapshot` must handle high-frequency polling without repeated JSON serialization overhead.
* **Resolution:**
  * `ValueTypeValidator` parses incoming raw JSON via `JsonDocument.Parse`, enforces exact `JsonValueKind` matching (`Boolean` -> `True`/`False`; `String` -> `String`; `Number` -> finite `Number`; `Json` -> `Object`/`Array`), enforces a 64 KB per-value size ceiling, and outputs canonical UTF-8 JSON text for storage.
  * `SnapshotBuilder` writes stored `jsonb` literals directly via `Utf8JsonWriter.WriteRawValue` into a single `ReadOnlyMemory<byte>` buffer cached in `SnapshotCache` alongside its RFC 9110 strong quoted ETag (`"\"43\""`). Cache hits write the pre-serialized UTF-8 buffer straight to `HttpContext.Response.BodyWriter` with zero per-request allocations.
  * `SnapshotCache` uses a per-environment `SemaphoreSlim` (single-flight lock) on cache misses so a cold-start burst of polling services executes **one** `AsNoTracking()` SQL query per environment instead of triggering a cache stampede.

### 3.5 Unified `LISTEN/NOTIFY` Loop & Reconnect Cache Flush
* **Nuance:** Pooled EF Core connections cannot hold `LISTEN` state, and any transient PostgreSQL disconnect can drop `NOTIFY` messages emitted while disconnected.
* **Resolution:**
  * `SnapshotInvalidationListener` opens a dedicated non-pooled `NpgsqlConnection` configured with `KeepAlive=30` and subscribes to both `LISTEN env_changed` and `LISTEN api_key_revoked`.
  * In addition to transactional `SELECT pg_notify(...)` before `CommitTransactionAsync()`, the mutating replica immediately evicts its local in-process cache entry right after `CommitTransactionAsync()` completes so local read-after-write consistency is instantaneous.
  * On any socket error or PostgreSQL restart, the listener reconnects with jittered exponential backoff (`250ms` -> `5s` cap), **clears both `SnapshotCache` and `ApiKeyCache` completely** immediately after re-establishing `LISTEN`, and updates its readiness state for `/health/ready`.

### 3.6 Unified Rollback Semantics
* **Resolution:** `POST /api/admin/environments/{slug}/overrides/{key}/rollback` accepts `{ auditLogId, expectedVersion, reason }`:
  * Verifies the referenced `AuditLog` belongs to `{key}` and `{slug}`.
  * If `AuditLog.PreviousValue` is non-null, upserts `ConfigOverride.Value = PreviousValue` and logs a new forward `AuditLog` (`Action = OVERRIDE_SET`).
  * If `AuditLog.PreviousValue` is `null` (rolling back the initial override that overrode an inherited default), removes the `ConfigOverride` row and logs `Action = OVERRIDE_CLEARED` (`NewValue = null`).
  * In the Admin UI, clicking **"Rollback to this value"** on an audit row opens `OverrideDrawer` pre-populated with `PreviousValue` and default reason `"Rollback to audit #<id>"`, giving the engineer a live before/after diff preview before confirming.

---

## 4. Complete REST API Contract & Error Model

All error responses use **RFC 7807 `application/problem+json`** (`ProblemDetails`), including validation failures (`400`), unauthenticated requests (`401`), role violations (`403`), missing resources (`404`), and optimistic concurrency mismatches (`409`, carrying `extensions.currentVersion` and `extensions.currentValue`).

### Validation & Identifier Rules
* **`ConfigEntry.Key`:** Immutable, `^[a-z0-9][a-z0-9._-]{2,99}$` (lowercase alphanumeric, dots, underscores, hyphens; URL-safe).
* **`ConfigEnvironment.Slug`:** Immutable, `^[a-z0-9][a-z0-9-]{1,31}$` (e.g., `dev`, `staging`, `prod`).
* **Raw API Key Format:** `cfg_<slug>_<32-char-cryptographic-random>` -> `KeyPrefix = "cfg_<slug>_<first4>"`, `KeyHash = lowercase SHA-256 hex`.

### Endpoint Matrix
| Plane | Method & Route | Auth / Min Role | Purpose & Side Effects |
| :--- | :--- | :--- | :--- |
| **Data** | `GET /api/sdk/snapshot` | `X-Api-Key` | Returns `304 Not Modified` when `If-None-Match` matches quoted `ETag`; otherwise `200 OK` with `{ environment, revision, values }` + `ETag: "<revision>"`. Queues non-blocking `LastUsedAt`. |
| **Auth** | `GET /api/auth/login` | Anonymous | Initiates OIDC Challenge (or local dev persona login in `Development`). |
| **Auth** | `POST /api/auth/logout` | Cookie (`Viewer`+) | Clears BFF session cookie and signs out. |
| **Auth** | `GET /api/auth/me` | Cookie (`Viewer`+) | Returns `{ id, email, displayName, role }` (`Viewer` \| `Editor` \| `Admin`) + CSRF token. |
| **Control** | `GET /api/admin/matrix` | `Viewer`+ | Single-query projection of environments + entries + overrides map. Filters: `kind`, `valueType`, `search`, `includeArchived`. |
| **Control** | `GET /api/admin/environments` | `Viewer`+ | Lists all environments ordered by creation/display order. |
| **Control** | `POST /api/admin/environments` | `Admin` | Creates a new `ConfigEnvironment` (`slug`, `name`, `isProtected`). |
| **Control** | `PATCH /api/admin/environments/{slug}` | `Admin` | Updates environment `name` or `isProtected` guardrail flag. |
| **Control** | `POST /api/admin/entries` | `Editor`+ (`Admin` if protected env exists & reason policy applies) | Creates `ConfigEntry`, validates `DefaultValue` against `ValueType`, writes `CREATED` audit log, bumps env revisions, notifies `env_changed`. |
| **Control** | `PATCH /api/admin/entries/{key}` | `Editor`+ (`Admin` + `Reason` if `DefaultValue` affects protected env) | Updates `description` and/or `defaultValue`. Logs `DEFAULT_UPDATED` and invalidates affected environment caches when `defaultValue` changes. |
| **Control** | `POST /api/admin/entries/{key}/archive` | `Editor`+ (`Admin` + `Reason` if protected env exists) | Soft-deletes entry (`ArchivedAt = UtcNow`), logs `ARCHIVED`, bumps all environment revisions, notifies `env_changed`. |
| **Control** | `PUT /api/admin/environments/{slug}/overrides/{key}` | `Editor`+ (`Admin` + `Reason` if `IsProtected`) | Upserts `ConfigOverride` checking `expectedVersion`, logs `OVERRIDE_SET`, bumps `Revision`, notifies `env_changed`. Returns `409` on stale version. |
| **Control** | `DELETE /api/admin/environments/{slug}/overrides/{key}` | `Editor`+ (`Admin` + `Reason` if `IsProtected`) | Deletes `ConfigOverride` checking `expectedVersion` (reverts to `DefaultValue`), logs `OVERRIDE_CLEARED`, bumps `Revision`, notifies `env_changed`. |
| **Control** | `POST /api/admin/environments/{slug}/overrides/{key}/rollback` | `Editor`+ (`Admin` + `Reason` if `IsProtected`) | Applies `AuditLog.PreviousValue` as a forward write (`OVERRIDE_SET` or `OVERRIDE_CLEARED`) with `expectedVersion` check. |
| **Control** | `GET /api/admin/audit` | `Viewer`+ | Keyset/cursor-paginated feed (`?env=&key=&actor=&action=&cursor=&limit=50`) ordered by `Id DESC`. |
| **Control** | `GET /api/admin/api-keys` | `Admin` | Lists metadata (`id`, `environmentSlug`, `label`, `keyPrefix`, `createdAt`, `lastUsedAt`, `revokedAt`)—never hashes or secrets. |
| **Control** | `POST /api/admin/api-keys` | `Admin` | Issues a new environment-scoped key; returns plaintext `rawKey` **once** (`201 Created`). Multiple active keys per env supported. |
| **Control** | `DELETE /api/admin/api-keys/{id}` | `Admin` | Sets `RevokedAt = UtcNow` and emits `pg_notify('api_key_revoked', keyHash)` for instant multi-replica eviction. |
| **Ops** | `GET /health/live` | Anonymous | Process liveness probe (`200 OK`, zero DB calls). |
| **Ops** | `GET /health/ready` | Anonymous | Readiness probe verifying PostgreSQL query connectivity + active `LISTEN` connection (`200 OK` / `503 Service Unavailable`). |

---

## 5. Phased Implementation Roadmap

```mermaid
flowchart LR
    P1["Phase 1: Scaffolding & EF Core Schema"] --> P2["Phase 2: Validators, Snapshot Cache & LISTEN/NOTIFY"]
    P2 --> P3["Phase 3: Auth, RBAC & Data Plane (/api/sdk/snapshot)"]
    P2 --> P4["Phase 4: Control Plane & Transactional Audit APIs"]
    P3 --> P6["Phase 6: Client SDKs (.NET & TypeScript)"]
    P4 --> P5["Phase 5: React/TS Admin SPA (/wwwroot)"]
    P3 --> P7["Phase 7: Observability, Hardening & Integration Suite"]
    P4 --> P7
    P5 --> P8["Phase 8: Docker, Migration Bundle & CI/CD"]
    P6 --> P8
    P7 --> P8
```

---

### Phase 1: Solution Scaffolding, Local Infrastructure & EF Core Persistence
**Goal:** Stand up the buildable solution, local PostgreSQL environment, Code-First schema, and append-only audit database guarantees.

* **Tasks:**
  1. Create `Fickle.sln`, `Directory.Build.props` (`net10.0`, `Nullable=enable`, `ImplicitUsings=enable`, `TreatWarningsAsErrors=true`), `.gitignore`, and `docker-compose.yml` running PostgreSQL 17 with a healthcheck.
  2. Scaffold `src/FlagService.Api`, `src/FlagService.Sdk`, `tests/FlagService.UnitTests`, and `tests/FlagService.IntegrationTests`.
  3. Implement domain enums (`ConfigKind`, `ConfigValueType`, `AuditAction`) and entities (`ConfigEnvironment`, `ConfigEntry`, `ConfigOverride`, `AuditLog`, `ApiKey`) matching Section 5 of `system_architecture.md`.
  4. Configure `ConfigDbContext` Fluent mappings:
     * Snake-case table and column naming (`UseSnakeCaseNamingConvention()` or explicit mappings for `environments`, `config_entries`, `config_overrides`, `audit_logs`, `api_keys`).
     * `jsonb` column types for `DefaultValue`, `Value`, `PreviousValue`, `NewValue`.
     * Composite primary key `(EntryId, EnvironmentId)` and `.IsConcurrencyToken()` on `ConfigOverride.Version`.
     * Unique indexes on `environments.slug`, `config_entries.key`, and `api_keys.key_hash`.
     * Descending composite indexes on `audit_logs (entry_key, occurred_at DESC)` and `audit_logs (environment_id, occurred_at DESC)` plus keyset pagination support on `id DESC`.
     * `SaveChanges` / `SaveChangesAsync` guard blocking `Modified` or `Deleted` state on `AuditLog` entities.
  5. Generate `InitialCreate` EF Core migration and append custom migration SQL creating the `prevent_audit_log_mutation()` trigger on `audit_logs`.
  6. Implement `DatabaseSeeder` to idempotently seed `dev` (`IsProtected = false`), `staging` (`IsProtected = false`), and `prod` (`IsProtected = true`) when `environments` is empty (configurable via `SeedDefaultEnvironments`).
* **Deliverables & Exit Criteria:**
  * `docker compose up -d` starts PostgreSQL cleanly; `dotnet ef database update` applies `InitialCreate`.
  * Attempting `UPDATE audit_logs` or `DELETE FROM audit_logs` in PostgreSQL raises an immutability exception.

---

### Phase 2: Core Domain Logic, Caching & `LISTEN/NOTIFY` Sync Engine
**Goal:** Build the strict JSON type validator, zero-allocation snapshot builder, in-memory caches, batched key-usage flusher, and resilient PostgreSQL `LISTEN/NOTIFY` background service.

* **Tasks:**
  1. Implement `KeyValidator` (regex checks for entry keys and environment slugs, non-empty trimmed reason check, 64 KB max JSON byte length).
  2. Implement `ValueTypeValidator`:
     * Validates raw JSON against `ConfigValueType` (`Boolean`, `String`, `Number`, `Json`) using `System.Text.Json`.
     * Rejects stringified primitives (e.g., `"true"` for `Boolean`, `"42"` for `Number`) and malformed JSON; returns normalized compact UTF-8 JSON string.
  3. Implement `SnapshotBuilder`:
     * Queries `ConfigEnvironment` (`AsNoTracking()`) and active `ConfigEntry` (`ArchivedAt == null`) left-joined with `ConfigOverride` for `EnvironmentId` in a single SQL round-trip.
     * Applies value resolution (`Override.Value ?? Entry.DefaultValue`) and writes pre-serialized UTF-8 bytes `{ "environment": "<slug>", "revision": 43, "values": { ... } }` via `Utf8JsonWriter.WriteRawValue`, paired with strong quoted `ETag` (`"\"43\""`).
  4. Implement `SnapshotCache` (`ConcurrentDictionary<Guid, CachedSnapshot>`) with per-environment `SemaphoreSlim` single-flight loading, `Evict(Guid envId)`, and `ClearAll()`.
  5. Implement `ApiKeyCache` (`ConcurrentDictionary<string, CachedApiKey>`) and `ApiKeyUsageFlusher` (`BackgroundService` using a 5-minute `PeriodicTimer` to batch-update `api_keys.last_used_at` via single bulk SQL `UPDATE` without blocking Data Plane reads).
  6. Implement `SnapshotInvalidationListener` (`BackgroundService`):
     * Dedicated non-pooled `NpgsqlConnection` (`KeepAlive=30`, `Pooling=false`).
     * Executes `LISTEN env_changed; LISTEN api_key_revoked;` and loops on `conn.WaitAsync(stoppingToken)`.
     * Routes `env_changed` notifications to `SnapshotCache.Evict(envId)` and `api_key_revoked` notifications to `ApiKeyCache.Evict(keyHash)`.
     * Wraps connection lifecycle in jittered exponential backoff; upon every reconnection after failure, invokes `SnapshotCache.ClearAll()` and `ApiKeyCache.ClearAll()` to eliminate any window of missed notifications.
* **Deliverables & Exit Criteria:**
  * Unit tests reach 100% branch coverage on `ValueTypeValidator`, `KeyValidator`, and `SnapshotBuilder` resolution hierarchy.
  * Component integration test confirms `SELECT pg_notify('env_changed', ...)` evicts cached snapshots within milliseconds.

---

### Phase 3: Authentication, RBAC & Data Plane Endpoint (`/api/sdk/snapshot`)
**Goal:** Deliver the ultra-fast `ETag`-cached Data Plane read endpoint and secure Control Plane authentication/authorization foundation.

* **Tasks:**
  1. Implement `ApiKeyAuthFilter`:
     * Extracts `X-Api-Key`, validates format quickly, computes SHA-256 hex digest, and looks up `ApiKeyCache` (falling back to `ConfigDbContext.ApiKeys.AsNoTracking().Where(k => k.KeyHash == hash && k.RevokedAt == null)` on cache miss).
     * Records `ApiKeyUsageFlusher.Touch(apiKeyId, UtcNow)` in memory (`O(1)` lock-free dictionary update).
     * Populates `HttpContext.Items["EnvironmentId"]` or short-circuits with `401 Unauthorized` (`ProblemDetails`).
  2. Implement `SdkSnapshotEndpoints` (`GET /api/sdk/snapshot`):
     * Fetches `CachedSnapshot` from `SnapshotCache` (loading via `SnapshotBuilder` on cache miss).
     * Evaluates `If-None-Match` header (supporting exact match `"\"43\""`, weak tag `W/"43"`, comma-separated tag lists, and `*`).
     * Returns `304 Not Modified` with `ETag` header and empty body on match (0 DB hits), or `200 OK` writing `CachedSnapshot.Utf8JsonBytes` directly with `Content-Type: application/json; charset=utf-8`, `ETag`, and `Cache-Control: private, no-cache`.
  3. Implement Control Plane BFF Auth & RBAC (`RolePolicies.cs`, `BffAuthEndpoints.cs`):
     * Configure ASP.NET Core Cookie + OpenID Connect authentication (`SameSite=Strict`, `HttpOnly=true`, `SecurePolicy=Always` in non-dev) and antiforgery validation (`X-CSRF-Token`) on state-changing `/api/admin/*` endpoints.
     * Map IdP role/group claims into three hierarchical policies:
       * `Viewer`: read-only access to matrix, environments, and audit history.
       * `Editor`: create/update entries and mutate overrides in **unprotected** environments (`IsProtected == false`).
       * `Admin`: mutate overrides/defaults in **protected** environments (`IsProtected == true`), manage environments, and issue/revoke API keys.
     * Add an explicit `Development`-only persona switcher handler (gated strictly by `env.IsDevelopment()` and `Auth:UseDevPersona == true`) so developers and UI tests can verify `Viewer`, `Editor`, and `Admin` flows locally without an external OIDC server.
* **Deliverables & Exit Criteria:**
  * `/api/sdk/snapshot` passes `200` -> `304` -> `401` (invalid/revoked key) integration tests.
  * RBAC integration tests confirm `Viewer` cannot mutate, `Editor` cannot modify protected environments or API keys, and `Admin` passes policy checks.

---

### Phase 4: Control Plane Endpoints & Transactional Audit Workflows
**Goal:** Implement all `/api/admin/*` endpoints injecting `ConfigDbContext` directly (no repository abstraction), using atomic SQL transactions, strict guardrail validation, optimistic concurrency (`409 Conflict`), and `pg_notify` invalidation.

* **Tasks:**
  1. Register global `AddProblemDetails()` and exception-to-`ProblemDetails` middleware (translating `DbUpdateConcurrencyException` into structured `409 Conflict`).
  2. Implement `AdminMatrixEndpoints` (`GET /api/admin/matrix`):
     * Executes two lightweight `AsNoTracking()` queries (all `environments` + filtered `config_entries` with `config_overrides`) and shapes the denormalized grid response shown in Section 4.2 of `system_architecture.md`, embedding `DefaultValue` and `Override.Value` as raw JSON elements.
  3. Implement `AdminEnvironmentsEndpoints` (`GET`, `POST`, `PATCH /api/admin/environments`).
  4. Implement `AdminEntriesEndpoints`:
     * `POST /api/admin/entries`: validates key regex + `DefaultValue` type, checks duplicate keys (`409`), inserts `ConfigEntry` + `AuditLog(CREATED)`, bumps environment revisions, triggers `pg_notify`, and evicts `SnapshotCache`.
     * `PATCH /api/admin/entries/{key}`: updates `Description` and optionally `DefaultValue` (enforcing `ValueType`, protected-env `Admin` + `Reason` check, `AuditLog(DEFAULT_UPDATED)`, revision bump, and `pg_notify`).
     * `POST /api/admin/entries/{key}/archive`: sets `ArchivedAt = UtcNow` (idempotent check if already archived), enforces protected-env `Admin` + `Reason`, records `AuditLog(ARCHIVED)`, bumps all environment revisions, and triggers `pg_notify`.
  5. Implement `AdminOverridesEndpoints`:
     * `PUT /api/admin/environments/{slug}/overrides/{key}`:
       * Rejects archived entries (`409`/`400`), validates value against `Entry.ValueType`, enforces `Admin` + non-empty `Reason` when `env.IsProtected`.
       * Begins SQL transaction; checks `expectedVersion` (`0` if override does not yet exist, `override.Version` if it exists; returns `409` with latest override if mismatched).
       * Upserts `ConfigOverride` (`Version + 1`, `UpdatedAt`, `UpdatedBy`), appends `AuditLog(OVERRIDE_SET, PreviousValue, NewValue, Reason)`, atomically increments `ConfigEnvironment.Revision`, executes `SELECT pg_notify('env_changed', {envId})`, commits transaction, and evicts local `SnapshotCache`.
     * `DELETE /api/admin/environments/{slug}/overrides/{key}`:
       * Enforces protected-env `Admin` + `Reason` and `expectedVersion`, deletes `ConfigOverride`, appends `AuditLog(OVERRIDE_CLEARED, PreviousValue, NewValue: null, Reason)`, increments `Revision`, notifies, commits, and evicts local cache.
     * `POST /api/admin/environments/{slug}/overrides/{key}/rollback`:
       * Loads target `AuditLog` by `auditLogId`, verifies `(EntryKey, EnvironmentId)` match, and delegates through the exact same transactional upsert/clear pipeline using `AuditLog.PreviousValue` and `expectedVersion`.
  6. Implement `AdminAuditEndpoints` (`GET /api/admin/audit`):
     * Supports filters `env` (slug), `key` (exact or prefix), `actor` (email/id), `action`, `cursor` (`lastSeenAuditId`), and `limit` (default `50`, max `200`).
     * Returns `{ items: [...], nextCursor: <long?> }`.
  7. Implement `AdminApiKeysEndpoints` (`GET`, `POST`, `DELETE /api/admin/api-keys`):
     * Generates 32 bytes of `RandomNumberGenerator` entropy encoded into `cfg_<slug>_<token>`, stores only `KeyPrefix` and SHA-256 `KeyHash`, returns plaintext key once on `POST`.
     * On `DELETE /api/admin/api-keys/{id}`, sets `RevokedAt = UtcNow`, executes `SELECT pg_notify('api_key_revoked', {keyHash})`, and evicts local `ApiKeyCache`.
* **Deliverables & Exit Criteria:**
  * Every endpoint in Section 4 returns exact DTOs and RFC 7807 `ProblemDetails` errors.
  * Every mutating operation produces an atomic `AuditLog` row and bumps `Revision` within a single transaction.

---

### Phase 5: Admin SPA (`/src/web`) & Static Asset Hosting
**Goal:** Build the React + TypeScript Admin UI covering all visualization, type-aware editing, diffing, rollback, and API key workflows, served directly by `FlagService.Api`.

* **Tasks:**
  1. Initialize Vite + React 19 + TypeScript + Tailwind CSS in `src/web`:
     * Configure `vite.config.ts` build `outDir: '../FlagService.Api/wwwroot'` (`emptyOutDir: true`) and local dev server proxy (`/api` and `/health` -> `http://localhost:5000`).
     * Configure `Program.cs` static file middleware and SPA fallback (`MapFallbackToFile("index.html")` applied only to non-`/api` and non-`/health` routes).
  2. Implement `src/web/src/api/client.ts`:
     * Typed methods for all Control Plane & BFF endpoints, automatic `X-CSRF-Token` attachment, `401` login redirect handling, and structured `ProblemDetails` error objects (exposing `409 Conflict` server state to UI components).
  3. Build **App Shell & Role Banner**:
     * Navigation bar (`Matrix`, `Audit Log`, `API Keys`), signed-in user badge (`email` + `Viewer`/`Editor`/`Admin` role pill), and local dev persona switcher dropdown when running in `Development`.
  4. Build **Environment Matrix Page (`MatrixPage.tsx` & `EntryModal.tsx`)**:
     * Search bar, `Kind` filter (`All` | `Flag` | `Config`), `ValueType` filter, `Include Archived` toggle, and `+ New Entry` button (visible to `Editor`+).
     * Responsive sticky-header matrix grid: rows = entries (displaying `Key`, `Kind` icon, `ValueType` badge, `Description`, archive action); columns = environments (displaying `Name`, `Protected` lock badge, live `Revision`).
     * Cell visualization: muted "Default" pill when `overrides[slug] == null` vs. highlighted active badge + formatted value when overridden.
  5. Build **Override Editor & Diff Drawer (`OverrideDrawer.tsx` & `JsonDiffView.tsx`)**:
     * Opens on matrix cell click (read-only view for `Viewer` or `Editor` on protected env, with clear role notice).
     * Type-aware editor controls:
       * `Boolean`: Accessible toggle switch (`true` / `false`).
       * `Number`: Validated numeric input.
       * `String`: Text/multiline input.
       * `Json`: Monospace JSON editor with live `JSON.parse` syntax validation and "Format JSON" action.
     * Live `JsonDiffView` comparing current resolved value (indicating whether inherited default or explicit override v`N`) against the draft value.
     * Mandatory `Reason` text input whenever `environment.isProtected === true` (and optional audit note on unprotected environments).
     * **"Clear Override (Revert to Default)"** button when an explicit override is active.
     * **`409 Conflict` Resolution Banner:** If another engineer saved first, displays who updated the value and a one-click **"Reload Latest Value"** button that refreshes `expectedVersion` and updates the diff preview cleanly.
  6. Build **Audit Timeline Page (`AuditPage.tsx`)**:
     * Filter bar (`Environment`, `Entry Key`, `Actor`, `Action`) synchronized with URL query params (so matrix cells can deep-link directly to `/audit?key=checkout.apple_pay_enabled&env=prod`).
     * Chronological timeline cards rendering actor, timestamp, environment badge, action pill, reason quote, and `JsonDiffView` (`PreviousValue` -> `NewValue`).
     * **"Rollback to this value"** button on override mutations that opens `OverrideDrawer` pre-filled with `PreviousValue`, `auditLogId`, and default reason `"Rollback to audit #<id>"`.
  7. Build **API Key Management Page (`ApiKeysPage.tsx`)**:
     * Environment selector + table of active and revoked keys (`Label`, `KeyPrefix`, `Created`, `Last Used`, `Status`).
     * **"Create API Key"** modal showing the generated secret **once** in a copyable code box with an explicit "I have saved this key" dismissal guard.
     * **"Revoke"** confirmation modal noting immediate revocation across all replicas (while leaving sibling keys active for zero-downtime rotation).
* **Deliverables & Exit Criteria:**
  * `npm run build` outputs production assets into `src/FlagService.Api/wwwroot` with zero TypeScript or lint errors.
  * Vitest component tests cover `OverrideDrawer` type controls, protected-env `Reason` enforcement, `409` conflict banner, and `JsonDiffView`.

---

### Phase 6: Consuming Client SDKs (`.NET` & `TypeScript`)
**Goal:** Provide idiomatic, resilient, zero/minimal-dependency client libraries so consuming services evaluate flags and config locally in nanoseconds and survive FlagService outages gracefully.

* **Tasks:**
  1. **`.NET` Client SDK (`src/FlagService.Sdk`):**
     * Define `IFlagClient`:
       * `bool GetBool(string key, bool defaultValue = false)`
       * `string GetString(string key, string defaultValue = "")`
       * `int GetInt(string key, int defaultValue = 0)`
       * `double GetDouble(string key, double defaultValue = 0d)`
       * `T GetJson<T>(string key, T defaultValue)`
     * Implement `FlagClient` + `FlagClientOptions` (`BaseUrl`, `ApiKey`, `PollInterval = 45s`, `StartupTimeout = 2.5s`, `FailOpenOnStartup = true`):
       * On startup (`IHostedService.StartAsync`), attempts initial `GET /api/sdk/snapshot` within `StartupTimeout`. If unreachable and `FailOpenOnStartup == true`, logs a warning and starts with an empty snapshot (returning caller `defaultValue` fallbacks) while continuing background polling; if `FailOpenOnStartup == false`, throws on startup.
       * Background `PeriodicTimer` / delay loop adds `±10%` random jitter per poll cycle, sends `X-Api-Key` + `If-None-Match: <lastETag>`, ignores `304` with zero allocations, and on `200 OK` parses `values` into an immutable `FrozenDictionary<string, JsonElement>` swapped atomically via `Volatile.Write`.
       * Type mismatches or missing keys log at `Debug`/`Warning` level and return `defaultValue` without throwing exceptions into application request paths.
     * Implement `LocalFlagClient` (accepting `IDictionary<string, object?>` or a local JSON file path) and `IServiceCollection.AddFlagService(...)` DI extensions so consuming app unit tests never require a running FlagService server.
  2. **`TypeScript` Client SDK (`src/sdk-ts` — `@fickle/sdk`):**
     * Zero-dependency implementation using standard `fetch`:
       * `await client.init()` with `AbortSignal.timeout(startupTimeoutMs)` and `failOpen: true` default.
       * Jittered polling timer (calling `.unref?.()` in Node.js so CLI tools/tests exit cleanly) + `client.close()`.
       * Atomic `Map<string, unknown>` reference swap on `200 OK`, no-op on `304 Not Modified`.
       * Safe typed getters: `getBool`, `getString`, `getNumber`, `getJson<T>`, plus `FlagClient.fromStatic(record)` for unit tests.
* **Deliverables & Exit Criteria:**
  * Both SDKs pass automated tests covering: initial `200` load, `304` ETag steady state, `200` live update after override mutation, fail-open cold start when server is down, last-known-good retention when server drops mid-run, type-mismatch fallback safety, and local static test doubles.

---

### Phase 7: Observability, Security Hardening & Verification Suite
**Goal:** Harden operational resilience and prove every architectural invariant against a real PostgreSQL instance using `Testcontainers.PostgreSql`.

* **Tasks:**
  1. **Health Probes:**
     * `GET /health/live`: always returns `200 OK` when Kestrel is responsive.
     * `GET /health/ready`: runs `ListenerHealthCheck` verifying `ConfigDbContext.Database.CanConnectAsync()` AND `SnapshotInvalidationListener.IsListening == true` (`503` otherwise so orchestrators hold traffic until `LISTEN` is active).
  2. **OpenTelemetry Metrics & Structured Logging (`FlagServiceMetrics.cs`):**
     * Emit `sdk_snapshot_requests_total` (`status=200|304|401`, `env`), `snapshot_cache_hits_total` (`env`), `snapshot_cache_misses_total` (`env`), `admin_mutations_total` (`action`, `env`), and `snapshot_build_duration_ms`.
     * Scrub `X-Api-Key`, `Cookie`, and `Authorization` headers from all HTTP logs; bind structured correlation tags (`EntryKey`, `EnvironmentSlug`, `ActorId`).
  3. **Security Hardening:**
     * Configure ASP.NET Core `RateLimiter`: per-key token bucket on `/api/sdk/snapshot` (protects against misconfigured tight-loop pollers while permitting legitimate fleet traffic) and per-user/IP rate limits on `/api/admin/*` and `/api/auth/*`.
     * Apply response security headers (`X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: strict-origin-when-cross-origin`, and strict `Content-Security-Policy` for the Admin SPA).
  4. **Comprehensive Integration Test Suite (`tests/FlagService.IntegrationTests`):**
     * Implement shared `PostgresContainerFixture` (`IAsyncLifetime` booting `postgres:17-alpine` via `Testcontainers.PostgreSql`) and custom `FlagServiceAppFactory` (`WebApplicationFactory<Program>`).
     * Execute all 7 mandatory verification scenarios:
       1. **Audit Atomicity Test:** Inject fault mid-transaction and assert neither `config_overrides`, `environments.revision`, nor `audit_logs` committed partial data.
       2. **Optimistic Concurrency & Non-Interference Test:** Fire two concurrent `PUT` requests for the *same* key with `expectedVersion = 1` (assert one `200 OK`, one `409 Conflict`); fire two concurrent `PUT` requests for *different* keys in the same environment (assert both return `200 OK` and `Revision` increments by `+2`).
       3. **Strict Type & Key Validation Test:** Assert `"true"` fails `Boolean`, `"123"` fails `Number`, malformed JSON fails `Json`, and invalid key formats (`UPPERCASE`, spaces, `<3` chars) return `400 ProblemDetails`.
       4. **Zero-DB `304` Fast-Path Test:** Poll `/api/sdk/snapshot` (`200 OK` + `ETag`), attach an EF Core `DbCommandInterceptor` counter, poll again with `If-None-Match`, and assert `304 Not Modified` with **exact `0` SQL commands executed**.
       5. **Protected Environment Guardrail Test:** Assert `Editor` editing `prod` gets `403 Forbidden`; `Admin` editing `prod` with blank `Reason` gets `400 Bad Request`; `Admin` with valid `Reason` gets `200 OK` and records `Reason` in `audit_logs`.
       6. **Multi-Replica `LISTEN/NOTIFY` Invalidation Test:** Boot **two** `WebApplicationFactory` instances against the same Testcontainers PostgreSQL DB; warm `SnapshotCache` and `ApiKeyCache` on Replica B; mutate an override on Replica A and assert Replica B serves the new `Revision` and value; revoke an API key on Replica A and assert Replica B immediately rejects it with `401 Unauthorized`.
       7. **Audit Ledger Immutability Test:** Assert direct SQL `UPDATE` and `DELETE` against `audit_logs` fail via the PostgreSQL trigger.
* **Deliverables & Exit Criteria:**
  * `dotnet test` passes 100% of unit and Testcontainers integration tests deterministically.

---

### Phase 8: Containerization, Migration Bundle & CI/CD Pipeline
**Goal:** Package the modular monolith into a production-ready container image with an automated CI pipeline and safe database migration deployment workflow.

* **Tasks:**
  1. Author multi-stage `Dockerfile`:
     * **Stage 1 (`web-build`, `node:24-alpine`):** `npm ci` + `npm run build` in `/src/web` (outputs compiled SPA assets).
     * **Stage 2 (`dotnet-build`, `mcr.microsoft.com/dotnet/sdk:10.0`):** Restores, builds, publishes `FlagService.Api` (incorporating compiled `wwwroot`), and generates self-contained EF Core migration binary (`efbundle`).
     * **Stage 3 (`runtime`, `mcr.microsoft.com/dotnet/aspnet:10.0`):** Runs as non-root user (`APP_UID`), exposes port `8080`, configures `/health/live` container healthcheck.
  2. Create `.github/workflows/ci.yml`:
     * Runs on pull requests and pushes to `main`.
     * Job 1: Node 24 — lint, typecheck, and Vitest unit tests for `src/web` and `src/sdk-ts`, plus production Vite build check.
     * Job 2: .NET 10 + Docker — `dotnet restore`, `dotnet build --warnaserror`, `dotnet test` (unit + Testcontainers PostgreSQL integration suite), and `dotnet ef migrations bundle` verification.
     * Job 3: Docker image build smoke test (`docker build`).
  3. Document operational deployment runbook in `README.md`:
     * Local quickstart (`docker compose up -d` + `dotnet run --project src/FlagService.Api`).
     * Production pre-deploy step executing `./efbundle --connection "$POSTGRES_CONNECTION_STRING"` prior to rolling out new container replicas (requiring additive, backward-compatible migrations).
* **Deliverables & Exit Criteria:**
  * Single container image serves the Admin SPA at `/`, Control Plane at `/api/admin/*`, Data Plane at `/api/sdk/snapshot`, and probes at `/health/*`.
  * CI workflow runs green end-to-end.

---

## 6. Technical Risk Register & Mitigations

| Risk | Impact | Mitigation Built Into Plan |
| :--- | :--- | :--- |
| **PostgreSQL restart or network blip drops `LISTEN` connection** | Replicas miss `NOTIFY` events and serve stale snapshots or revoked keys. | `SnapshotInvalidationListener` runs an exponential-backoff reconnect loop, clears **both** `SnapshotCache` and `ApiKeyCache` on reconnect, and marks `/health/ready` unhealthy while disconnected. |
| **Cold-start cache stampede from hundreds of SDK pollers** | Spike of identical `LEFT JOIN` queries against PostgreSQL on replica boot or cache eviction. | `SnapshotCache` guards misses with a per-environment `SemaphoreSlim` single-flight lock + SDKs apply `±10%` polling jitter. |
| **Write amplification from tracking `ApiKey.LastUsedAt`** | Every read-only SDK poll becomes a PostgreSQL `UPDATE`, degrading throughput. | `ApiKeyAuthFilter` updates an in-memory `ConcurrentDictionary` (`O(1)`), and `ApiKeyUsageFlusher` flushes batched timestamps once every 5 minutes. |
| **False `409 Conflict` when two engineers edit *different* keys in the same environment** | Poor Admin UX under concurrent team usage. | Optimistic concurrency (`expectedVersion`) is scoped strictly to `ConfigOverride.Version`, while `ConfigEnvironment.Revision` increments atomically in SQL (`SET revision = revision + 1`). |
| **Teams accidentally store secrets/credentials in config entries** | Plaintext exposure to any `Viewer` user or environment SDK key holder. | Admin UI displays persistent non-secret warning banners in `EntryModal` and `OverrideDrawer`; optional regex lint warns if a value resembles common secret prefixes (`sk_live_`, `AKIA`, PEM headers). |
| **FlagService outage during consuming service cold start or runtime** | Downstream service outage if coupled tightly to config server availability. | Client SDKs default to `FailOpenOnStartup = true` (2.5s timeout -> hardcoded fallback) and retain last-known-good in-memory snapshot indefinitely during transient FlagService downtime. |
