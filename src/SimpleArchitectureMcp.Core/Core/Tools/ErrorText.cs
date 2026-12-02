using System.Text.Json;

namespace SimpleArchitectureMcp.Server.Core.Tools;

/// <summary>Marks an exception whose message is written for the model: short, actionable, no secrets.</summary>
public interface IToolError;

/// <summary>A tool error saying that a module is not (validly) configured; the CLI maps it to its own exit code.</summary>
public interface INotConfiguredError : IToolError;

/// <summary>
/// The short, actionable message for an expected failure (bad input, API errors, timeouts, unreachable hosts,
/// unexpected responses), shared by the MCP tools and the Skill CLI. Anything else is a bug and gets no message, so
/// stack traces and internals never reach the model.
/// </summary>
public static class ErrorText
{
    /// <summary>
    /// The message for an expected failure, or null when <paramref name="ex"/> is a bug or a cancellation by the caller.
    /// </summary>
    /// <param name="service">The remote side, for messages such as "Jira did not answer in time".</param>
    /// <param name="ct">The call's token: a cancellation it did not ask for is a timeout.</param>
    public static string? Describe(Exception ex, string service, CancellationToken ct) => ex switch
    {
        IToolError or ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException
            or System.Xml.XmlException => ex.Message,
        HttpRequestException http => $"{service} request failed: {Innermost(http)}",
        JsonException => $"{service} sent an unexpected response (not the expected JSON). Check the base URL: a login page, VPN or proxy may be answering instead.",
        // HttpClient and our own deadlines surface as cancellations; a call the client cancelled stays cancelled.
        OperationCanceledException when !ct.IsCancellationRequested => $"{service} did not answer in time. Try again, ask for less, or raise TimeoutSeconds.",
        _ => null,
    };

    /// <summary>"The SSL connection could not be established, see inner exception." is no help; the inner message is.</summary>
    private static string Innermost(HttpRequestException ex)
    {
        Exception e = ex;
        while (e.InnerException is { } inner && e.Message.Contains("inner exception", StringComparison.OrdinalIgnoreCase))
        {
            e = inner;
        }

        return e.Message;
    }
}
