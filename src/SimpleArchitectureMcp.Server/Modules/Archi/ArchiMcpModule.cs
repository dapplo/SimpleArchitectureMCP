using System.Text.Json;

namespace SimpleArchitectureMcp.Server.Modules.Archi;

/// <summary>The Archi module's services (from the core library) plus its MCP tools.</summary>
public static class ArchiMcpModule
{
    public static IMcpServerBuilder AddArchiModule(this IMcpServerBuilder mcp, IConfiguration configuration, JsonSerializerOptions? jsonOptions = null)
    {
        mcp.Services.AddArchiServices(configuration);
        mcp.WithTools<ArchiTools>(jsonOptions);
        return mcp;
    }
}
