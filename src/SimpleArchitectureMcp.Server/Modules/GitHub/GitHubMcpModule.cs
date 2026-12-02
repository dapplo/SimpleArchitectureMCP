using System.Text.Json;

namespace SimpleArchitectureMcp.Server.Modules.GitHub;

/// <summary>The GitHub module's services (from the core library) plus its MCP tools.</summary>
public static class GitHubMcpModule
{
    public static IMcpServerBuilder AddGitHubModule(this IMcpServerBuilder mcp, IConfiguration configuration, JsonSerializerOptions? jsonOptions = null)
    {
        mcp.Services.AddGitHubServices(configuration);
        mcp.WithTools<GitHubTools>(jsonOptions);
        return mcp;
    }
}
