using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace FlagService.UnitTests.Sdk;

internal sealed record CapturedRequest(
    HttpMethod Method,
    Uri? RequestUri,
    string? ApiKey,
    string? IfNoneMatch);

internal sealed class StubHttpMessageHandler(
    Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
{
    private int _callCount;

    public ConcurrentQueue<CapturedRequest> Requests { get; } = new();

    public int CallCount => Volatile.Read(ref _callCount);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var index = Interlocked.Increment(ref _callCount) - 1;

        var apiKey = request.Headers.TryGetValues("X-Api-Key", out var apiKeyValues)
            ? string.Join(",", apiKeyValues)
            : null;
        var ifNoneMatch = request.Headers.TryGetValues("If-None-Match", out var inmValues)
            ? string.Join(",", inmValues)
            : null;

        Requests.Enqueue(new CapturedRequest(request.Method, request.RequestUri, apiKey, ifNoneMatch));
        return handler(request, index, cancellationToken);
    }

    public static HttpResponseMessage JsonResponse(
        HttpStatusCode statusCode,
        string json,
        string? etag = null)
    {
        var response = new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        if (etag is not null)
        {
            response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
        }

        return response;
    }

    public static HttpResponseMessage NotModified(string? etag = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.NotModified);
        if (etag is not null)
        {
            response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
        }

        return response;
    }
}
