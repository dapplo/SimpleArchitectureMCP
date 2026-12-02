using System.Text.Json;

namespace SimpleArchitectureMcp.Server.Modules.Jira;

/// <summary>The Jira module's services (from the core library) plus its MCP tools.</summary>
public static class JiraMcpModule
{
    public static IMcpServerBuilder AddJiraModule(this IMcpServerBuilder mcp, IConfiguration configuration, JsonSerializerOptions? jsonOptions = null)
    {
        mcp.Services.AddJiraServices(configuration);
        mcp.WithTools<JiraTools>(jsonOptions);
        return mcp;
    }
}
