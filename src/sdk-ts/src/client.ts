export interface Logger {
  debug?(message: string, ...args: unknown[]): void;
  warn?(message: string, ...args: unknown[]): void;
  error?(message: string, ...args: unknown[]): void;
}

export type FetchLike = (
  input: string | URL | Request,
  init?: RequestInit
) => Promise<Response>;

export interface FlagClientOptions {
  baseUrl: string;
  apiKey: string;
  pollIntervalMs?: number;
  startupTimeoutMs?: number;
  failOpen?: boolean;
  fetch?: FetchLike;
  logger?: Logger;
}

export interface SnapshotPayload {
  environment: string;
  revision: number;
  values: Record<string, unknown>;
}

const DEFAULT_POLL_INTERVAL_MS = 45_000;
const DEFAULT_STARTUP_TIMEOUT_MS = 2_500;
const DEFAULT_POLL_TIMEOUT_MS = 10_000;
const JITTER_FRACTION = 0.1;

const defaultLogger: Logger = {
  debug: () => {
    // Silent by default to avoid noisy request-path logs.
  },
  warn: (message: string, ...args: unknown[]) => {
    console.warn(`[fickle-sdk] ${message}`, ...args);
  },
  error: (message: string, ...args: unknown[]) => {
    console.error(`[fickle-sdk] ${message}`, ...args);
  }
};

function normalizeBaseUrl(baseUrl: string): string {
  return baseUrl.replace(/\/+$/, "");
}

function isPlainRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function combineSignals(
  timeoutSignal: AbortSignal,
  closeSignal: AbortSignal
): AbortSignal {
  if (typeof AbortSignal.any === "function") {
    return AbortSignal.any([timeoutSignal, closeSignal]);
  }
  return timeoutSignal;
}

export class FlagClient {
  private readonly snapshotUrl: string;
  private readonly apiKey: string;
  private readonly pollIntervalMs: number;
  private readonly startupTimeoutMs: number;
  private readonly pollTimeoutMs: number;
  private readonly failOpen: boolean;
  private readonly fetchFn: FetchLike;
  private readonly logger: Logger;
  private readonly isStatic: boolean;
  private readonly closeController = new AbortController();

  private values: Map<string, unknown>;
  private etag: string | null = null;
  private timer: ReturnType<typeof setTimeout> | null = null;
  private initialized = false;
  private closed = false;

  constructor(options: FlagClientOptions) {
    if (!options.baseUrl || !options.baseUrl.trim()) {
      throw new Error("FlagClient requires a non-empty baseUrl.");
    }
    if (!options.apiKey || !options.apiKey.trim()) {
      throw new Error("FlagClient requires a non-empty apiKey.");
    }

    const pollIntervalMs = options.pollIntervalMs ?? DEFAULT_POLL_INTERVAL_MS;
    const startupTimeoutMs =
      options.startupTimeoutMs ?? DEFAULT_STARTUP_TIMEOUT_MS;

    if (!Number.isFinite(pollIntervalMs) || pollIntervalMs <= 0) {
      throw new Error("pollIntervalMs must be a positive finite number.");
    }
    if (!Number.isFinite(startupTimeoutMs) || startupTimeoutMs <= 0) {
      throw new Error("startupTimeoutMs must be a positive finite number.");
    }

    const fetchFn = options.fetch ?? globalThis.fetch;
    if (typeof fetchFn !== "function") {
      throw new Error(
        "No fetch implementation available. Pass options.fetch or use Node 20+."
      );
    }

    this.snapshotUrl = `${normalizeBaseUrl(options.baseUrl.trim())}/api/sdk/snapshot`;
    this.apiKey = options.apiKey;
    this.pollIntervalMs = pollIntervalMs;
    this.startupTimeoutMs = startupTimeoutMs;
    this.pollTimeoutMs = Math.max(startupTimeoutMs, DEFAULT_POLL_TIMEOUT_MS);
    this.failOpen = options.failOpen ?? true;
    this.fetchFn = fetchFn;
    this.logger = options.logger ?? defaultLogger;
    this.isStatic = false;
    this.values = new Map<string, unknown>();
  }

  /**
   * Creates an in-memory FlagClient backed by a static record for unit tests
   * and local development without HTTP polling.
   */
  static fromStatic(
    record: Record<string, unknown>,
    logger?: Logger
  ): FlagClient {
    const instance = Object.create(FlagClient.prototype) as Record<
      string,
      unknown
    >;
    instance.snapshotUrl = "";
    instance.apiKey = "";
    instance.pollIntervalMs = DEFAULT_POLL_INTERVAL_MS;
    instance.startupTimeoutMs = DEFAULT_STARTUP_TIMEOUT_MS;
    instance.pollTimeoutMs = DEFAULT_POLL_TIMEOUT_MS;
    instance.failOpen = true;
    instance.fetchFn = globalThis.fetch;
    instance.logger = logger ?? defaultLogger;
    instance.isStatic = true;
    instance.closeController = new AbortController();
    instance.values = new Map<string, unknown>(Object.entries(record));
    instance.etag = null;
    instance.timer = null;
    instance.initialized = true;
    instance.closed = true;
    return instance as unknown as FlagClient;
  }

  /**
   * Fetches the initial snapshot and starts jittered background polling.
   * When failOpen is true (default), startup errors log a warning and fall back
   * to an empty snapshot while background polling continues.
   */
  async init(): Promise<void> {
    if (this.isStatic || this.closed || this.initialized) {
      return;
    }

    try {
      await this.fetchSnapshot(this.startupTimeoutMs);
    } catch (error) {
      if (this.closed) {
        return;
      }
      if (!this.failOpen) {
        throw error;
      }
      this.logger.warn?.(
        "Initial snapshot fetch failed; starting with empty snapshot (fail-open).",
        error
      );
    }

    if (this.closed) {
      return;
    }

    this.initialized = true;
    this.scheduleNextPoll();
  }

  /**
   * Cancels any scheduled polling timer and aborts any in-flight request.
   */
  close(): void {
    if (this.closed) {
      return;
    }
    this.closed = true;
    if (this.timer !== null) {
      clearTimeout(this.timer);
      this.timer = null;
    }
    this.closeController.abort();
  }

  getBool(key: string, defaultValue = false): boolean {
    if (!this.values.has(key)) {
      this.logger.debug?.(`Flag "${key}" not found; returning default.`);
      return defaultValue;
    }
    const value = this.values.get(key);
    if (typeof value !== "boolean") {
      this.logger.warn?.(
        `Flag "${key}" expected boolean but received ${describeType(value)}; returning default.`
      );
      return defaultValue;
    }
    return value;
  }

  getString(key: string, defaultValue = ""): string {
    if (!this.values.has(key)) {
      this.logger.debug?.(`Flag "${key}" not found; returning default.`);
      return defaultValue;
    }
    const value = this.values.get(key);
    if (typeof value !== "string") {
      this.logger.warn?.(
        `Flag "${key}" expected string but received ${describeType(value)}; returning default.`
      );
      return defaultValue;
    }
    return value;
  }

  getNumber(key: string, defaultValue = 0): number {
    if (!this.values.has(key)) {
      this.logger.debug?.(`Flag "${key}" not found; returning default.`);
      return defaultValue;
    }
    const value = this.values.get(key);
    if (typeof value !== "number" || !Number.isFinite(value)) {
      this.logger.warn?.(
        `Flag "${key}" expected finite number but received ${describeType(value)}; returning default.`
      );
      return defaultValue;
    }
    return value;
  }

  getJson<T>(key: string, defaultValue: T): T {
    if (!this.values.has(key)) {
      this.logger.debug?.(`Flag "${key}" not found; returning default.`);
      return defaultValue;
    }
    const value = this.values.get(key);
    if (value === null || typeof value !== "object") {
      this.logger.warn?.(
        `Flag "${key}" expected JSON object or array but received ${describeType(value)}; returning default.`
      );
      return defaultValue;
    }
    return value as T;
  }

  private async fetchSnapshot(timeoutMs: number): Promise<void> {
    const headers: Record<string, string> = {
      Accept: "application/json",
      "X-Api-Key": this.apiKey
    };

    if (this.etag !== null) {
      headers["If-None-Match"] = this.etag;
    }

    const signal = combineSignals(
      AbortSignal.timeout(timeoutMs),
      this.closeController.signal
    );

    const response = await this.fetchFn(this.snapshotUrl, {
      method: "GET",
      headers,
      signal
    });

    if (response.status === 304) {
      return;
    }

    if (response.status !== 200) {
      throw new Error(`Snapshot request failed with HTTP ${response.status}.`);
    }

    const payload: unknown = await response.json();
    if (!isPlainRecord(payload) || !isPlainRecord(payload.values)) {
      throw new Error(
        "Snapshot payload is invalid: expected an object with a 'values' map."
      );
    }

    const nextValues = new Map<string, unknown>(Object.entries(payload.values));
    const nextEtag = response.headers.get("etag");

    if (this.closed) {
      return;
    }

    // Atomic reference swap so readers never see a partially updated map.
    this.values = nextValues;
    this.etag = nextEtag;
  }

  private computeNextPollDelayMs(): number {
    const jitterMultiplier = 1 + (Math.random() * 2 - 1) * JITTER_FRACTION;
    return this.pollIntervalMs * jitterMultiplier;
  }

  private scheduleNextPoll(): void {
    if (this.closed) {
      return;
    }
    if (this.timer !== null) {
      clearTimeout(this.timer);
    }

    const delayMs = this.computeNextPollDelayMs();
    this.timer = setTimeout(() => {
      void this.runPollCycle();
    }, delayMs);

    // Allow Node.js processes and test runners to exit cleanly.
    if (typeof this.timer.unref === "function") {
      this.timer.unref();
    }
  }

  private async runPollCycle(): Promise<void> {
    this.timer = null;
    if (this.closed) {
      return;
    }

    try {
      await this.fetchSnapshot(this.pollTimeoutMs);
    } catch (error) {
      if (!this.closed) {
        this.logger.warn?.(
          "Background snapshot poll failed; retaining last-known-good snapshot.",
          error
        );
      }
    } finally {
      if (!this.closed) {
        this.scheduleNextPoll();
      }
    }
  }
}

function describeType(value: unknown): string {
  if (value === null) {
    return "null";
  }
  if (typeof value === "number" && !Number.isFinite(value)) {
    return String(value);
  }
  if (Array.isArray(value)) {
    return "array";
  }
  return typeof value;
}
