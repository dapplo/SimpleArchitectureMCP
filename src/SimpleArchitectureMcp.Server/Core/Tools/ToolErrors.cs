using SimpleArchitectureMcp.Server.Core.Telemetry;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace SimpleArchitectureMcp.Server.Core.Tools;

/// <summary>
/// One error policy for every tool. Expected failures (bad input, API errors, timeouts, unreachable hosts, unexpected
/// responses) become a short tool error the model can act on. Anything else is left to the MCP SDK, which logs it and
/// returns a generic error, so stack traces and internals never reach the model. A cancelled call stays cancelled.
/// </summary>
public static class ToolErrors
{
    /// <summary>Runs a text tool: records the output size and maps expected failures.</summary>
    /// <param name="service">The remote side, for messages such as "Jira did not answer in time".</param>
    public static async Task<string> RunAsync(string tool, string service, Func<Task<string>> action, CancellationToken ct)
    {
        try
        {
            return DevToolsTelemetry.Output(tool, await action().ConfigureAwait(false));
        }
        catch (Exception ex) when (Describe(ex, service, ct) is { } message)
        {
            throw new McpException(message, ex);
        }
    }

    /// <summary>Runs a tool with a rich result (e.g. images); the first content block is the text.</summary>
    public static async Task<CallToolResult> RunAsync(string tool, string service, Func<Task<CallToolResult>> action,
        CancellationToken ct)
    {
        try
        {
            var result = await action().ConfigureAwait(false);
            DevToolsTelemetry.Output(tool, result.Content is [TextContentBlock text, ..] ? text.Text : string.Empty);
            return result;
        }
        catch (Exception ex) when (Describe(ex, service, ct) is { } message)
        {
            throw new McpException(message, ex);
        }
    }

    /// <summary>The message for an expected failure (see <see cref="ErrorText"/>); null for a bug, a cancellation or an existing tool error.</summary>
    public static string? Describe(Exception ex, string service, CancellationToken ct) =>
        ex switch
        {
            McpException => null,                                    // already a tool error
            Polly.Timeout.TimeoutRejectedException => $"{service} did not answer in time. Try again, ask for less, or raise TimeoutSeconds.",
            Polly.CircuitBreaker.BrokenCircuitException => $"{service} failed several times in a row, so calls pause for a few seconds. Try again shortly.",
            _ => ErrorText.Describe(ex, service, ct),
        };
}
