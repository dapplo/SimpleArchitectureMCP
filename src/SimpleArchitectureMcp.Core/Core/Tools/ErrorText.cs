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
        // An IOException, but the network's fault (the answer was cut off), not the user's input.
        HttpIOException io => $"{service} request failed: {Network(io.HttpRequestError, io.Message)}",
        IToolError or ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException
            or System.Xml.XmlException => ex.Message,
        HttpRequestException http => $"{service} request failed: {Network(http.HttpRequestError, Innermost(http))}",
        JsonException => $"{service} sent an unexpected response (not the expected JSON). Check the base URL: a login page, VPN or proxy may be answering instead.",
        // HttpClient and our own deadlines surface as cancellations; a call the client cancelled stays cancelled.
        OperationCanceledException when !ct.IsCancellationRequested => $"{service} did not answer in time. Try again, ask for less, or raise TimeoutSeconds.",
        _ => null,
    };

    /// <summary>
    /// What went wrong on the network, in words: the single-system programs are trimmed without .NET's message texts,
    /// so the runtime's own message can be a bare key such as <c>net_http_invalid_response_premature_eof</c>.
    /// </summary>
    internal static string Network(HttpRequestError error, string message)
    {
        var text = error switch
        {
            HttpRequestError.ResponseEnded => "the connection closed before the answer was complete. Try again; if it keeps happening, a proxy or VPN may be cutting off the connection.",
            HttpRequestError.NameResolutionError => "the host name could not be found. Check the base URL and whether you need a VPN.",
            HttpRequestError.ConnectionError => "could not connect. Check the base URL, VPN or proxy.",
            HttpRequestError.SecureConnectionError => "the secure (TLS) connection failed: a certificate problem, or a proxy in between.",
            HttpRequestError.ProxyTunnelError => "the proxy refused the connection.",
            HttpRequestError.UserAuthenticationError => "the proxy asked for credentials that were not accepted.",
            HttpRequestError.HttpProtocolError or HttpRequestError.InvalidResponse => "the server sent an answer that is not valid HTTP. A proxy or VPN may be answering instead.",
            HttpRequestError.VersionNegotiationError or HttpRequestError.ExtendedConnectNotSupported => "the server does not speak the required HTTP version.",
            HttpRequestError.ConfigurationLimitExceeded => "the answer was larger than allowed.",
            _ => null,
        };

        return text is null ? message : LooksLikeKey(message) ? text : $"{text} ({message})";
    }

    /// <summary>A resource key instead of a sentence: one word with underscores.</summary>
    private static bool LooksLikeKey(string message) =>
        !message.Contains(' ', StringComparison.Ordinal) && message.Contains('_', StringComparison.Ordinal)
        || message.StartsWith("net_", StringComparison.Ordinal);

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
