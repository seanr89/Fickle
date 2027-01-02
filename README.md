# Fickle

Honest about how often requirements change, balanced out by an immutable ledger proving who changed them.

Fickle is a self-service feature flag and typed configuration service built as a single-host **modular monolith**:

- **Host & APIs (`src/FlagService.Api`):** .NET 10 Minimal API serving the Control Plane (`/api/admin/*`), Data Plane (`/api/sdk/snapshot`), BFF Auth (`/api/auth/*`), health probes (`/health/live`, `/health/ready`), and the compiled Admin SPA from `/wwwroot`.
- **Persistence & Sync:** PostgreSQL 17 (`jsonb` typed values + EF Core 10 Code-First migrations + database-enforced append-only `audit_logs` trigger). In-memory `SnapshotCache` and `ApiKeyCache` stay synchronized across replicas via PostgreSQL `LISTEN/NOTIFY` (`env_changed` and `api_key_revoked`) — no Redis required.
- **Admin UI (`src/web`):** React 19 + TypeScript + Vite + Tailwind CSS SPA providing the Keys × Environments matrix, type-aware override editor with live diff and `409 Conflict` recovery, audit timeline with one-click rollback, and API key management.
- **Client SDKs:** `FlagService.Sdk` (.NET) and `@fickle/sdk` (zero-dependency TypeScript/Node) poll `GET /api/sdk/snapshot` with `If-None-Match` (`ETag`), swap immutable snapshots atomically in memory, fail open by default, and retain last-known-good values across outages.

---

## Local Quickstart

### Option 1: Using `make` (recommended)

Prerequisite: **Docker** (plus **.NET 10 SDK** and **Node.js 24+** for local source dev targets).

Run `make` (or `make help`) to list all available commands:

```bash
# Full-stack Docker startup (PostgreSQL + API + compiled Admin SPA at http://localhost:8080)
make up

# Stop / tail logs / restart
make down
make logs
make restart

# Local source dev: start DB, apply migrations, and run API (:5000) + Admin SPA (:5173)
make dev

# Or run each piece separately
make db-up
make db-migrate
make api
make web
make db-down
```

Other common targets include `make build`, `make test`, `make test-unit`, `make multi-replica-up`, and `make multi-replica-down`.

### Option 2: One-Command Docker Quickstart

Prerequisite: **Docker**.

```bash
docker compose up -d --build
```

Open **http://localhost:8080**. The container builds the Admin SPA and .NET 10 API together, automatically applies EF Core migrations (`Database:MigrateOnStartup`), seeds default environments (`dev`, `staging`, and protected `prod` via `Database:SeedOnStartup`), and runs in instant local **Open Access** mode (`Auth:DisableAuth`) as `Admin` with no OIDC setup required.

### Option 3: Run Locally from Source

Prerequisites: **.NET 10 SDK**, **Node.js 24+**, and **Docker** (for local PostgreSQL).

```bash
# 1. Start PostgreSQL 17
docker compose up -d postgres

# 2. Restore local dotnet-ef tool and apply database migrations (optional in Development when Database:MigrateOnStartup=true)
dotnet tool restore
dotnet tool run dotnet-ef -- database update --project src/FlagService.Api

# 3. Run the API (serves /api/* and /health/* on http://localhost:5000)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/FlagService.Api

# 4. In a second terminal, run the Admin SPA dev server (http://localhost:5173)
cd src/web
npm ci
npm run dev
```

The Vite dev server proxies `/api` and `/health` requests to `http://localhost:5000`. In production builds (`Dockerfile` or `npm run build` in `src/web`), static assets are emitted directly to `src/FlagService.Api/wwwroot` and served by `FlagService.Api`.

---

## Startup & Auth Configuration

| Setting | Production (`appsettings.json`) | Development (`appsettings.Development.json`) / `docker-compose.yml` | Purpose |
| --- | --- | --- | --- |
| `Auth:DisableAuth` | `false` | `true` | Enables local Open Access mode: bypasses OIDC/cookie auth and CSRF validation, running unauthenticated requests as `Auth:DefaultLocalEmail` / `Auth:DefaultLocalRole` (defaults: `local@fickle.local`, `Admin`). |
| `Database:MigrateOnStartup` | `false` | `true` | Runs `dbContext.Database.MigrateAsync()` automatically on startup. Keep `false` in production and run `/app/efbundle` pre-deploy. |
| `Database:SeedOnStartup` | `false` | `true` | Idempotently seeds `dev`, `staging`, and protected `prod` environments on startup when `SeedDefaultEnvironments` is `true`. |

### Development Persona Login

Control Plane authentication uses same-origin BFF cookies (`HttpOnly`, `SameSite=Strict`, `Secure` outside `Development`) with `X-CSRF-Token` validation on state-changing requests.

When running with `ASPNETCORE_ENVIRONMENT=Development`, `Auth:DisableAuth=false`, and `Auth:UseDevPersona=true`, the Admin UI provides a local persona switcher backed by `POST /api/auth/dev-login` so you can exercise all three RBAC roles without an external OIDC provider:

- **`Viewer`:** Read-only access to the environment matrix and audit log.
- **`Editor`:** Create/update entries and edit overrides in unprotected environments (`dev`, `staging`).
- **`Admin`:** Modify protected environments (`prod`, with mandatory `Reason`), manage environments, and issue/revoke API keys.

Outside `Development`, `Auth:UseDevPersona` is `false` and `dev-login` is disabled; configure OpenID Connect under `Auth:Oidc` for production deployments.

---

## Client SDK Usage

Both SDKs poll `GET /api/sdk/snapshot` using `X-Api-Key` and `If-None-Match` (`ETag`), apply `±10%` polling jitter, evaluate locally without network calls, fail open on startup timeouts by default, and keep the last-known-good snapshot if Fickle becomes unreachable.

### .NET (`FlagService.Sdk`)

```csharp
using FlagService.Sdk;

// Program.cs
builder.Services.AddFlagService(options =>
{
    options.BaseUrl = "https://fickle.internal";
    options.ApiKey = builder.Configuration["Fickle:ApiKey"]!;
    options.PollInterval = TimeSpan.FromSeconds(45);
    options.StartupTimeout = TimeSpan.FromSeconds(2.5);
    options.FailOpenOnStartup = true;
});

// Consuming service
public sealed class CheckoutService(IFlagClient flags)
{
    public bool IsApplePayEnabled() =>
        flags.GetBool("checkout.apple_pay_enabled", defaultValue: false);

    public int RetryLimit() =>
        flags.GetInt("billing.retry_limit", defaultValue: 3);
}

// Unit test double (no HTTP required)
IFlagClient testFlags = LocalFlagClient.FromJsonFile("test-flags.json");
```

### TypeScript / Node (`@fickle/sdk`)

```ts
import { FlagClient } from "@fickle/sdk";

const flags = new FlagClient({
  baseUrl: "https://fickle.internal",
  apiKey: process.env.FICKLE_API_KEY!,
  pollIntervalMs: 45_000,
  startupTimeoutMs: 2_500,
  failOpen: true,
});

await flags.init();

const applePay = flags.getBool("checkout.apple_pay_enabled", false);
const retryLimit = flags.getNumber("billing.retry_limit", 3);
const banner = flags.getString("ui.banner_text", "");
const weights = flags.getJson<{ a: number; b: number }>("search.weights", { a: 1, b: 1 });

// Shutdown cleanly
flags.close();

// Unit test double (no HTTP required)
const staticFlags = FlagClient.fromStatic({ "checkout.apple_pay_enabled": true });
```

For runnable `.NET 10` example applications (a Minimal Web API and a console query/smoke-test tool), see [examples/README.md](examples/README.md).

---

## Testing

```bash
# .NET unit & integration tests (integration tests use Testcontainers.PostgreSql and require Docker)
dotnet restore
dotnet build --warnaserror --no-restore
dotnet test --no-build

# Run unit tests only (no Docker required)
dotnet test tests/FlagService.UnitTests --no-build

# TypeScript SDK tests, typecheck & build
cd src/sdk-ts && npm ci && npm run typecheck && npm test && npm run build

# Admin SPA tests, typecheck & build
cd src/web && npm ci && npx tsc -b --noEmit && npm test && npm run build
```

### Multi-Replica `LISTEN/NOTIFY` Test Profile

`docker-compose.yml` includes an optional `multi-replica` profile that runs two API containers (`fickle-a` on `http://localhost:5001` and `fickle-b` on `http://localhost:5002`) backed by the same PostgreSQL instance. You can run `make multi-replica-up` / `make multi-replica-down`, or execute the steps manually:

```bash
# Ensure database schema is up to date first
docker compose up -d postgres
dotnet tool restore
dotnet tool run dotnet-ef -- database update --project src/FlagService.Api

# Build and start both replicas
docker compose --profile multi-replica up --build -d

# Check readiness (verifies DB connectivity + active LISTEN connection)
curl -sf http://localhost:5001/health/ready
curl -sf http://localhost:5002/health/ready

# Tear down multi-replica stack
docker compose --profile multi-replica down
```

Mutating an override or revoking an API key on `:5001` emits `pg_notify`, invalidating the in-memory cache on `:5002` immediately.

---

## Production Pre-Deploy Migration Runbook

The container image runs as non-root (`$APP_UID`), listens on port `8080`, and packages both the published app and the framework-dependent EF Core migration executable at `/app/efbundle` alongside `appsettings.json`.

**Always apply migrations before rolling out new application replicas:**

```bash
# Option A: Execute the CI-built efbundle directly
./efbundle --connection "$POSTGRES_CONNECTION_STRING"

# Option B: Run the bundle packaged inside the release container image
docker run --rm \
  --entrypoint /app/efbundle \
  ghcr.io/<org>/fickle:<tag> \
  --connection "$POSTGRES_CONNECTION_STRING"
```

Deployment checklist:
1. Keep migrations **additive and backward-compatible** so currently running replicas continue serving cleanly during rollout.
2. Run `./efbundle` as a pre-deploy CI/CD step (or Kubernetes `Job` / init step) and verify exit code `0`.
3. Roll out new replicas and wait for `/health/ready` (`200 OK`, verifying both database connectivity and active PostgreSQL `LISTEN` socket).
4. Use `/health/live` for container liveness probes (zero DB calls).

---

## Non-Secret Config Policy & Naming Conventions

- **No Secrets:** Fickle is strictly for **non-secret operational configuration**. All values are readable by `Viewer` users in the Admin UI and by any service holding that environment's SDK API key. Store passwords, private keys, and third-party API tokens in a dedicated secret manager (e.g., AWS Secrets Manager, Azure Key Vault, HashiCorp Vault).
- **Entry Keys (`ConfigEntry.Key`):** Immutable, lowercase, URL-safe — must match `^[a-z0-9][a-z0-9._-]{2,99}$` (e.g., `checkout.apple_pay_enabled`, `billing.retry_limit`).
- **Environment Slugs (`ConfigEnvironment.Slug`):** Immutable, lowercase — must match `^[a-z0-9][a-z0-9-]{1,31}$` (e.g., `dev`, `staging`, `prod`).
- **Value Size Limit:** Each `jsonb` value payload is validated strictly against its `ValueType` (`Boolean`, `String`, `Number`, `Json`) and capped at **64 KB** UTF-8.
- **API Keys:** Format `cfg_<slug>_<token>`; only the prefix and SHA-256 hash are persisted. Multiple active keys per environment are supported for zero-downtime rotation, and revoking a key immediately propagates via `pg_notify('api_key_revoked', keyHash)`.
