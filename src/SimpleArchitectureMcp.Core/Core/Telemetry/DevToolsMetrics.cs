using System.Diagnostics.Metrics;

namespace SimpleArchitectureMcp.Server.Core.Telemetry;

/// <summary>The product's metrics (plain System.Diagnostics.Metrics; the server exports them with OpenTelemetry).</summary>
public static class DevToolsMetrics
{
    public const string ServiceName = "simple-architecture-mcp";
    public const string MeterName = "SimpleArchitectureMcp";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Histogram<long> ResponseSize = Meter.CreateHistogram<long>(
        "simple_architecture_mcp.http.client.response.body.size", "By", "Downstream API response body size.");

    private static readonly Histogram<long> ToolOutputSize = Meter.CreateHistogram<long>(
        "simple_architecture_mcp.tool.output.size", "{char}", "Characters returned to the model per tool call (token proxy).");

    public static void RecordResponseSize(string module, string method, int status, long bytes) =>
        ResponseSize.Record(bytes,
            new KeyValuePair<string, object?>("simple_architecture_mcp.module", module),
            new KeyValuePair<string, object?>("http.request.method", method),
            new KeyValuePair<string, object?>("http.response.status_code", status));

    /// <summary>Records the size of a tool result and passes it through.</summary>
    public static string Output(string tool, string result)
    {
        ToolOutputSize.Record(result.Length, new KeyValuePair<string, object?>("mcp.tool.name", tool));
        return result;
    }

}
