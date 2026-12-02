using System.Diagnostics.Metrics;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace SimpleArchitectureMcp.Server.Core.Telemetry;

public static class DevToolsTelemetry
{
    public const string ServiceName = DevToolsMetrics.ServiceName;
    public const string MeterName = DevToolsMetrics.MeterName;

    /// <summary>Records the size of a tool result and passes it through.</summary>
    public static string Output(string tool, string result) => DevToolsMetrics.Output(tool, result);

    /// <summary>OpenTelemetry tracing + metrics + logs; exported via OTLP when OTEL_EXPORTER_OTLP_ENDPOINT is set (Aspire sets it).</summary>
    public static WebApplicationBuilder AddDevToolsTelemetry(this WebApplicationBuilder builder)
    {
        builder.Logging.AddOpenTelemetry(o =>
        {
            o.IncludeFormattedMessage = true;
            o.IncludeScopes = true;
        });

        var otel = builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(ServiceName))
            .WithTracing(t => t
                .AddAspNetCoreInstrumentation(o => o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health"))
                .AddHttpClientInstrumentation()
                .AddSource("ModelContextProtocol"))
            .WithMetrics(m => m
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddMeter(MeterName, "ModelContextProtocol", "System.Runtime"));

        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            otel.UseOtlpExporter();
        }

        return builder;
    }
}
