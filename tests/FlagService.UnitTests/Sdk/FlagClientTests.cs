using System.Net;
using FlagService.Sdk;

namespace FlagService.UnitTests.Sdk;

public sealed class FlagClientTests
{
    private sealed record FeatureConfig(string Mode, int MaxRetries, string[] Regions);

    private static FlagClientOptions DefaultOptions(
        string baseUrl = "https://flags.internal/",
        string apiKey = "cfg_dev_secret123",
        bool failOpen = true,
        TimeSpan? pollInterval = null,
        TimeSpan? startupTimeout = null,
        double jitterFraction = 0.10) => new()
    {
        BaseUrl = baseUrl,
        ApiKey = apiKey,
        FailOpenOnStartup = failOpen,
        PollInterval = pollInterval ?? TimeSpan.FromSeconds(45),
        StartupTimeout = startupTimeout ?? TimeSpan.FromSeconds(2.5),
        JitterFraction = jitterFraction
    };

    private static Task WaitForeverAsync(TimeSpan _, CancellationToken ct) =>
        Task.Delay(Timeout.InfiniteTimeSpan, ct);

    [Fact]
    public async Task StartAsync_LoadsInitialSnapshot_AndEvaluatesAllTypedGetters()
    {
        const string payload = """
        {
          "environment": "dev",
          "revision": 42,
          "values": {
            "flag.enabled": true,
            "flag.disabled": false,
            "app.greeting": "hello",
            "app.max_items": 25,
            "app.ratio": 0.75,
            "app.config": { "mode": "canary", "maxRetries": 3, "regions": ["us-east", "eu-west"] }
          }
        }
        """;

        using var handler = new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, payload, "\"42\"")));
        using var httpClient = new HttpClient(handler);
        await using var client = new FlagClient(
            httpClient,
            DefaultOptions(baseUrl: "https://flags.internal/fickle///"),
            delayAsync: WaitForeverAsync);

        await client.StartAsync(CancellationToken.None);

        Assert.True(client.GetBool("flag.enabled"));
        Assert.False(client.GetBool("flag.disabled", defaultValue: true));
        Assert.Equal("hello", client.GetString("app.greeting"));
        Assert.Equal(25, client.GetInt("app.max_items"));
        Assert.Equal(0.75, client.GetDouble("app.ratio"));

        var cfg = client.GetJson("app.config", new FeatureConfig("off", 0, []));
        Assert.Equal("canary", cfg.Mode);
        Assert.Equal(3, cfg.MaxRetries);
        Assert.Equal(["us-east", "eu-west"], cfg.Regions);

        Assert.Equal("\"42\"", client.CurrentETag);
        Assert.True(handler.Requests.TryDequeue(out var req));
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.Equal("https://flags.internal/fickle/api/sdk/snapshot", req.RequestUri?.ToString());
        Assert.Equal("cfg_dev_secret123", req.ApiKey);
        Assert.Null(req.IfNoneMatch);

        await client.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task PollOnceAsync_On304NotModified_SendsIfNoneMatchAndKeepsSnapshotReference()
    {
        const string payload = """
        { "environment": "prod", "revision": 10, "values": { "flag.a": true } }
        """;

        using var handler = new StubHttpMessageHandler((_, index, _) => Task.FromResult(
            index == 0
                ? StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, payload, "\"10\"")
                : StubHttpMessageHandler.NotModified("\"10\"")));
        using var httpClient = new HttpClient(handler);
        await using var client = new FlagClient(httpClient, DefaultOptions(), delayAsync: WaitForeverAsync);

        await client.StartAsync(CancellationToken.None);
        var initialSnapshotRef = client.CurrentSnapshot;

        await client.PollOnceAsync(CancellationToken.None);

        Assert.Same(initialSnapshotRef, client.CurrentSnapshot);
        Assert.True(client.GetBool("flag.a"));
        Assert.Equal("\"10\"", client.CurrentETag);

        var requests = handler.Requests.ToArray();
        Assert.Equal(2, requests.Length);
        Assert.Null(requests[0].IfNoneMatch);
        Assert.Equal("\"10\"", requests[1].IfNoneMatch);

        await client.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task PollOnceAsync_On200WithNewETag_SwapsSnapshotAtomically()
    {
        const string v1 = """{ "environment": "dev", "revision": 1, "values": { "flag.a": false, "app.v": 1 } }""";
        const string v2 = """{ "environment": "dev", "revision": 2, "values": { "flag.a": true, "app.v": 2 } }""";

        using var handler = new StubHttpMessageHandler((_, index, _) => Task.FromResult(
            index switch
            {
                0 => StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, v1, "\"1\""),
                1 => StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, v2, "\"2\""),
                _ => StubHttpMessageHandler.NotModified("\"2\"")
            }));
        using var httpClient = new HttpClient(handler);
        await using var client = new FlagClient(httpClient, DefaultOptions(), delayAsync: WaitForeverAsync);

        await client.StartAsync(CancellationToken.None);
        var snapshotV1 = client.CurrentSnapshot;
        Assert.False(client.GetBool("flag.a"));
        Assert.Equal(1, client.GetInt("app.v"));

        await client.PollOnceAsync(CancellationToken.None);
        var snapshotV2 = client.CurrentSnapshot;
        Assert.NotSame(snapshotV1, snapshotV2);
        Assert.True(client.GetBool("flag.a"));
        Assert.Equal(2, client.GetInt("app.v"));
        Assert.Equal("\"2\"", client.CurrentETag);

        // Next poll sends the updated ETag.
        await client.PollOnceAsync(CancellationToken.None);
        var requests = handler.Requests.ToArray();
        Assert.Equal("\"1\"", requests[1].IfNoneMatch);
        Assert.Equal("\"2\"", requests[2].IfNoneMatch);

        await client.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task StartAsync_FailOpen_HandlesNetworkFailureTimeoutAndNon200()
    {
        // Unreachable / HttpRequestException
        using (var handler = new StubHttpMessageHandler((_, _, _) =>
            throw new HttpRequestException("Connection refused")))
        using (var httpClient = new HttpClient(handler))
        await using (var client = new FlagClient(httpClient, DefaultOptions(failOpen: true), delayAsync: WaitForeverAsync))
        {
            await client.StartAsync(CancellationToken.None);
            Assert.True(client.GetBool("missing.flag", defaultValue: true));
            await client.StopAsync(CancellationToken.None);
        }

        // Timeout
        using (var handler = new StubHttpMessageHandler(async (_, _, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, """{"values":{}}""");
        }))
        using (var httpClient = new HttpClient(handler))
        await using (var client = new FlagClient(
            httpClient,
            DefaultOptions(failOpen: true, startupTimeout: TimeSpan.FromMilliseconds(50)),
            delayAsync: WaitForeverAsync))
        {
            await client.StartAsync(CancellationToken.None);
            Assert.Equal("fallback", client.GetString("missing", "fallback"));
            await client.StopAsync(CancellationToken.None);
        }

        // 500, 401, and unexpected 304 on cold start
        foreach (var status in new[] { HttpStatusCode.InternalServerError, HttpStatusCode.Unauthorized, HttpStatusCode.NotModified })
        {
            using var handler = new StubHttpMessageHandler((_, _, _) =>
                Task.FromResult(new HttpResponseMessage(status)));
            using var httpClient = new HttpClient(handler);
            await using var client = new FlagClient(httpClient, DefaultOptions(failOpen: true), delayAsync: WaitForeverAsync);

            await client.StartAsync(CancellationToken.None);
            Assert.Equal(99, client.GetInt("missing", 99));
            await client.StopAsync(CancellationToken.None);
        }

        // Malformed payload
        using (var handler = new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, "{not json"))))
        using (var httpClient = new HttpClient(handler))
        await using (var client = new FlagClient(httpClient, DefaultOptions(failOpen: true), delayAsync: WaitForeverAsync))
        {
            await client.StartAsync(CancellationToken.None);
            Assert.Equal(1.5, client.GetDouble("missing", 1.5));
            await client.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task StartAsync_FailClosed_ThrowsOnFailureAndTimeout()
    {
        // Network error
        using (var handler = new StubHttpMessageHandler((_, _, _) =>
            throw new HttpRequestException("Connection refused")))
        using (var httpClient = new HttpClient(handler))
        await using (var client = new FlagClient(httpClient, DefaultOptions(failOpen: false), delayAsync: WaitForeverAsync))
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => client.StartAsync(CancellationToken.None));
        }

        // Timeout
        using (var handler = new StubHttpMessageHandler(async (_, _, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, """{"values":{}}""");
        }))
        using (var httpClient = new HttpClient(handler))
        await using (var client = new FlagClient(
            httpClient,
            DefaultOptions(failOpen: false, startupTimeout: TimeSpan.FromMilliseconds(50)),
            delayAsync: WaitForeverAsync))
        {
            await Assert.ThrowsAsync<TimeoutException>(() => client.StartAsync(CancellationToken.None));
        }

        // 500 & 401
        foreach (var status in new[] { HttpStatusCode.InternalServerError, HttpStatusCode.Unauthorized })
        {
            using var handler = new StubHttpMessageHandler((_, _, _) =>
                Task.FromResult(new HttpResponseMessage(status)));
            using var httpClient = new HttpClient(handler);
            await using var client = new FlagClient(httpClient, DefaultOptions(failOpen: false), delayAsync: WaitForeverAsync);

            var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.StartAsync(CancellationToken.None));
            Assert.Equal(status, ex.StatusCode);
        }
    }

    [Fact]
    public async Task BackgroundPolling_RetainsLastKnownGood_OnTransientFailuresAndBadPayloads()
    {
        const string goodPayload = """
        { "environment": "prod", "revision": 5, "values": { "checkout.enabled": true, "limit": 10 } }
        """;

        var pollCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayGate = new SemaphoreSlim(0, 10);

        using var handler = new StubHttpMessageHandler((_, index, _) => index switch
        {
            0 => Task.FromResult(StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, goodPayload, "\"5\"")),
            1 => throw new HttpRequestException("Network blip"),
            2 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
            3 => Task.FromResult(StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, """{"environment":"prod"}""", "\"6\"")),
            4 => Task.FromResult(StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, "{bad json", "\"7\"")),
            _ => Task.FromResult(StubHttpMessageHandler.NotModified("\"5\""))
        });

        var delaysSeen = 0;
        Task ControlledDelay(TimeSpan _, CancellationToken ct)
        {
            if (Interlocked.Increment(ref delaysSeen) == 5)
            {
                pollCompleted.TrySetResult();
            }

            return delayGate.WaitAsync(ct);
        }

        using var httpClient = new HttpClient(handler);
        await using var client = new FlagClient(httpClient, DefaultOptions(), delayAsync: ControlledDelay);

        await client.StartAsync(CancellationToken.None);
        var initialRef = client.CurrentSnapshot;

        // Release 4 failing polls then wait for the loop to reach the 5th delay.
        delayGate.Release(4);
        await pollCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(initialRef, client.CurrentSnapshot);
        Assert.True(client.GetBool("checkout.enabled"));
        Assert.Equal(10, client.GetInt("limit"));
        Assert.Equal("\"5\"", client.CurrentETag);
        Assert.Equal(5, handler.CallCount);

        await client.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task TypedGetters_OnMissingKeysAndTypeMismatches_ReturnDefaultsWithoutThrowing()
    {
        const string payload = """
        {
          "environment": "dev",
          "revision": 1,
          "values": {
            "bool.as_string": "true",
            "bool.as_number": 1,
            "str.as_bool": true,
            "int.as_float": 3.5,
            "int.as_string": "42",
            "int.overflow": 99999999999999,
            "double.as_string": "3.14",
            "json.null": null,
            "json.wrong_shape": "not-an-object"
          }
        }
        """;

        using var handler = new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, payload, "\"1\"")));
        using var httpClient = new HttpClient(handler);
        await using var client = new FlagClient(httpClient, DefaultOptions(), delayAsync: WaitForeverAsync);

        await client.StartAsync(CancellationToken.None);

        // Missing keys
        Assert.True(client.GetBool("missing.bool", true));
        Assert.Equal("def", client.GetString("missing.str", "def"));
        Assert.Equal(7, client.GetInt("missing.int", 7));
        Assert.Equal(2.5, client.GetDouble("missing.dbl", 2.5));
        var fallbackCfg = new FeatureConfig("default", 1, []);
        Assert.Same(fallbackCfg, client.GetJson("missing.json", fallbackCfg));

        // Strict mismatches
        Assert.False(client.GetBool("bool.as_string", false));
        Assert.True(client.GetBool("bool.as_number", true));
        Assert.Equal("fallback", client.GetString("str.as_bool", "fallback"));
        Assert.Equal(11, client.GetInt("int.as_float", 11));
        Assert.Equal(12, client.GetInt("int.as_string", 12));
        Assert.Equal(13, client.GetInt("int.overflow", 13));
        Assert.Equal(1.25, client.GetDouble("double.as_string", 1.25));
        Assert.Same(fallbackCfg, client.GetJson("json.null", fallbackCfg));
        Assert.Same(fallbackCfg, client.GetJson("json.wrong_shape", fallbackCfg));

        await client.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void ComputeNextPollDelay_StaysStrictlyWithinJitterBounds()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));

        var baseInterval = TimeSpan.FromSeconds(45);
        var sample = 0.0;
        using var client = new FlagClient(
            httpClient,
            DefaultOptions(pollInterval: baseInterval, jitterFraction: 0.10),
            randomDouble: () => sample);

        // Boundaries
        sample = 0.0;
        Assert.Equal(TimeSpan.FromSeconds(40.5), client.ComputeNextPollDelay());

        sample = 0.5;
        Assert.Equal(TimeSpan.FromSeconds(45.0), client.ComputeNextPollDelay());

        sample = 1.0;
        Assert.Equal(TimeSpan.FromSeconds(49.5), client.ComputeNextPollDelay());

        // Sweeping samples
        var min = baseInterval.TotalMilliseconds * 0.90;
        var max = baseInterval.TotalMilliseconds * 1.10;
        for (var i = 0; i <= 100; i++)
        {
            sample = i / 100.0;
            var actualMs = client.ComputeNextPollDelay().TotalMilliseconds;
            Assert.InRange(actualMs, min, max);
        }
    }

    [Fact]
    public async Task StopAsyncAndDispose_CancelBackgroundPollingCleanly()
    {
        var delayCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task TrackingDelay(TimeSpan _, CancellationToken ct)
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            catch (OperationCanceledException)
            {
                delayCancelled.TrySetResult();
                throw;
            }
        }

        using var handler = new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse(HttpStatusCode.OK, """{"values":{}}""", "\"1\"")));
        using var httpClient = new HttpClient(handler);
        var client = new FlagClient(httpClient, DefaultOptions(), delayAsync: TrackingDelay);

        await client.StartAsync(CancellationToken.None);
        await client.StopAsync(CancellationToken.None);
        await delayCancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // Idempotent second stop and dispose
        await client.StopAsync(CancellationToken.None);
        client.Dispose();
        client.Dispose();
    }

    [Fact]
    public void Constructor_ValidatesOptions()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));

        Assert.Throws<InvalidOperationException>(() => new FlagClient(httpClient, DefaultOptions(baseUrl: "")));
        Assert.Throws<InvalidOperationException>(() => new FlagClient(httpClient, DefaultOptions(baseUrl: "ftp://flags.internal")));
        Assert.Throws<InvalidOperationException>(() => new FlagClient(httpClient, DefaultOptions(apiKey: "   ")));
        Assert.Throws<InvalidOperationException>(() => new FlagClient(httpClient, DefaultOptions(pollInterval: TimeSpan.Zero)));
        Assert.Throws<InvalidOperationException>(() => new FlagClient(httpClient, DefaultOptions(startupTimeout: TimeSpan.FromSeconds(-1))));
        Assert.Throws<InvalidOperationException>(() => new FlagClient(httpClient, DefaultOptions(jitterFraction: 1.0)));
        Assert.Throws<InvalidOperationException>(() => new FlagClient(httpClient, DefaultOptions(jitterFraction: -0.1)));
    }
}
