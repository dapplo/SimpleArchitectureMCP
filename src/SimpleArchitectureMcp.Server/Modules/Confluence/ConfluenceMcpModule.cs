using System.Text.Json;

namespace SimpleArchitectureMcp.Server.Modules.Confluence;

/// <summary>The Confluence module's services (from the core library) plus its MCP tools.</summary>
public static class ConfluenceMcpModule
{
    public static IMcpServerBuilder AddConfluenceModule(this IMcpServerBuilder mcp, IConfiguration configuration, JsonSerializerOptions? jsonOptions = null)
    {
        mcp.Services.AddConfluenceServices(configuration);
        mcp.WithTools<ConfluenceTools>(jsonOptions);
        return mcp;
    }
}
