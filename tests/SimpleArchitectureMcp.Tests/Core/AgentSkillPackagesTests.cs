using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using SimpleArchitectureMcp.Server.Core.Cli;
using SimpleArchitectureMcp.Server.Core.Skills;

namespace SimpleArchitectureMcp.Tests.Core;

public sealed partial class AgentSkillPackagesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sam-skills-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex SpecName();

    // A command line in a skill's list: "- `create-issue --project-key ...`".
    [GeneratedRegex(@"^- `([a-z-]+)[ `]", RegexOptions.Multiline)]
    private static partial Regex ListedCommand();

    [Fact]
    public void One_skill_per_domain_following_the_agent_skills_spec()
    {
        var skills = AgentSkillPackages.LoadEmbedded();

        Assert.Equal(SkillCommands.Domains.Order(), skills.Select(s => s.Module).Order());
        foreach (var skill in skills)
        {
            Assert.Matches(SpecName(), skill.Name);
            Assert.InRange(skill.Name.Length, 1, 64);
            Assert.InRange(skill.Description.Length, 1, 1024);
            var md = Encoding.UTF8.GetString(skill.Files.Single(f => f.Path == "SKILL.md").Content);
            Assert.StartsWith("---\n", md.Replace("\r\n", "\n"));
            Assert.Contains(AgentSkillPackages.Marker, md);
            Assert.True(md.Length < 4000, $"{skill.Name}: keep SKILL.md short ({md.Length} chars)");

            // Front matter holds only spec fields.
            var keys = AgentSkillPackages.FrontMatter(md).Keys.Select(k => k.Split('.')[0]).ToHashSet();
            Assert.Subset(new HashSet<string> { "name", "description", "license", "compatibility", "metadata", "allowed-tools" }, keys);

            // Every command the skill lists exists in its domain.
            foreach (Match m in ListedCommand().Matches(md))
            {
                Assert.True(SkillCommands.Find(skill.Module, m.Groups[1].Value) is not null, $"{skill.Name} lists unknown command {m.Groups[1].Value}");
            }
        }
    }

    [Fact]
    public void Wrappers_are_bound_to_their_domain()
    {
        foreach (var skill in AgentSkillPackages.LoadEmbedded())
        {
            var sh = Encoding.UTF8.GetString(skill.Files.Single(f => f.Path == "scripts/run.sh").Content);
            var ps = Encoding.UTF8.GetString(skill.Files.Single(f => f.Path == "scripts/run.ps1").Content);

            Assert.Contains($"domain={skill.Module}\n", sh);
            Assert.Contains($"$domain = '{skill.Module}'", ps);
            Assert.DoesNotContain("__DOMAIN__", sh + ps);
            Assert.DoesNotContain('\r', sh);
            Assert.StartsWith("#!/bin/sh\n", sh);
            Assert.True(skill.Files.Single(f => f.Path == "scripts/run.sh").Executable);
        }
    }

    [Fact]
    public void Install_writes_the_skills_and_replaces_only_its_own_folders()
    {
        var skills = AgentSkillPackages.LoadEmbedded();

        var first = AgentSkillPackages.Install(skills, _dir, "/opt/sam/simple-architecture-mcp", force: false);
        var again = AgentSkillPackages.Install(skills, _dir, null, force: false);

        Assert.All(first, l => Assert.StartsWith("installed ", l));
        Assert.All(again, l => Assert.StartsWith("updated ", l));
        var jira = Path.Combine(_dir, "simple-architecture-jira");
        Assert.True(File.Exists(Path.Combine(jira, "SKILL.md")));
        Assert.False(File.Exists(Path.Combine(jira, "scripts", "executable.txt")));   // replaced as a whole
        if (!OperatingSystem.IsWindows())
        {
            Assert.True(File.GetUnixFileMode(Path.Combine(jira, "scripts", "run.sh")).HasFlag(UnixFileMode.UserExecute));
        }

        var foreign = Path.Combine(_dir, "simple-architecture-github");
        Directory.Delete(foreign, recursive: true);
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(foreign, "SKILL.md"), "---\nname: simple-architecture-github\n---\nmine");
        Assert.Throws<IOException>(() => AgentSkillPackages.Install(skills, _dir, null, force: false));
        Assert.Equal("---\nname: simple-architecture-github\n---\nmine", File.ReadAllText(Path.Combine(foreign, "SKILL.md")));
    }

    [Fact]
    public void Zip_has_a_folder_per_skill_and_the_executable_path_only_when_asked()
    {
        var skills = AgentSkillPackages.LoadEmbedded();

        using var without = new ZipArchive(new MemoryStream(AgentSkillPackages.Zip(skills, null)));
        using var with = new ZipArchive(new MemoryStream(AgentSkillPackages.Zip(skills, "C:\\Tools\\simple-architecture-mcp.exe")));

        Assert.Contains(without.Entries, e => e.FullName == "simple-architecture-jira/SKILL.md");
        Assert.DoesNotContain(without.Entries, e => e.FullName.EndsWith("executable.txt", StringComparison.Ordinal));
        Assert.Equal(skills.Count, with.Entries.Count(e => e.FullName.EndsWith("/scripts/executable.txt", StringComparison.Ordinal)));
        var sh = with.Entries.First(e => e.FullName.EndsWith("/scripts/run.sh", StringComparison.Ordinal));
        Assert.Equal(0b111_101_101, (sh.ExternalAttributes >> 16) & 0x1FF);
    }

    private const string WindowsExe = @"C:\Program Files\SimpleArchitectureMCP\simple-architecture-mcp.exe";

    [Fact]
    public void Windows_skill_without_wrappers_runs_the_executable_directly()
    {
        foreach (var skill in AgentSkillPackages.LoadEmbedded())
        {
            var files = AgentSkillPackages.FilesOf(skill, WindowsExe, wrappers: false).ToList();
            var md = Encoding.UTF8.GetString(files.Single(f => f.Path == "SKILL.md").Content);

            Assert.Equal(["SKILL.md"], files.Select(f => f.Path));   // no .ps1, no .sh, nothing to execute but the exe
            Assert.Contains($"\"{WindowsExe}\" skill {skill.Module} ", md);
            Assert.DoesNotContain("__", md);
            Assert.DoesNotMatch(@"(?m)^\s*(\./)?scripts/run\.(ps1|sh)", md);   // never the primary path
            Assert.Contains("optional wrappers", md);
            Assert.Contains("Never change the PowerShell ExecutionPolicy", md);
            Assert.Contains("never run PowerShell with `-ExecutionPolicy Bypass`", md);
            Assert.Contains("Don't switch to another shell", md);
            Assert.Contains("If running programs isn't allowed here at all, stop and tell the user", md);
        }
    }

    [Fact]
    public void Release_skill_calls_the_program_on_path_and_wrappers_stay_optional()
    {
        foreach (var skill in AgentSkillPackages.LoadEmbedded())
        {
            var files = AgentSkillPackages.FilesOf(skill, null).ToList();
            var md = Encoding.UTF8.GetString(files.Single(f => f.Path == "SKILL.md").Content);

            Assert.Contains($"    simple-architecture-mcp skill {skill.Module} ", md);
            Assert.All(files.Where(f => f.Path.StartsWith("scripts/", StringComparison.Ordinal)), f => Assert.True(f.Wrapper));
            Assert.Contains("OPTIONAL", Encoding.UTF8.GetString(files.Single(f => f.Path == "scripts/run.ps1").Content));
        }

        Assert.Equal("/opt/sam/simple-architecture-mcp", AgentSkillPackages.Command("/opt/sam/simple-architecture-mcp"));
    }

    [Fact]
    public void Install_without_wrappers_writes_no_scripts()
    {
        AgentSkillPackages.Install(AgentSkillPackages.LoadEmbedded(), _dir, WindowsExe, force: false, wrappers: false);

        Assert.Empty(Directory.GetFiles(_dir, "*.ps1", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(_dir, "*.sh", SearchOption.AllDirectories));
        Assert.Contains(WindowsExe, File.ReadAllText(Path.Combine(_dir, "simple-architecture-jira", "SKILL.md")));
    }

    [Fact]
    public void Client_folders_are_under_home_or_the_project()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var client in AgentSkillClients.All)
        {
            Assert.StartsWith(home, AgentSkillClients.Folder(client, null));
            Assert.StartsWith(Path.GetFullPath(_dir), AgentSkillClients.Folder(client, _dir));
        }

        Assert.EndsWith(Path.Combine(".github", "skills"), AgentSkillClients.Folder(AgentSkillClients.Find("copilot")!, _dir));
    }
}
