using System.Text.Json;

namespace SimpleArchitectureMcp.Server.Modules.Migration;

/// <summary>The Migration module's services (from the core library) plus its MCP tools.</summary>
public static class MigrationMcpModule
{
    public static IMcpServerBuilder AddMigrationModule(this IMcpServerBuilder mcp, IConfiguration configuration, JsonSerializerOptions? jsonOptions = null)
    {
        mcp.Services.AddMigrationServices(configuration);
        mcp.WithTools<MigrationTools>(jsonOptions);
        return mcp;
    }
}
