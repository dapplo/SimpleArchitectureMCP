using SimpleArchitectureMcp.Server.Core.Cli;

// One system's Skill CLI (see the .csproj): the same commands as `simple-architecture-mcp skill <domain> …`, built
// with only that module, so the executable stays small and never opens a port. Installed in a skill folder it reads
// that folder's config.json, if there is one, else the user's <system>.json in the config folder (see SingleSkill);
// tokens come from the operating system's credential store (`config`).
#if SKILL_JIRA
SkillCli.Host = SingleSkill.Create("jira", (s, c) => SimpleArchitectureMcp.Server.Modules.Jira.JiraModule.AddJiraServices(s, c), SkillCommands.ForJira.Commands);
#elif SKILL_CONFLUENCE
SkillCli.Host = SingleSkill.Create("confluence", (s, c) => SimpleArchitectureMcp.Server.Modules.Confluence.ConfluenceModule.AddConfluenceServices(s, c), SkillCommands.ForConfluence.Commands);
#elif SKILL_GITHUB
SkillCli.Host = SingleSkill.Create("github", (s, c) => SimpleArchitectureMcp.Server.Modules.GitHub.GitHubModule.AddGitHubServices(s, c), SkillCommands.ForGitHub.Commands);
#elif SKILL_ARCHI
SkillCli.Host = SingleSkill.Create("archi", (s, c) => SimpleArchitectureMcp.Server.Modules.Archi.ArchiModule.AddArchiServices(s, c), SkillCommands.ForArchi.Commands);
#elif SKILL_MIGRATION
SkillCli.Host = SingleSkill.Create("migration", (s, c) =>
{
    SimpleArchitectureMcp.Server.Modules.Jira.JiraModule.AddJiraServices(s, c);
    SimpleArchitectureMcp.Server.Modules.GitHub.GitHubModule.AddGitHubServices(s, c);
    SimpleArchitectureMcp.Server.Modules.Migration.MigrationModule.AddMigrationServices(s, c);
}, SkillCommands.ForMigration.Commands);
#else
#error Unknown SkillModule: use jira, confluence, github, archi or migration.
#endif
return await SkillCli.RunAsync(args);
