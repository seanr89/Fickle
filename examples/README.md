# Fickle Example Applications

Runnable `.NET 10` examples demonstrating how to integrate with Fickle's feature flags and typed configuration service via `FlagService.Sdk`.

| Project | Purpose |
| --- | --- |
| `FlagService.Examples.WebApi` | Minimal .NET 10 Web API registering `AddFlagService` / `IFlagClient` (with an optional `LocalFlagClient` mode for offline testing) and exposing endpoints for every typed accessor (`GetBool`, `GetString`, `GetInt`, `GetDouble`, `GetJson<T>`). |
| `FlagService.Examples.Console` | Standard .NET 10 CLI tool for smoke-testing SDK access: evaluate individual keys by type (`get`), inspect `GET /api/sdk/snapshot` and `ETag`/`304` handling (`snapshot`), or poll continuously (`watch`). |

Both projects are included in `Fickle.sln` under the `examples` solution folder so `dotnet build --warnaserror` and CI automatically validate them against `FlagService.Sdk` (inheriting `net10.0`, `Nullable=enable`, `ImplicitUsings=enable`, and `TreatWarningsAsErrors=true` from the repository `Directory.Build.props`).

---

## Prerequisites

- **.NET 10 SDK**
- A running Fickle instance (optional if you use local file mode):
  - **Docker Compose (recommended):** `make up` or `docker compose up -d --build` (Admin UI & API at `http://localhost:8080`)
  - **From source:** `make api` or `ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/FlagService.Api` (API at `http://localhost:5000`; Vite Admin UI via `make web` at `http://localhost:5173`)

---

## Setup: Issue an Environment API Key & Seed Sample Flags

1. Open the Admin UI (`http://localhost:8080` for Docker Compose, or `http://localhost:5173` for local Vite dev).
2. Navigate to **API Keys** (`/api-keys`).
   - If Open Access mode is disabled, sign in as an `Admin` persona first.
3. Issue a new API key for an environment (for example `dev`). Copy the generated key (`cfg_dev_<token>`) immediately—Fickle stores only its prefix and SHA-256 hash.
4. Export the key in your shell (do **not** commit API keys or secrets into source or `appsettings*.json`):

   ```bash
   export FICKLE_BASE_URL="http://localhost:8080"   # or http://localhost:5000 for local source API
   export FICKLE_API_KEY="cfg_dev_<your-token>"
   ```

5. *(Optional)* In the **Matrix** (`/`) view, create the sample configuration entries used by the Web API endpoints:

   | Key | ValueType | Suggested Value |
   | --- | --- | --- |
   | `checkout.apple_pay_enabled` | `Boolean` | `true` |
   | `ui.banner_text` | `String` | `"Free shipping on orders over $50"` |
   | `billing.retry_limit` | `Number` | `5` |
   | `pricing.tax_rate` | `Number` | `0.0825` |
   | `search.ranking_weights` | `Json` | `{"titleBoost":2.5,"recencyBoost":1.2,"maxResults":25}` |

   > If any key is missing, the examples cleanly return their typed default values—making it easy to observe fallback behavior as well as live updates.

---

## 1. Web API Example (`FlagService.Examples.WebApi`)

### Configuration

All options bind from the `Fickle` configuration section (or environment variables with `Fickle__` prefix, `FICKLE_BASE_URL`, `FICKLE_API_KEY`, or `dotnet user-secrets`). No API keys are committed in `appsettings.json`.

| Config Key | Env Variable | Default | Description |
| --- | --- | --- | --- |
| `Fickle:UseLocalFlags` | `Fickle__UseLocalFlags` | `false` | When `true`, swaps `FlagClient` for `LocalFlagClient.FromJsonFile(...)`. |
| `Fickle:LocalFlagsFile` | `Fickle__LocalFlagsFile` | `local-flags.sample.json` | JSON file path used when `UseLocalFlags` is `true` (flat object or snapshot envelope). |
| `Fickle:BaseUrl` | `FICKLE_BASE_URL` or `Fickle__BaseUrl` | `http://localhost:8080` | Base URL of the running Fickle API. |
| `Fickle:ApiKey` | `FICKLE_API_KEY` or `Fickle__ApiKey` | `""` | Environment API key (`cfg_<slug>_<token>`). Required when `UseLocalFlags` is `false`. |
| `Fickle:PollInterval` | `Fickle__PollInterval` | `00:00:15` | Background `ETag` poll interval (`TimeSpan`). |
| `Fickle:StartupTimeout` | `Fickle__StartupTimeout` | `00:00:02.5` | Initial snapshot fetch timeout (`TimeSpan`). |
| `Fickle:FailOpenOnStartup` | `Fickle__FailOpenOnStartup` | `true` | Continue with an empty snapshot if startup fetch fails/times out. |

### Run Against a Live Fickle Server

```bash
dotnet run --project examples/FlagService.Examples.WebApi
```

By default, `Properties/launchSettings.json` binds to `http://localhost:5200` (so it does not collide with `FlagService.Api` on `:5000`, Vite on `:5173`, or Docker Fickle on `:8080`).

### Run Without a Server (`LocalFlagClient` Mode)

Swap in `LocalFlagClient` backed by `local-flags.sample.json`—useful for local development or integration tests without running Fickle:

```bash
Fickle__UseLocalFlags=true dotnet run --project examples/FlagService.Examples.WebApi
```

### Sample Requests & Outputs

```bash
# Summary of mode, endpoints, and current flag values
curl -s http://localhost:5200/ | jq

# GetBool — toggles payment methods
curl -s http://localhost:5200/features/checkout | jq
# { "applePayEnabled": true, "paymentMethods": ["card", "apple_pay"] }

# GetString
curl -s http://localhost:5200/features/banner | jq
# { "key": "ui.banner_text", "value": "Welcome to Fickle Examples (Local Mode)" }

# GetInt + GetDouble
curl -s "http://localhost:5200/features/pricing?subtotal=100" | jq
# { "retryLimit": 3, "taxRate": 0.0825, "subtotal": 100, "estimatedTax": 8.25, "estimatedTotal": 108.25 }

# GetJson<RankingWeights>
curl -s http://localhost:5200/features/search-weights | jq
# { "key": "search.ranking_weights", "weights": { "titleBoost": 2.5, "recencyBoost": 1.2, "maxResults": 25 } }

# Ad-hoc typed lookup (supports bool, string, int, double, json + optional default)
curl -s "http://localhost:5200/flags/checkout.apple_pay_enabled?type=bool&default=false" | jq
# { "key": "checkout.apple_pay_enabled", "type": "bool", "value": true }
```

---

## 2. Console Query & Smoke-Test Tool (`FlagService.Examples.Console`)

Use the console tool to verify API key access, inspect raw snapshot responses and `ETag` / `304 Not Modified` caching, evaluate individual keys by type, test fail-open startup behavior, or watch a key update live.

### Inspect Full Snapshot (`GET /api/sdk/snapshot`)

```bash
dotnet run --project examples/FlagService.Examples.Console -- snapshot
```

Sample output:

```text
status:      200 OK
etag:        "1"
environment: dev
revision:    1
entries:     5
values:
{
  "billing.retry_limit": 5,
  "checkout.apple_pay_enabled": true,
  "pricing.tax_rate": 0.0825,
  "search.ranking_weights": {
    "maxResults": 25,
    "recencyBoost": 1.2,
    "titleBoost": 2.5
  },
  "ui.banner_text": "Free shipping on orders over $50"
}
```

Test conditional `If-None-Match` (`304 Not Modified`):

```bash
dotnet run --project examples/FlagService.Examples.Console -- snapshot --etag '"1"'
# status: 304 Not Modified
# etag:   "1"
```

### Query Individual Keys by Type (`get`)

```bash
# Boolean
dotnet run --project examples/FlagService.Examples.Console -- \
  get --key checkout.apple_pay_enabled --type bool --default false

# String
dotnet run --project examples/FlagService.Examples.Console -- \
  get --key ui.banner_text --type string --default "fallback"

# Integer
dotnet run --project examples/FlagService.Examples.Console -- \
  get --key billing.retry_limit --type int --default 3

# Double
dotnet run --project examples/FlagService.Examples.Console -- \
  get --key pricing.tax_rate --type double --default 0.08

# JSON
dotnet run --project examples/FlagService.Examples.Console -- \
  get --key search.ranking_weights --type json --default '{"titleBoost":1}'
```

Sample output:

```text
source: http://localhost:8080
key:    checkout.apple_pay_enabled
type:   bool
value:  true
```

You can also pass `--base-url` and `--api-key` explicitly instead of environment variables, use `--local-file` to read from a JSON file without a running server, or add `-v` / `--verbose` to log SDK debug messages to stderr:

```bash
# Local file evaluation (no Fickle server or API key required)
dotnet run --project examples/FlagService.Examples.Console -- \
  get --local-file examples/FlagService.Examples.WebApi/local-flags.sample.json \
  --key billing.retry_limit --type int

# Verify fail-open fallback when Fickle is unreachable
dotnet run --project examples/FlagService.Examples.Console -- \
  get --base-url http://127.0.0.1:1 --api-key cfg_dev_dummy \
  --startup-timeout 0.5 --fail-open --key checkout.apple_pay_enabled --type bool --default true --verbose
```

### Watch a Key Update Live (`watch`)

```bash
dotnet run --project examples/FlagService.Examples.Console -- \
  watch --key checkout.apple_pay_enabled --type bool --poll-interval 5 --verbose
```

Pass `--count <n>` to exit cleanly after `<n>` readings (useful in automated smoke checks).

### Exit Codes

| Code | Meaning |
| --- | --- |
| `0` | Success (or `--help`) |
| `1` | Runtime failure (HTTP error, `401`/`403`, startup timeout when fail-open is `false`, invalid JSON, missing local file) |
| `2` | Invalid CLI arguments or missing configuration (for example missing `FICKLE_API_KEY` / `--api-key`, invalid `--base-url`, unknown option) |
