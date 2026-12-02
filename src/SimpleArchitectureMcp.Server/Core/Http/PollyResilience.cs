using System.Net;
using Microsoft.Extensions.Http.Resilience;
using SimpleArchitectureMcp.Server.Core.Http;

namespace SimpleArchitectureMcp.Server.Core.Http;

/// <summary>The MCP server's resilience for module HttpClients: Polly's standard pipeline (long-running process).</summary>
public static class PollyResilience
{
    /// <summary>Retries only for safe/idempotent methods; 429s are left to <see cref="RateLimitHandler"/> and don't trip the breaker.</summary>
    public static void Add(IHttpClientBuilder builder, TimeSpan timeout) =>
        builder.AddStandardResilienceHandler(o =>
        {
            o.TotalRequestTimeout.Timeout = timeout;
            o.AttemptTimeout.Timeout = timeout / 2;
            o.CircuitBreaker.SamplingDuration = timeout; // must be >= 2x attempt timeout
            o.Retry.ShouldHandle = args => ValueTask.FromResult(IsTransientNotRateLimited(args.Outcome));
            o.CircuitBreaker.ShouldHandle = args => ValueTask.FromResult(IsTransientNotRateLimited(args.Outcome));
            o.Retry.DisableForUnsafeHttpMethods();
        });

    private static bool IsTransientNotRateLimited(Polly.Outcome<HttpResponseMessage> outcome) =>
        outcome.Result?.StatusCode != HttpStatusCode.TooManyRequests && HttpClientResiliencePredicates.IsTransient(outcome);
}
