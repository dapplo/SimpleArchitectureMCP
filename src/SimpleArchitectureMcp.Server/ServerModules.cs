using SimpleArchitectureMcp.Server.Core.Json;
using SimpleArchitectureMcp.Server.Modules.Archi;
using SimpleArchitectureMcp.Server.Modules.Confluence;
using SimpleArchitectureMcp.Server.Modules.GitHub;
using SimpleArchitectureMcp.Server.Modules.Jira;
using SimpleArchitectureMcp.Server.Modules.Migration;

namespace SimpleArchitectureMcp.Server;

/// <summary>
/// The one list of modules, shared by the MCP server (Program.cs) and the Skill CLI (<c>skill …</c>), so both get the
/// same services, settings and availability rules.
/// </summary>
public static class ServerModules
{
    /// <summary>The AOT-safe JSON contexts of all modules.</summary>
    public static DevToolsJson Json() => DevToolsJson.Compose(ConfluenceJsonContext.Default, JiraJsonContext.Default,
        GitHubJsonContext.Default, ArchiJsonContext.Default);

    public static IMcpServerBuilder AddAllModules(this IMcpServerBuilder mcp, IConfiguration configuration, DevToolsJson json)
    {
        Core.Http.ModuleHttpClientExtensions.Resilience = Core.Http.PollyResilience.Add;   // a long-running server: full Polly pipeline
        mcp.AddConfluenceModule(configuration, json.McpOptions);
        mcp.AddJiraModule(configuration, json.McpOptions);
        mcp.AddGitHubModule(configuration, json.McpOptions);
        mcp.AddArchiModule(configuration, json.McpOptions);
        mcp.AddMigrationModule(configuration, json.McpOptions); // after Jira and GitHub: uses both
        return mcp;
    }
}
