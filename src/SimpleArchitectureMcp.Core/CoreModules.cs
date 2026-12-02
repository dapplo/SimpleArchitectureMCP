using SimpleArchitectureMcp.Server.Modules.Archi;
using SimpleArchitectureMcp.Server.Modules.Confluence;
using SimpleArchitectureMcp.Server.Modules.GitHub;
using SimpleArchitectureMcp.Server.Modules.Jira;
using SimpleArchitectureMcp.Server.Modules.Migration;

namespace SimpleArchitectureMcp.Server;

/// <summary>The services of every module, without MCP tools: the Skill CLI's view of <c>ServerModules</c>.</summary>
public static class CoreModules
{
    public static void AddAll(IServiceCollection services, IConfiguration configuration)
    {
        services.AddConfluenceServices(configuration);
        services.AddJiraServices(configuration);
        services.AddGitHubServices(configuration);
        services.AddArchiServices(configuration);
        services.AddMigrationServices(configuration);   // after Jira and GitHub: uses both
    }
}
