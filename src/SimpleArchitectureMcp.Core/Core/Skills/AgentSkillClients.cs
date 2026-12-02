namespace SimpleArchitectureMcp.Server.Core.Skills;

/// <summary>
/// A coding agent that reads Agent Skills from folders, and where. Clients don't share one folder, and some read
/// several. Keep this in sync with docs/skills.md. The folders come from each client's documentation as of
/// 2026-11 and should be re-checked when a client changes.
/// </summary>
/// <param name="UserFolder">Relative to the home folder.</param>
/// <param name="ProjectFolder">Relative to the project (repository) root.</param>
/// <param name="Activation">How the user (or the agent) starts a skill there, for the settings page and help.</param>
public sealed record AgentSkillClient(string Key, string Title, string UserFolder, string ProjectFolder, string Activation);

public static class AgentSkillClients
{
    public static IReadOnlyList<AgentSkillClient> All { get; } =
    [
        new("claude-code", "Claude Code", ".claude/skills", ".claude/skills",
            "Used automatically when a request matches a skill's description, or type /simple-architecture-… to run one."),
        new("codex", "OpenAI Codex", ".agents/skills", ".agents/skills",
            "Used automatically when a request matches, or mention $simple-architecture-…; /skills lists them."),
        new("copilot", "GitHub Copilot (VS Code, CLI)", ".copilot/skills", ".github/skills",
            "Used automatically in agent mode when a request matches; type / in chat to pick one."),
        new("cursor", "Cursor", ".cursor/skills", ".cursor/skills",
            "Used automatically in Agent chat when a request matches; type / to pick one."),
        new("gemini", "Gemini CLI", ".gemini/skills", ".gemini/skills",
            "The model asks to activate a matching skill and you approve; /skills list shows them."),
        new("agents", "Other (.agents/skills)", ".agents/skills", ".agents/skills",
            "The shared folder that Codex, Copilot, Cursor and Gemini CLI also read."),
    ];

    public static AgentSkillClient? Find(string? key) =>
        All.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The folder skills go in: the user's (<paramref name="projectRoot"/> null) or a project's.</summary>
    public static string Folder(AgentSkillClient client, string? projectRoot)
    {
        var relative = projectRoot is null ? client.UserFolder : client.ProjectFolder;
        var root = projectRoot is null ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : Path.GetFullPath(projectRoot);
        return Path.Combine([root, .. relative.Split('/')]);
    }
}
