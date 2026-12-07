using System.Net;
using System.Net.Http.Headers;

namespace SimpleArchitectureMcp.Server.Core.Http;

public static class ModuleHttpClientExtensions
{
    /// <summary>
    /// Adds the resilience step to a module's HttpClient. Default: <see cref="RetryHandler"/> (small, for the Skill CLIs).
    /// The MCP server replaces it with Polly's standard pipeline (retries, timeouts, circuit breaker) before adding modules.
    /// </summary>
    public static Action<IHttpClientBuilder, TimeSpan> Resilience { get; set; } =
        (builder, timeout) => builder.AddHttpMessageHandler(() => new RetryHandler(timeout));

    /// <summary>
    /// Registers an isolated named HttpClient for an integration module: payload metrics, a standard resilience
    /// pipeline (see <see cref="Resilience"/>), gzip/deflate/brotli responses and, optionally, a fixed base address and credentials.
    /// Modules whose settings can change at runtime leave those null and set them per adapter/request instead.
    /// HttpClient tracing/metrics are picked up by OpenTelemetry automatically.
    /// </summary>
    public static IHttpClientBuilder AddModuleHttpClient(this IServiceCollection services, string name, TimeSpan timeout,
        Uri? baseAddress = null, AuthenticationHeaderValue? authorization = null)
    {
        var builder = services
            .AddHttpClient(name, client =>
            {
                if (baseAddress is not null)
                {
                    client.BaseAddress = baseAddress;
                }

                client.Timeout = Timeout.InfiniteTimeSpan; // up to the response headers: resilience pipeline; body: the caller's token
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("simple-architecture-mcp", "1.0"));
            })
            .ConfigurePrimaryHttpMessageHandler((handler, _) =>
            {
                // Atlassian and GitHub compress JSON 5-10x; the body is decompressed while it streams.
                switch (handler)
                {
                    case HttpClientHandler h:
                        h.AutomaticDecompression = DecompressionMethods.All;
                        break;
                    case SocketsHttpHandler s:
                        s.AutomaticDecompression = DecompressionMethods.All;
                        break;
                }
            })
            .AddHttpMessageHandler(() => new PayloadMetricsHandler(name));

        if (authorization is not null)
        {
            builder.AddHttpMessageHandler(() => new StaticAuthHandler(authorization));
        }

        // Outside the resilience pipeline: a Retry-After wait must not count against the request timeout.
        builder.AddHttpMessageHandler(() => new RateLimitHandler());

        Resilience(builder, timeout);

        // Inside the resilience step: an answer cut off while its body is read is retried too.
        builder.AddHttpMessageHandler(() => new BodyBufferHandler());

        return builder;
    }
}
