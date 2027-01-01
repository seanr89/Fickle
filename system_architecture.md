# Self-Service Config & Feature Flag Service — Architecture

A lightweight **.NET Minimal API** backed by **PostgreSQL (EF Core Code-First)** with a dedicated **Admin UI** for visualizing and managing feature toggles and typed environment config overrides—without the operational overhead or cost of LaunchDarkly.

---

## 1. Scope & Core Principles

* **In Scope (v1):** Boolean feature toggles, typed environment config overrides (`boolean`, `string`, `number`, `json`), environment isolation, immutable audit logging, a fast `ETag`-cached read path for consuming apps, and a built-in Admin UI to visualize matrices, diffs, and audit history.
* **Out of Scope (v1):** User-attribute targeting rules (e.g., percentage rollouts by user ID), real-time WebSocket streaming (HTTP `ETag` polling is simpler and self-healing), and secret storage (keep credentials in AWS Secrets Manager / Key Vault; treat every value here as non-secret operational config).
* **Unified Domain Concept:** Feature flags and config entries share the exact same storage model and lifecycle—a feature flag is simply a `boolean` config entry tagged with `Kind = Flag` for UI grouping.
* **Resilient Read Path:** Consuming services never make per-flag HTTP calls. They poll a single environment snapshot endpoint using `If-None-Match` (`ETag`), cache the flat JSON map in memory, and evaluate locally in nanoseconds. If the config API goes down, consumers continue running on their last-known-good snapshot.

---

## 2. Confirmed Architectural Decisions

* **Database:** **PostgreSQL** via **EF Core Code-First** (`Npgsql.EntityFrameworkCore.PostgreSQL`). Guarantees atomic writes (override + audit log + revision bump in one SQL transaction) and effortless cross-environment diffing.
* **Deployment Topology:** **Single Modular Monolith**—one deployable .NET container serves the Control Plane API (`/api/admin/*`), Data Plane API (`/api/sdk/*`), and the compiled React/TypeScript Admin SPA from `/wwwroot`.
* **Data Access Pattern:** **No Repository Wrapper.** Minimal API endpoints inject `ConfigDbContext` directly, relying on EF Core's built-in Unit of Work and change tracking.
* **Entity Naming:** `ConfigEnvironment` (mapped to `environments`) avoids collisions with `System.Environment`; all other entities map cleanly to snake_case tables.
* **Typed Value Storage:** **Native PostgreSQL `jsonb`.** `DefaultValue`, `Value`, `PreviousValue`, and `NewValue` are stored as validated raw JSON `string` properties mapped via `.HasColumnType("jsonb")`.
* **Cache Invalidation:** In-memory `SnapshotCache` per replica, kept in sync across multiple instances via a lightweight `BackgroundService` (`SnapshotInvalidationListener`) using PostgreSQL `LISTEN/NOTIFY`—no Redis required.

---

## 3. System & Container Architecture

```mermaid
flowchart TB
    subgraph Users["Team & Operations"]
        ENG["Engineer / Admin<br/>(Browser)"]
        CICD["CI/CD Pipeline"]
    end

    subgraph Consumers["Consuming Services"]
        APP1["Service A<br/>(SDK + In-Memory Map)"]
        APP2["Service B<br/>(SDK + In-Memory Map)"]
    end

    subgraph Host["Single Deployable Host (.NET Minimal API)"]
        UI["Admin SPA<br/>(React/TS Static Files in wwwroot)"]

        subgraph ControlPlane["Control Plane (/api/admin/*)"]
            OIDC["OIDC Auth & Role Policy<br/>(Viewer / Editor / Admin)"]
            ADMIN_EP["Admin & UI Visualization Endpoints<br/>(Matrix, Entries, Overrides, Audit, Keys)"]
            VAL["Type & Guardrail Validator"]
        end

        subgraph DataPlane["Data Plane (/api/sdk/*)"]
            KEY_AUTH["API Key Middleware<br/>(SHA-256 Lookup)"]
            SDK_EP["Snapshot Endpoint<br/>(ETag / 304 Support)"]
            CACHE["In-Memory SnapshotCache<br/>(ConcurrentDictionary)"]
        end

        subgraph Persistence["Data Access & Sync"]
            EF["EF Core ConfigDbContext<br/>(Code-First + Npgsql)"]
            LISTENER["SnapshotInvalidationListener<br/>(IHostedService / LISTEN)"]
        end
    end

    subgraph Data["PostgreSQL"]
        PG[("PostgreSQL DB<br/>(Tables + jsonb + pg_notify)")]
    end

    ENG -->|"HTTPS"| UI
    UI -->|"JSON + OIDC Cookie/JWT"| OIDC
    OIDC --> ADMIN_EP
    ADMIN_EP --> VAL
    VAL -->|"Transactional Write + Audit"| EF

    APP1 -->|"GET /api/sdk/snapshot<br/>X-Api-Key + If-None-Match"| KEY_AUTH
    APP2 -->|"GET /api/sdk/snapshot<br/>X-Api-Key + If-None-Match"| KEY_AUTH
    KEY_AUTH --> SDK_EP
    SDK_EP -->|"Hit: O(1) Memory Read"| CACHE
    SDK_EP -.->|"Miss: AsNoTracking() Load"| EF

    EF -->|"SQL / Migrations"| PG
    PG -->|"NOTIFY env_changed"| LISTENER
    LISTENER -->|"Evict Environment Entry"| CACHE

    CICD -->|"EF Migration Bundle<br/>(Pre-Deploy Step)"| PG
```

---

## 4. UI Visualization & Control Plane Support

The Admin UI is a thin **React + TypeScript SPA** compiled into `/wwwroot` and backed by purpose-built visualization endpoints so the browser never has to stitch together N+1 queries.

### 4.1 UI Views & Visualization Capabilities

```mermaid
flowchart LR
    subgraph SPA["Admin SPA (/wwwroot)"]
        M["Environment Matrix View<br/>(Keys × Environments Grid)"]
        D["Override Edit & Diff Drawer<br/>(Type-Aware Controls + Reason)"]
        A["Audit Timeline & Rollback<br/>(Before/After JSON Diff)"]
        K["API Key Manager<br/>(Scoped Keys + Revocation)"]
    end

    subgraph API["Control Plane Endpoints (/api/admin/*)"]
        EP_M["GET /api/admin/matrix"]
        EP_E["POST /api/admin/entries"]
        EP_O["PUT / DELETE .../overrides/{key}"]
        EP_R["POST .../overrides/{key}/rollback"]
        EP_A["GET /api/admin/audit"]
        EP_K["GET / POST / DELETE /api/admin/api-keys"]
    end

    M --> EP_M
    M --> EP_E
    D --> EP_O
    A --> EP_A
    A --> EP_R
    K --> EP_K
```

1. **Environment Matrix View (Primary Dashboard)**
   * Displays all active `ConfigEntry` keys as rows and `ConfigEnvironment` columns (`dev`, `staging`, `prod`).
   * Visually differentiates **inherited defaults** (muted badge) from **explicit environment overrides** (highlighted cell with override indicator).
   * Supports client/server filtering by `Kind` (`Flag` vs. `Config`), `ValueType`, search query, and a toggle to include archived keys.
2. **Override Editor & Diff Drawer**
   * Clicking any matrix cell opens a slide-over drawer with a **type-aware input** (toggle switch for `boolean`, numeric input for `number`, text input for `string`, validated JSON editor for `json`).
   * Shows a live **before/after diff** and enforces a mandatory `Reason` field when editing a protected environment (`IsProtected == true`).
   * Surfaces optimistic concurrency conflicts (`409 Conflict`) cleanly with a one-click reload of the latest value.
3. **Audit Timeline & One-Click Rollback**
   * Cursor-paginated chronological feed filterable by `environment`, `entryKey`, and `actor`.
   * Renders side-by-side `PreviousValue` vs. `NewValue` diffs and includes a **"Rollback to this value"** action that pre-fills the edit drawer with `PreviousValue` and a default reason (e.g., `"Rollback to audit #418"`).
4. **API Key Management View**
   * Lists scoped keys per environment (`Label`, `KeyPrefix`, `CreatedAt`, `LastUsedAt`, `RevokedAt`).
   * Displays the raw secret key **once** in a copyable modal upon creation and supports instant revocation.

### 4.2 Matrix Endpoint Payload (`GET /api/admin/matrix`)
Returns a single denormalized payload so the UI renders the entire grid in one round-trip:

```json
{
  "environments": [
    { "id": "e1...", "slug": "dev", "name": "Development", "isProtected": false, "revision": 12 },
    { "id": "e2...", "slug": "prod", "name": "Production", "isProtected": true, "revision": 43 }
  ],
  "entries": [
    {
      "id": "k1...",
      "key": "checkout.apple_pay_enabled",
      "kind": "Flag",
      "valueType": "Boolean",
      "defaultValue": false,
      "description": "Enables Apple Pay button in checkout flow",
      "overrides": {
        "dev": { "value": true, "version": 2, "updatedBy": "alex@company.com", "updatedAt": "2027-01-01T09:15:00Z" },
        "prod": null
      }
    }
  ]
}
```

---

## 5. EF Core Code-First Entity Relationship Diagram

```mermaid
erDiagram
    CONFIG_ENVIRONMENT {
        uuid Id PK "table: environments"
        text Slug UK "e.g. dev, staging, prod"
        text Name
        boolean IsProtected "requires Admin + reason"
        bigint Revision "ETag source, bumped atomically"
        timestamptz CreatedAt
    }

    CONFIG_ENTRY {
        uuid Id PK "table: config_entries"
        text Key UK "immutable, e.g. billing.retry_limit"
        text Kind "enum: Flag | Config"
        text ValueType "enum: Boolean | String | Number | Json"
        jsonb DefaultValue "validated JSON literal"
        text Description
        timestamptz ArchivedAt "nullable soft-delete"
        timestamptz CreatedAt
    }

    CONFIG_OVERRIDE {
        uuid EntryId PK,FK "table: config_overrides"
        uuid EnvironmentId PK,FK
        jsonb Value "validated JSON literal"
        int Version "EF Core ConcurrencyToken"
        timestamptz UpdatedAt
        text UpdatedBy
    }

    AUDIT_LOG {
        bigserial Id PK "table: audit_logs (append-only)"
        timestamptz OccurredAt
        text ActorId
        text ActorEmail
        uuid EnvironmentId FK "nullable for global entry actions"
        text EntryKey "denormalized for immutable history"
        text Action "CREATED | OVERRIDE_SET | OVERRIDE_CLEARED | ARCHIVED"
        jsonb PreviousValue "nullable"
        jsonb NewValue "nullable"
        text Reason "required for protected envs"
    }

    API_KEY {
        uuid Id PK "table: api_keys"
        uuid EnvironmentId FK "table: api_keys"
        text Label
        text KeyPrefix "display only, e.g. cfg_prod_9f2a"
        text KeyHash UK "SHA-256 hex digest"
        timestamptz RevokedAt "nullable"
        timestamptz LastUsedAt "nullable"
        timestamptz CreatedAt
    }

    CONFIG_ENVIRONMENT ||--o{ CONFIG_OVERRIDE : "has overrides"
    CONFIG_ENTRY ||--o{ CONFIG_OVERRIDE : "overridden in"
    CONFIG_ENVIRONMENT ||--o{ API_KEY : "scoped to"
    CONFIG_ENVIRONMENT ||--o{ AUDIT_LOG : "records changes for"
```

---

## 6. Core Runtime Flows

### 6.1 Value Resolution Hierarchy
When building a snapshot or evaluating in a consuming app, values resolve in strict order:
1. **Environment Override** (`config_overrides.value` for `(entry_id, environment_id)`)
2. **Entry Default** (`config_entries.default_value`)
3. **Code Fallback** (hardcoded default passed by the developer in the consuming app if the key is missing/archived or the service was unreachable at cold start)

### 6.2 Atomic Override Write, Audit & Multi-Replica Invalidation

```mermaid
sequenceDiagram
    autonumber
    actor Admin as Engineer (Admin UI)
    participant EP as Control Plane Endpoint
    participant Val as Type & Guardrail Validator
    participant EF as EF Core (ConfigDbContext)
    participant PG as PostgreSQL
    participant Bg as SnapshotInvalidationListener
    participant Cache as SnapshotCache (All Replicas)

    Admin->>EP: PUT /api/admin/environments/{slug}/overrides/{key}<br/>{ value, expectedVersion, reason }
    EP->>EF: Load ConfigEnvironment & ConfigEntry
    EF->>PG: SELECT environment & entry
    PG-->>EF: Records

    EP->>Val: Validate value matches ValueType & protected-env rules
    alt Invalid type or missing reason/role on protected env
        Val-->>EP: ValidationError
        EP-->>Admin: 400 Bad Request / 403 Forbidden
    end

    EP->>EF: BeginTransactionAsync()
    EP->>EF: Upsert ConfigOverride (check Version == expectedVersion)
    EP->>EF: Add AuditLog (PreviousValue, NewValue, Actor, Reason)
    EP->>EF: Increment ConfigEnvironment.Revision (+1)
    EP->>EF: SaveChangesAsync()

    alt DbUpdateConcurrencyException (stale Version)
        EF->>PG: ROLLBACK
        EP-->>Admin: 409 Conflict (Reload latest value)
    else Success
        EP->>EF: ExecuteSqlAsync("SELECT pg_notify('env_changed', envId)")
        EP->>EF: CommitTransactionAsync()
        PG-->>EF: Committed
        EP-->>Admin: 200 OK (Updated override + new version)

        PG-->>Bg: Asynchronous NOTIFY env_changed (envId)
        Bg->>Cache: TryRemove(envId)
    end
```

### 6.3 SDK Snapshot Polling (`ETag` / `304 Not Modified`)

```mermaid
sequenceDiagram
    autonumber
    participant SDK as Consuming App SDK
    participant Auth as API Key Middleware
    participant EP as GET /api/sdk/snapshot
    participant Cache as SnapshotCache
    participant EF as EF Core (AsNoTracking)
    participant PG as PostgreSQL

    SDK->>Auth: GET /api/sdk/snapshot<br/>X-Api-Key: cfg_prod_...<br/>If-None-Match: "42"
    Auth->>Auth: SHA-256 hash key & resolve EnvironmentId (cached)

    alt Key missing or revoked
        Auth-->>SDK: 401 Unauthorized
    end

    Auth->>EP: Forward with EnvironmentId
    EP->>Cache: TryGetValue(EnvironmentId)

    alt Cache Miss (cold start or post-invalidation)
        EP->>EF: Query Revision + active Entries LEFT JOIN Overrides
        EF->>PG: Single read-only SQL query
        PG-->>EF: Resolved key-value map + Revision (e.g. 43)
        EP->>Cache: Store serialized JSON + ETag "43"
    end

    alt Request If-None-Match == Cached ETag
        EP-->>SDK: 304 Not Modified (Empty body, 0 DB hits)
    else Revision changed or first poll
        EP-->>SDK: 200 OK<br/>ETag: "43"<br/>Body: { environment, revision, values: {...} }
        SDK->>SDK: Atomically swap in-memory config map
    end
```

---

## 7. .NET Project & UI Layout

```text
/src
  /FlagService.Api
    Program.cs                          # DI, OIDC, Minimal API routing, static SPA fallback
    /Data
      ConfigDbContext.cs                # DbSets + Fluent API (jsonb, indexes, concurrency)
      /Entities
        ConfigEnvironment.cs
        ConfigEntry.cs
        ConfigOverride.cs
        AuditLog.cs
        ApiKey.cs
      /Migrations                       # EF Core Code-First generated migrations
    /Domain
      ValueTypeValidator.cs             # Strict System.Text.Json type verification
      SnapshotBuilder.cs                # Merges DefaultValue + ConfigOverride -> JSON payload
      Enums.cs                          # ConfigKind, ConfigValueType, AuditAction
    /Cache
      SnapshotCache.cs                  # Thread-safe ConcurrentDictionary + ETag holder
      SnapshotInvalidationListener.cs   # BackgroundService running Npgsql LISTEN env_changed
    /Endpoints
      AdminMatrixEndpoints.cs           # GET /api/admin/matrix (UI grid projection)
      AdminEntriesEndpoints.cs          # /api/admin/entries
      AdminOverridesEndpoints.cs        # /api/admin/environments/{slug}/overrides (+ rollback)
      AdminAuditEndpoints.cs            # /api/admin/audit
      AdminApiKeysEndpoints.cs          # /api/admin/api-keys
      SdkSnapshotEndpoints.cs           # /api/sdk/snapshot
    /Auth
      ApiKeyAuthFilter.cs               # EndpointFilter for data plane
      RolePolicies.cs                   # Viewer / Editor / Admin policies
    /wwwroot                            # Built React Admin SPA bundle
  /web                                  # React + TypeScript Admin UI source
    /src
      /pages
        MatrixPage.tsx                  # Keys × Environments grid + filters
        AuditPage.tsx                   # Filterable timeline + diff viewer
        ApiKeysPage.tsx                 # Scoped key issuance & revocation
      /components
        OverrideDrawer.tsx              # Type-aware editor, diff preview, 409 conflict banner
        JsonDiffView.tsx                # Before/after JSON visualizer
      /api
        client.ts                       # Typed fetch wrapper for /api/admin/*
/tests
  /FlagService.IntegrationTests         # xUnit + WebApplicationFactory + Testcontainers.PostgreSql
```

---

## 8. EF Core Code-First Blueprint

```csharp
public sealed class ConfigDbContext(DbContextOptions<ConfigDbContext> options) : DbContext(options)
{
    public DbSet<ConfigEnvironment> Environments => Set<ConfigEnvironment>();
    public DbSet<ConfigEntry> Entries => Set<ConfigEntry>();
    public DbSet<ConfigOverride> Overrides => Set<ConfigOverride>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<ConfigEnvironment>(e =>
        {
            e.ToTable("environments");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Slug).IsUnique();
            e.Property(x => x.Revision).IsConcurrencyToken();
        });

        b.Entity<ConfigEntry>(e =>
        {
            e.ToTable("config_entries");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Key).IsUnique();
            e.Property(x => x.Kind).HasConversion<string>();
            e.Property(x => x.ValueType).HasConversion<string>();
            e.Property(x => x.DefaultValue).HasColumnType("jsonb");
        });

        b.Entity<ConfigOverride>(e =>
        {
            e.ToTable("config_overrides");
            e.HasKey(x => new { x.EntryId, x.EnvironmentId });
            e.Property(x => x.Value).HasColumnType("jsonb");
            e.Property(x => x.Version).IsConcurrencyToken();
        });

        b.Entity<AuditLog>(e =>
        {
            e.ToTable("audit_logs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Action).HasConversion<string>();
            e.Property(x => x.PreviousValue).HasColumnType("jsonb");
            e.Property(x => x.NewValue).HasColumnType("jsonb");
            e.HasIndex(x => new { x.EntryKey, x.OccurredAt }).IsDescending(false, true);
            e.HasIndex(x => new { x.EnvironmentId, x.OccurredAt }).IsDescending(false, true);
        });

        b.Entity<ApiKey>(e =>
        {
            e.ToTable("api_keys");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.KeyHash).IsUnique();
        });
    }
}
```

### Migration Workflow
```bash
# 1. Create initial migration after modeling entities
dotnet ef migrations add InitialCreate --project src/FlagService.Api

# 2. Apply locally during development
dotnet ef database update --project src/FlagService.Api

# 3. Build self-contained idempotent bundle in CI for staging/prod deploys
dotnet ef migrations bundle --project src/FlagService.Api --output ./efbundle
./efbundle --connection "$POSTGRES_CONNECTION_STRING"
```