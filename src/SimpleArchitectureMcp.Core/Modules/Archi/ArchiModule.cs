using System.Text.Json;
using SimpleArchitectureMcp.Server.Core.Modules;

namespace SimpleArchitectureMcp.Server.Modules.Archi;

public static class ArchiModule
{
    public const string Name = "archi";
    public const string ToolPrefix = "archi_";

    /// <summary>Where Archi usually is on this operating system (an example in the settings).</summary>
    private static string ExampleExecutable =>
        OperatingSystem.IsWindows() ? @"C:\Program Files\Archi\Archi.exe"
        : OperatingSystem.IsMacOS() ? "/Applications/Archi.app"
        : "/opt/Archi/Archi";

    /// <summary>
    /// Registers the ArchiMate slice: rendering views to PNG with a local Archi install and writing Open Exchange
    /// Format files from compact JSON. Its tools are only listed while <c>Archi:ExecutablePath</c> points at Archi.
    /// </summary>
    public static IServiceCollection AddArchiServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<ArchiRunner>();
        services.AddSingleton(sp => new ArchiService(configuration, sp.GetRequiredService<ArchiRunner>()));

        ModuleRegistry.From(services).Add(new ModuleDescriptor
        {
            Name = Name,
            Title = "Archi",
            Section = ArchiOptions.SectionName,
            ToolPrefix = ToolPrefix,
            // Three fields so the tab fits without scrolling; Scale, Margin and TimeoutSeconds are appsettings/env only.
            Settings =
            [
                new("ExecutablePath", "Archi executable", "text", Required: true,
                    Help: "The full path of Archi.exe (Windows), the Archi launcher (Linux) or Archi.app (macOS). Archi 5 or later.",
                    Example: ExampleExecutable),
                new("Renderer", "Renderer", "select", Options: [ArchiOptions.HtmlReport, ArchiOptions.JArchi],
                    Help: "HtmlReport works with plain Archi (100% scale). jArchi needs the jArchi plugin and honours Archi:Scale.",
                    Default: ArchiOptions.HtmlReport),
                new("OutputDirectory", "Output folder", "text", Help: "For PNG and .xml files when a tool call names no path.",
                    Default: "temp/simple-architecture-mcp/archi"),
            ],
            Status = sp =>
            {
                var state = sp.GetRequiredService<ArchiService>().Current;
                return new ModuleStatus(state.Executable is not null, state.Message);
            },
            Conversions =
            [
                new("png", "Model → PNG", "file", null, ".xml,.archimate",
                    (sp, input, ct) => sp.GetRequiredService<ArchiService>().DownloadPngAsync(input.FilePath!, ct)),
                new("drawio", "Model → draw.io (.drawio)", "file", null, ".xml,.archimate",
                    (sp, input, ct) => sp.GetRequiredService<ArchiService>().DownloadDrawioAsync(input.FilePath!, ct)),
                new("format", "Open Exchange .xml ⇄ .archimate", "file", null, ".xml,.archimate",
                    (sp, input, ct) => sp.GetRequiredService<ArchiService>().DownloadOtherFormatAsync(input.FilePath!, ct)),
            ],
            Test = (sp, ct) => sp.GetRequiredService<ArchiService>().TestAsync(ct),
        });

        return services;
    }
}
