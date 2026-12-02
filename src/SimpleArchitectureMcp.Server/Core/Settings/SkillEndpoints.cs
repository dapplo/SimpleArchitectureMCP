using SimpleArchitectureMcp.Server.Core.Modules;
using SimpleArchitectureMcp.Server.Core.Skills;

namespace SimpleArchitectureMcp.Server.Core.Settings;

/// <param name="ProjectFolder">Relative to a repository root, e.g. .github/skills.</param>
public sealed record SkillClientView(string Key, string Title, string Folder, string ProjectFolder, string Activation, string Command);

public sealed record AgentSkillView(string Name, string Description, string Module, bool Active);

public sealed record SkillsView(IReadOnlyList<SkillClientView> Clients, IReadOnlyList<AgentSkillView> Skills);

/// <param name="ProjectDir">Install into this repository (committed skills that call the program on PATH) instead of the user folder.</param>
public sealed record SkillInstallRequest(string? Client, bool All, string? ProjectDir = null);

/// <summary>
/// The settings page's "Agent Skills" tab: the downloadable skills (for agents without MCP), where each client reads
/// them, and install or download for this machine. Same loopback and same-origin checks as the rest of the settings API.
/// </summary>
internal static class SkillEndpoints
{
    public static void MapSkills(this WebApplication app)
    {
        var registry = app.Services.GetRequiredService<ModuleRegistry>();
        var group = app.MapGroup("/api/skills").AddEndpointFilter(async (ctx, next) =>
            SettingsEndpoints.IsSameOriginLoopback(ctx.HttpContext.Request) ? await next(ctx) : Results.StatusCode(StatusCodes.Status403Forbidden));

        group.MapGet("/", (IServiceProvider sp) =>
        {
            var active = registry.ActiveModules(sp).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var exe = AgentSkillPackages.ThisExecutable() ?? Telemetry.DevToolsTelemetry.ServiceName;
            var quoted = exe.Contains(' ', StringComparison.Ordinal) ? $"\"{exe}\"" : exe;
            return Results.Ok(new SkillsView(
                [.. AgentSkillClients.All.Select(c => new SkillClientView(c.Key, c.Title, AgentSkillClients.Folder(c, null), c.ProjectFolder, c.Activation,
                    $"{quoted} skill install --client {c.Key}"))],
                [.. AgentSkillPackages.LoadEmbedded().Select(s => new AgentSkillView(s.Name, s.Description, s.Module, active.Contains(s.Module)))]));
        });

        group.MapPost("/install", (SkillInstallRequest request, IServiceProvider sp) =>
        {
            if (AgentSkillClients.Find(request.Client) is not { } client)
            {
                return Results.BadRequest(new ResultView(false, "Pick a client."));
            }

            if (Chosen(sp, request.All) is not { Count: > 0 } skills)
            {
                return Results.BadRequest(new ResultView(false, "Configure a module first, or include the skills of unconfigured modules."));
            }

            string? project = null;
            if (!string.IsNullOrWhiteSpace(request.ProjectDir))
            {
                project = Path.GetFullPath(request.ProjectDir.Trim().Trim('"'));
                if (!Directory.Exists(project))
                {
                    return Results.BadRequest(new ResultView(false, $"Folder not found: {project}"));
                }
            }

            try
            {
                // Skills in a repository are committed and used on other machines, so they call the program by name on PATH.
                var folder = AgentSkillClients.Folder(client, project);
                var lines = AgentSkillPackages.Install(skills, folder, project is null ? AgentSkillPackages.ThisExecutable() : null, force: false);
                return Results.Ok(new ResultView(true, $"{string.Join("; ", lines.Select(l => l.Split(" | ")[0]))} in {folder}."
                    + (project is null ? "" : " They call simple-architecture-mcp on PATH; commit the folder to share them.")
                    + $" Start a new {client.Title} session to load them."));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Results.BadRequest(new ResultView(false, ex.Message));
            }
        });

        // POST (not GET) so a cross-site <a> or <img> can't trigger it; the zip names this machine's executable.
        group.MapPost("/download", (bool? all, IServiceProvider sp) =>
            Chosen(sp, all == true) is { Count: > 0 } skills
                ? Results.File(AgentSkillPackages.Zip(skills, AgentSkillPackages.ThisExecutable()), "application/zip", "simple-architecture-mcp-skills.zip")
                : Results.BadRequest(new ResultView(false, "Configure a module first, or include the skills of unconfigured modules.")));

        List<AgentSkill> Chosen(IServiceProvider sp, bool all)
        {
            var active = registry.ActiveModules(sp).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. AgentSkillPackages.LoadEmbedded().Where(s => all || active.Contains(s.Module))];
        }
    }
}
