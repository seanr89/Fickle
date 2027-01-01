# Supplementary Design Steps (Pre-Implementation Checklist)

Before writing code, completing these six focused design steps will prevent the most common operational, security, and DX pitfalls in self-hosted configuration services.

---

## 1. Lock Down the REST API Contract & Error Model
Define exact request/response DTOs and standardize all error responses using **RFC 7807 `ProblemDetails`** (built into ASP.NET Core).

* **Control Plane Endpoints to Spec:**
  * `GET /api/admin/matrix` — Single endpoint returning all active entries joined with all environment overrides (powers the main UI grid without N+1 calls).
  * `POST /api/admin/entries` — Create a new key + default value + initial `CREATED` audit log.
  * `PUT /api/admin/environments/{slug}/overrides/{key}` — Set override (requires `expectedVersion` and `reason` for protected envs).
  * `DELETE /api/admin/environments/{slug}/overrides/{key}` — Clear override (reverts to `DefaultValue`, logs `OVERRIDE_CLEARED`).
  * `POST /api/admin/environments/{slug}/overrides/{key}/rollback` — Accepts `auditLogId` and applies its `PreviousValue` as a new forward write.
  * `GET /api/admin/audit?env={slug}&key={key}&cursor={id}` — Cursor-paginated audit feed.
  * `POST /api/admin/api-keys` / `DELETE /api/admin/api-keys/{id}` — Issue (returning plaintext once) and revoke keys.
* **Key Naming Convention:** Enforce a strict regex on `ConfigEntry.Key` (e.g., `^[a-z0-9][a-z0-9._-]{2,99}$`) so keys remain URL-safe and consistent across teams.

---

## 2. Design the Consuming Client SDK (`.NET` & `TypeScript`)
A feature flag service is only as good as its client library. Design a tiny, zero-dependency (or minimal-dependency) wrapper for your consuming apps:

* **Startup Behavior:** Fetch the initial snapshot on app startup with a short timeout (e.g., 2–3 seconds). Decide whether a failed cold start should **fail-open** (log a warning and use hardcoded fallbacks) or **fail-closed** (block startup). Fail-open is strongly recommended for resilience.
* **Background Polling:** Poll `GET /api/sdk/snapshot` every 30–60 seconds with jitter (±10%) to avoid thundering herds across replicas.
* **Typed Getters:** Expose clean, safe methods:
  * `bool GetBool(string key, bool defaultValue = false)`
  * `string GetString(string key, string defaultValue = "")`
  * `int GetInt(string key, int defaultValue = 0)`
  * `T GetJson<T>(string key, T defaultValue)`
* **Local Dev & Testing Override:** Allow developers to pass an in-memory dictionary or local JSON file to the SDK in unit tests so tests never depend on a running FlagService instance.

---

## 3. Security Hardening & API Key Lifecycle
* **Zero-Downtime Key Rotation:** Ensure an environment can hold **multiple active API keys** simultaneously so teams can create a new key, roll it out to services, and revoke the old key without downtime.
* **API Key Caching & Revocation:** Cache `key_hash -> environment_id` in memory for fast Data Plane auth, and emit a `pg_notify('api_key_revoked', keyHash)` event on revocation so all replicas drop revoked keys immediately.
* **Non-Blocking `LastUsedAt` Tracking:** Do **not** execute an `UPDATE api_keys SET last_used_at = NOW()` on every SDK poll—that turns a read-only path into a write bottleneck. Instead, record timestamps in an in-memory `ConcurrentDictionary` and flush them to Postgres once every 5 minutes via a background timer.
* **CSRF & OIDC Setup:** Since the Admin SPA is served from the same origin as the API, use **BFF (Backend-for-Frontend) cookie auth** with `SameSite=Strict`, `HttpOnly`, and `Secure` flags rather than storing JWTs in `localStorage`.

---

## 4. Resilience & Observability Design
* **PostgreSQL `LISTEN` Reconnection:** The `SnapshotInvalidationListener` `BackgroundService` must wrap its `NpgsqlConnection` in a resilient reconnect loop with exponential backoff. Whenever it reconnects after a DB blip, it should **clear the entire `SnapshotCache`** so no missed `NOTIFY` events leave stale values behind.
* **Health Checks:** Expose two distinct endpoints:
  * `GET /health/live` — Always `200 OK` if the process is running (no DB check).
  * `GET /health/ready` — Verifies PostgreSQL connectivity and that the `LISTEN` connection is active.
* **Structured Logging & Metrics:** Emit OpenTelemetry metrics for `sdk_snapshot_requests_total` (labeled by `status=200|304|401` and `env`), `snapshot_cache_hits_total`, and `admin_mutations_total`.

---

## 5. Admin UI UX & Guardrail Flows
Keep the React SPA intentionally minimal—three core screens cover 95% of daily workflows:
1. **Environment Matrix (Home):** Searchable table with keys as rows and environments (`dev`, `staging`, `prod`) as columns. Visually distinguish **inherited defaults** (muted text/badge) from **explicit overrides** (bold/highlighted).
2. **Edit Drawer with Diff Preview:** Clicking a cell opens a side drawer showing the current value, type-specific editor (toggle switch for `boolean`, JSON editor with syntax validation for `json`), a **before/after diff**, and a required `Reason` input whenever `IsProtected == true`.
3. **Audit Timeline & One-Click Rollback:** Filterable chronological log with a **"Rollback to this value"** button that pre-fills the edit drawer with `PreviousValue` and a default reason (`"Rollback to audit #418"`).

---

## 6. Verification & Integration Test Plan
Use **xUnit + `WebApplicationFactory` + `Testcontainers.PostgreSql`** to test against a real PostgreSQL container (never mock `DbContext` or use the EF InMemory provider, as it cannot test `jsonb`, transactions, or `pg_notify`):

1. **Audit Atomicity Test:** Verify that a failed transaction leaves neither an updated override nor an orphaned audit row.
2. **Optimistic Concurrency Test:** Fire two concurrent `PUT` requests with `expectedVersion = 1`; assert one returns `200 OK` and the other `409 Conflict`.
3. **Type Validation Test:** Verify `"true"` (string) is rejected for a `boolean` entry and malformed JSON is rejected for a `json` entry.
4. **Zero-DB `304` Path Test:** Poll `/api/sdk/snapshot`, capture `ETag`, poll again with `If-None-Match`, and assert `304 Not Modified`.
5. **Protected Env Guardrail Test:** Attempt to edit `prod` as an `Editor` (expect `403`) and as an `Admin` with an empty `reason` (expect `400`).
6. **Multi-Replica Invalidation Test:** Spin up two `WebApplicationFactory` instances pointing at the same Testcontainers Postgres instance; mutate an override on Instance A and verify Instance B serves the updated snapshot.