import { afterEach, describe, expect, it, vi } from "vitest";
import { FlagClient, type FetchLike, type Logger } from "./index.js";

function createLogger(): Logger & {
  debug: ReturnType<typeof vi.fn>;
  warn: ReturnType<typeof vi.fn>;
  error: ReturnType<typeof vi.fn>;
} {
  return {
    debug: vi.fn(),
    warn: vi.fn(),
    error: vi.fn()
  };
}

function jsonResponse(
  body: unknown,
  status = 200,
  etag?: string
): Response {
  const headers: Record<string, string> = {
    "Content-Type": "application/json; charset=utf-8"
  };
  if (etag !== undefined) {
    headers.ETag = etag;
  }
  return new Response(JSON.stringify(body), { status, headers });
}

function notModifiedResponse(etag?: string): Response {
  const headers: Record<string, string> = {};
  if (etag !== undefined) {
    headers.ETag = etag;
  }
  return new Response(null, { status: 304, headers });
}

function getHeader(init: RequestInit | undefined, name: string): string | null {
  if (!init?.headers) {
    return null;
  }
  return new Headers(init.headers).get(name);
}

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

describe("FlagClient", () => {
  it("loads initial 200 OK snapshot, trims trailing slashes, and serves typed getters", async () => {
    const logger = createLogger();
    const fetchMock = vi.fn<FetchLike>().mockResolvedValueOnce(
      jsonResponse(
        {
          environment: "prod",
          revision: 42,
          values: {
            "checkout.apple_pay": true,
            "ui.banner_text": "Hello",
            "billing.retry_limit": 5,
            "billing.rate": 0.25,
            "checkout.config": { maxItems: 10, currency: "USD" },
            "checkout.tags": ["fast", "beta"]
          }
        },
        200,
        '"42"'
      )
    );

    const client = new FlagClient({
      baseUrl: "https://fickle.example.com///",
      apiKey: "cfg_prod_secret123",
      fetch: fetchMock,
      logger
    });

    await client.init();
    try {
      expect(fetchMock).toHaveBeenCalledTimes(1);
      const [url, init] = fetchMock.mock.calls[0]!;
      expect(url).toBe("https://fickle.example.com/api/sdk/snapshot");
      expect(init?.method).toBe("GET");
      expect(getHeader(init, "X-Api-Key")).toBe("cfg_prod_secret123");
      expect(getHeader(init, "If-None-Match")).toBeNull();
      expect(init?.signal).toBeInstanceOf(AbortSignal);

      expect(client.getBool("checkout.apple_pay")).toBe(true);
      expect(client.getString("ui.banner_text")).toBe("Hello");
      expect(client.getNumber("billing.retry_limit")).toBe(5);
      expect(client.getNumber("billing.rate")).toBe(0.25);
      expect(
        client.getJson("checkout.config", { maxItems: 0, currency: "EUR" })
      ).toEqual({ maxItems: 10, currency: "USD" });
      expect(client.getJson<string[]>("checkout.tags", [])).toEqual([
        "fast",
        "beta"
      ]);
      expect(logger.warn).not.toHaveBeenCalled();
    } finally {
      client.close();
    }
  });

  it("validates constructor options", () => {
    const fetchMock = vi.fn<FetchLike>();
    expect(
      () => new FlagClient({ baseUrl: "   ", apiKey: "k", fetch: fetchMock })
    ).toThrow(/baseUrl/);
    expect(
      () =>
        new FlagClient({
          baseUrl: "https://example.com",
          apiKey: "",
          fetch: fetchMock
        })
    ).toThrow(/apiKey/);
    expect(
      () =>
        new FlagClient({
          baseUrl: "https://example.com",
          apiKey: "k",
          pollIntervalMs: 0,
          fetch: fetchMock
        })
    ).toThrow(/pollIntervalMs/);
    expect(
      () =>
        new FlagClient({
          baseUrl: "https://example.com",
          apiKey: "k",
          startupTimeoutMs: Number.NaN,
          fetch: fetchMock
        })
    ).toThrow(/startupTimeoutMs/);
  });

  it("sends If-None-Match on polls and treats 304 Not Modified as a zero-work no-op", async () => {
    vi.useFakeTimers();
    vi.spyOn(Math, "random").mockReturnValue(0.5); // zero jitter

    const logger = createLogger();
    const firstResponse = jsonResponse(
      {
        environment: "dev",
        revision: 10,
        values: { "flag.a": true, "cfg.name": "alpha" }
      },
      200,
      '"10"'
    );
    const secondResponse = notModifiedResponse('"10"');
    const jsonSpy = vi.spyOn(secondResponse, "json");

    const fetchMock = vi
      .fn<FetchLike>()
      .mockResolvedValueOnce(firstResponse)
      .mockResolvedValueOnce(secondResponse);

    const client = new FlagClient({
      baseUrl: "https://fickle.example.com",
      apiKey: "cfg_dev_key",
      pollIntervalMs: 10_000,
      fetch: fetchMock,
      logger
    });

    await client.init();
    try {
      expect(client.getBool("flag.a")).toBe(true);
      expect(client.getString("cfg.name")).toBe("alpha");

      await vi.advanceTimersByTimeAsync(10_000);

      expect(fetchMock).toHaveBeenCalledTimes(2);
      expect(getHeader(fetchMock.mock.calls[1]![1], "If-None-Match")).toBe(
        '"10"'
      );
      expect(jsonSpy).not.toHaveBeenCalled();
      expect(client.getBool("flag.a")).toBe(true);
      expect(client.getString("cfg.name")).toBe("alpha");
      expect(logger.warn).not.toHaveBeenCalled();
    } finally {
      client.close();
    }
  });

  it("atomically swaps snapshot and updates ETag on 200 OK live update", async () => {
    vi.useFakeTimers();
    vi.spyOn(Math, "random").mockReturnValue(0.5);

    const fetchMock = vi
      .fn<FetchLike>()
      .mockResolvedValueOnce(
        jsonResponse(
          {
            environment: "dev",
            revision: 1,
            values: { "flag.old": true, "cfg.count": 1 }
          },
          200,
          '"1"'
        )
      )
      .mockResolvedValueOnce(
        jsonResponse(
          {
            environment: "dev",
            revision: 2,
            values: { "cfg.count": 99, "flag.new": true }
          },
          200,
          '"2"'
        )
      )
      .mockResolvedValueOnce(notModifiedResponse('"2"'));

    const client = new FlagClient({
      baseUrl: "https://fickle.example.com",
      apiKey: "cfg_dev_key",
      pollIntervalMs: 5_000,
      fetch: fetchMock,
      logger: createLogger()
    });

    await client.init();
    try {
      expect(client.getBool("flag.old")).toBe(true);
      expect(client.getNumber("cfg.count")).toBe(1);

      await vi.advanceTimersByTimeAsync(5_000);
      // Removed key falls back to default, updated and new keys reflect revision 2.
      expect(client.getBool("flag.old", false)).toBe(false);
      expect(client.getNumber("cfg.count")).toBe(99);
      expect(client.getBool("flag.new")).toBe(true);

      await vi.advanceTimersByTimeAsync(5_000);
      expect(getHeader(fetchMock.mock.calls[2]![1], "If-None-Match")).toBe(
        '"2"'
      );
    } finally {
      client.close();
    }
  });

  it("fails open on unreachable server, timeout, and HTTP 500 while continuing background polling", async () => {
    const loggerUnreachable = createLogger();
    const clientUnreachable = new FlagClient({
      baseUrl: "https://fickle.example.com",
      apiKey: "k",
      fetch: vi
        .fn<FetchLike>()
        .mockRejectedValueOnce(new TypeError("fetch failed")),
      logger: loggerUnreachable
    });
    await expect(clientUnreachable.init()).resolves.toBeUndefined();
    expect(clientUnreachable.getBool("missing", true)).toBe(true);
    expect(loggerUnreachable.warn).toHaveBeenCalledTimes(1);
    clientUnreachable.close();

    // Real AbortSignal.timeout verification.
    const loggerTimeout = createLogger();
    const slowFetch = vi.fn<FetchLike>((_url, init) => {
      return new Promise<Response>((_resolve, reject) => {
        const signal = init?.signal;
        if (signal?.aborted) {
          reject(signal.reason);
          return;
        }
        signal?.addEventListener(
          "abort",
          () => {
            reject(signal.reason);
          },
          { once: true }
        );
      });
    });

    const clientTimeout = new FlagClient({
      baseUrl: "https://fickle.example.com",
      apiKey: "k",
      startupTimeoutMs: 30,
      pollIntervalMs: 60_000,
      fetch: slowFetch,
      logger: loggerTimeout
    });
    await expect(clientTimeout.init()).resolves.toBeUndefined();
    expect(clientTimeout.getString("banner", "fallback")).toBe("fallback");
    expect(loggerTimeout.warn).toHaveBeenCalledTimes(1);
    clientTimeout.close();

    // HTTP 500 on startup should still fail open and recover on next background poll.
    vi.useFakeTimers();
    vi.spyOn(Math, "random").mockReturnValue(0.5);
    const logger500 = createLogger();
    const recoveringFetch = vi
      .fn<FetchLike>()
      .mockResolvedValueOnce(jsonResponse({ title: "boom" }, 500))
      .mockResolvedValueOnce(
        jsonResponse(
          {
            environment: "prod",
            revision: 7,
            values: { "feature.ready": true }
          },
          200,
          '"7"'
        )
      );

    const client500 = new FlagClient({
      baseUrl: "https://fickle.example.com",
      apiKey: "k",
      pollIntervalMs: 4_000,
      fetch: recoveringFetch,
      logger: logger500
    });
    await client500.init();
    try {
      expect(client500.getBool("feature.ready", false)).toBe(false);
      expect(logger500.warn).toHaveBeenCalledTimes(1);

      await vi.advanceTimersByTimeAsync(4_000);
      expect(recoveringFetch).toHaveBeenCalledTimes(2);
      expect(client500.getBool("feature.ready", false)).toBe(true);
    } finally {
      client500.close();
    }
  });

  it("throws on cold start failure when failOpen is false and does not start polling", async () => {
    vi.useFakeTimers();
    const fetchMock = vi
      .fn<FetchLike>()
      .mockResolvedValueOnce(jsonResponse({ title: "Unauthorized" }, 401));

    const client = new FlagClient({
      baseUrl: "https://fickle.example.com",
      apiKey: "bad-key",
      failOpen: false,
      pollIntervalMs: 1_000,
      fetch: fetchMock,
      logger: createLogger()
    });

    await expect(client.init()).rejects.toThrow(/HTTP 401/);

    await vi.advanceTimersByTimeAsync(5_000);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    client.close();
  });

  it("retains last-known-good snapshot when server drops or returns invalid payloads mid-run", async () => {
    vi.useFakeTimers();
    vi.spyOn(Math, "random").mockReturnValue(0.5);

    const logger = createLogger();
    const fetchMock = vi
      .fn<FetchLike>()
      .mockResolvedValueOnce(
        jsonResponse(
          {
            environment: "prod",
            revision: 3,
            values: { "checkout.enabled": true, "retry.limit": 4 }
          },
          200,
          '"3"'
        )
      )
      .mockRejectedValueOnce(new Error("ECONNRESET"))
      .mockResolvedValueOnce(jsonResponse({ title: "unavailable" }, 503))
      .mockResolvedValueOnce(jsonResponse({ environment: "prod" }, 200, '"4"'));

    const client = new FlagClient({
      baseUrl: "https://fickle.example.com",
      apiKey: "cfg_prod_key",
      pollIntervalMs: 2_000,
      fetch: fetchMock,
      logger
    });

    await client.init();
    try {
      expect(client.getBool("checkout.enabled")).toBe(true);
      expect(client.getNumber("retry.limit")).toBe(4);

      await vi.advanceTimersByTimeAsync(2_000);
      await vi.advanceTimersByTimeAsync(2_000);
      await vi.advanceTimersByTimeAsync(2_000);

      expect(fetchMock).toHaveBeenCalledTimes(4);
      expect(logger.warn).toHaveBeenCalledTimes(3);
      expect(client.getBool("checkout.enabled")).toBe(true);
      expect(client.getNumber("retry.limit")).toBe(4);
      // ETag must not advance after invalid 200 response.
      expect(getHeader(fetchMock.mock.calls[2]![1], "If-None-Match")).toBe(
        '"3"'
      );
    } finally {
      client.close();
    }
  });

  it("handles missing keys and type mismatches safely without throwing", () => {
    const logger = createLogger();
    const client = FlagClient.fromStatic(
      {
        boolAsString: "true",
        numberAsString: "42",
        nanValue: Number.NaN,
        infinityValue: Number.POSITIVE_INFINITY,
        negInfinityValue: Number.NEGATIVE_INFINITY,
        stringAsNumber: 123,
        jsonAsString: '{"a":1}',
        jsonAsNull: null,
        jsonAsNumber: 7
      },
      logger
    );

    // Missing keys use default values and log debug.
    expect(client.getBool("missing.bool")).toBe(false);
    expect(client.getBool("missing.bool", true)).toBe(true);
    expect(client.getString("missing.str")).toBe("");
    expect(client.getString("missing.str", "fallback")).toBe("fallback");
    expect(client.getNumber("missing.num")).toBe(0);
    expect(client.getNumber("missing.num", 99)).toBe(99);
    expect(client.getJson("missing.json", { ok: true })).toEqual({ ok: true });
    expect(logger.debug).toHaveBeenCalledTimes(7);

    // Type mismatches warn and return caller defaults.
    expect(client.getBool("boolAsString", false)).toBe(false);
    expect(client.getNumber("numberAsString", 7)).toBe(7);
    expect(client.getNumber("nanValue", 11)).toBe(11);
    expect(client.getNumber("infinityValue", 12)).toBe(12);
    expect(client.getNumber("negInfinityValue", 13)).toBe(13);
    expect(client.getString("stringAsNumber", "safe")).toBe("safe");
    expect(client.getJson("jsonAsString", { fallback: true })).toEqual({
      fallback: true
    });
    expect(client.getJson("jsonAsNull", [1, 2])).toEqual([1, 2]);
    expect(client.getJson("jsonAsNumber", { fallback: 1 })).toEqual({
      fallback: 1
    });
    expect(logger.warn).toHaveBeenCalledTimes(9);
  });

  it("supports FlagClient.fromStatic without making HTTP calls and copies input", async () => {
    const fetchSpy = vi.spyOn(globalThis, "fetch");
    const source: Record<string, unknown> = {
      "flag.dark_mode": true,
      "app.name": "Fickle",
      "app.retries": 3,
      "app.meta": { tier: "gold" }
    };

    const client = FlagClient.fromStatic(source);
    source["flag.dark_mode"] = false;

    await client.init();
    client.close();

    expect(fetchSpy).not.toHaveBeenCalled();
    expect(client.getBool("flag.dark_mode")).toBe(true);
    expect(client.getString("app.name")).toBe("Fickle");
    expect(client.getNumber("app.retries")).toBe(3);
    expect(client.getJson("app.meta", { tier: "free" })).toEqual({
      tier: "gold"
    });
  });

  it("cancels scheduled timer and aborts in-flight poll on close()", async () => {
    vi.useFakeTimers();
    vi.spyOn(Math, "random").mockReturnValue(0.5);

    let capturedSignal: AbortSignal | undefined;
    const unrefSpy = vi.fn();
    const realSetTimeout = globalThis.setTimeout;
    vi.spyOn(globalThis, "setTimeout").mockImplementation(((
      handler: TimerHandler,
      timeout?: number,
      ...args: unknown[]
    ) => {
      const handle = realSetTimeout(
        handler,
        timeout,
        ...args
      ) as unknown as NodeJS.Timeout;
      const originalUnref = handle.unref?.bind(handle);
      handle.unref = () => {
        unrefSpy();
        return originalUnref?.() ?? handle;
      };
      return handle;
    }) as unknown as typeof setTimeout);

    const fetchMock = vi
      .fn<FetchLike>()
      .mockResolvedValueOnce(
        jsonResponse(
          { environment: "dev", revision: 1, values: { "flag.x": true } },
          200,
          '"1"'
        )
      )
      .mockImplementationOnce((_url, init) => {
        capturedSignal = init?.signal ?? undefined;
        return new Promise<Response>(() => {
          // Hang until aborted.
        });
      });

    const client = new FlagClient({
      baseUrl: "https://fickle.example.com",
      apiKey: "cfg_dev_key",
      pollIntervalMs: 1_000,
      fetch: fetchMock,
      logger: createLogger()
    });

    await client.init();
    expect(unrefSpy).toHaveBeenCalledTimes(1);

    // Start the second poll (in-flight).
    await vi.advanceTimersByTimeAsync(1_000);
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(capturedSignal?.aborted).toBe(false);

    client.close();
    client.close(); // idempotent

    expect(capturedSignal?.aborted).toBe(true);

    // No further polling after close.
    await vi.advanceTimersByTimeAsync(60_000);
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(client.getBool("flag.x")).toBe(true);
  });

  it("applies ±10% jitter to every polling cycle", async () => {
    vi.useFakeTimers();
    const baseInterval = 10_000;
    const randomSpy = vi
      .spyOn(Math, "random")
      .mockReturnValueOnce(0) // -10% -> 9000ms
      .mockReturnValueOnce(1) // +10% -> 11000ms
      .mockReturnValueOnce(0.25) // -5% -> 9500ms
      .mockReturnValueOnce(0.75); // +5% -> 10500ms

    const scheduledDelays: number[] = [];
    const realSetTimeout = globalThis.setTimeout;
    vi.spyOn(globalThis, "setTimeout").mockImplementation(((
      handler: TimerHandler,
      timeout?: number,
      ...args: unknown[]
    ) => {
      if (typeof timeout === "number") {
        scheduledDelays.push(timeout);
      }
      return realSetTimeout(handler, timeout, ...args);
    }) as typeof setTimeout);

    const fetchMock = vi
      .fn<FetchLike>()
      .mockResolvedValueOnce(
        jsonResponse({ environment: "dev", revision: 1, values: {} }, 200, '"1"')
      )
      .mockResolvedValue(notModifiedResponse('"1"'));

    const client = new FlagClient({
      baseUrl: "https://fickle.example.com",
      apiKey: "cfg_dev_key",
      pollIntervalMs: baseInterval,
      fetch: fetchMock,
      logger: createLogger()
    });

    await client.init();
    try {
      await vi.advanceTimersByTimeAsync(9_000);
      await vi.advanceTimersByTimeAsync(11_000);
      await vi.advanceTimersByTimeAsync(9_500);

      expect(randomSpy).toHaveBeenCalledTimes(4);
      expect(scheduledDelays).toEqual([9_000, 11_000, 9_500, 10_500]);
      for (const delay of scheduledDelays) {
        expect(delay).toBeGreaterThanOrEqual(baseInterval * 0.9);
        expect(delay).toBeLessThanOrEqual(baseInterval * 1.1);
      }
    } finally {
      client.close();
    }
  });
});
