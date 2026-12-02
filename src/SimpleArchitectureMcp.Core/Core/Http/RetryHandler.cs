using System.Net;

namespace SimpleArchitectureMcp.Server.Core.Http;

/// <summary>
/// The Skill CLIs' small resilience step (the MCP server uses Polly's standard pipeline instead): a deadline for the
/// response headers, and up to two retries with backoff for safe methods (GET, HEAD, OPTIONS) on network errors,
/// 408 and 5xx. 429 is left to <see cref="RateLimitHandler"/>. A CLI runs one command, so it needs no circuit breaker.
/// </summary>
public sealed class RetryHandler(TimeSpan timeout) : DelegatingHandler
{
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(1200)];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var safe = request.Method == HttpMethod.Get || request.Method == HttpMethod.Head || request.Method == HttpMethod.Options;
        for (var attempt = 0; ; attempt++)
        {
            HttpResponseMessage? response = null;
            try
            {
                response = await base.SendAsync(request, deadline.Token).ConfigureAwait(false);
                if (!safe || attempt >= Backoff.Length || !IsTransient(response.StatusCode))
                {
                    return response;
                }
            }
            catch (HttpRequestException) when (safe && attempt < Backoff.Length && !deadline.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"No answer from {request.RequestUri?.Host} within {timeout.TotalSeconds:0} s. Try again, ask for less, or raise TimeoutSeconds.");
            }

            response?.Dispose();
            await Task.Delay(Backoff[attempt], deadline.Token).ConfigureAwait(false);
        }
    }

    private static bool IsTransient(HttpStatusCode status) => status == HttpStatusCode.RequestTimeout || (int)status >= 500;
}
