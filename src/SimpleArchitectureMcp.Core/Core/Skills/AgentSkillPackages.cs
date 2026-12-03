using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace SimpleArchitectureMcp.Server.Core.Skills;

/// <summary>A file of a downloadable Agent Skill, relative to the skill's folder (e.g. <c>scripts/run.sh</c>).</summary>
/// <param name="Wrapper">An optional convenience wrapper script (<c>scripts/run.sh</c>, <c>run.ps1</c>); the skill works without it.</param>
public sealed record AgentSkillFile(string Path, byte[] Content, bool Executable = false, bool Wrapper = false);

/// <summary>
/// A downloadable Agent Skill (agentskills.io format) for coding agents without MCP access: a <c>SKILL.md</c> and a
/// wrapper script that runs this executable's Skill CLI for one domain (<c>skill jira …</c>).
/// </summary>
/// <param name="Module">The module whose configuration the skill needs (its registry name), from <c>metadata.module</c>.</param>
public sealed record AgentSkill(string Name, string Description, string Module, IReadOnlyList<AgentSkillFile> Files);

/// <summary>
/// The downloadable Agent Skills embedded under <c>AgentSkills/</c> (resource names <c>agent-skills/&lt;name&gt;/&lt;path&gt;</c>),
/// separate from the MCP skills in <c>Skills/</c>, which describe MCP tools. One wrapper template
/// (<c>agent-skills/_scripts/run.sh</c> and <c>run.ps1</c>) is copied into every skill with its domain filled in, so a
/// skill's wrapper can only reach its own domain.
/// </summary>
public static class AgentSkillPackages
{
    public const string Prefix = "agent-skills/";
    public const string ScriptsFolder = "_scripts";

    /// <summary>Written next to the wrapper on install: the absolute path of the executable to run.</summary>
    public const string ExecutableFile = "scripts/executable.txt";

    /// <summary>Every SKILL.md of ours carries this, so an install only ever replaces folders it wrote.</summary>
    public const string Marker = "simple-architecture-mcp";

    /// <summary>Text blocks shared by every SKILL.md (<c>_shared/execution.md</c> → <c>__EXECUTION__</c>); not copied as files.</summary>
    public const string SharedFolder = "_shared";

    /// <summary>The command a skill runs, filled in per package: <c>&lt;program&gt; skill &lt;domain&gt;</c>, or a single-system CLI's path.</summary>
    public const string RunPlaceholder = "__RUN__";

    /// <summary>How the user configures the module: the settings page, or the single-system CLI's <c>config</c>.</summary>
    public const string ConfigurePlaceholder = "__CONFIGURE__";

    /// <summary>The name to call when no path is known (release zip): found on PATH.</summary>
    public const string DefaultCommand = "simple-architecture-mcp";

    private const string DomainPlaceholder = "__DOMAIN__";
    private const string ExecutionPlaceholder = "__EXECUTION__";

    public static IReadOnlyList<AgentSkill> LoadEmbedded() => Load(typeof(AgentSkillPackages).Assembly);

    internal static IReadOnlyList<AgentSkill> Load(Assembly assembly)
    {
        var byFolder = new SortedDictionary<string, List<AgentSkillFile>>(StringComparer.Ordinal);
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            var path = resource.Replace('\\', '/');
            var slash = path.StartsWith(Prefix, StringComparison.Ordinal) ? path.IndexOf('/', Prefix.Length) : -1;
            if (slash < 0)
            {
                continue;
            }

            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var folder = path[Prefix.Length..slash];
            if (!byFolder.TryGetValue(folder, out var files))
            {
                byFolder[folder] = files = [];
            }

            files.Add(new AgentSkillFile(path[(slash + 1)..], buffer.ToArray()));
        }

        var scripts = byFolder.Remove(ScriptsFolder, out var wrappers) ? wrappers : [];
        var execution = byFolder.Remove(SharedFolder, out var shared) && shared.FirstOrDefault(f => f.Path == "execution.md") is { } block
            ? Encoding.UTF8.GetString(block.Content).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd()
            : string.Empty;
        var skills = new List<AgentSkill>();
        foreach (var (folder, files) in byFolder)
        {
            var skillMd = files.FirstOrDefault(f => f.Path == "SKILL.md") ?? throw new InvalidDataException($"Agent skill {folder} has no SKILL.md.");
            var front = FrontMatter(Encoding.UTF8.GetString(skillMd.Content));
            var name = front.GetValueOrDefault("name") ?? folder;
            var module = front.GetValueOrDefault("metadata.module") ?? throw new InvalidDataException($"Agent skill {folder} has no metadata.module.");
            var all = files.Select(f => f.Path == "SKILL.md"
                ? f with { Content = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(f.Content).Replace(ExecutionPlaceholder, execution, StringComparison.Ordinal)) }
                : f).ToList();
            foreach (var script in scripts)
            {
                var text = Encoding.UTF8.GetString(script.Content).Replace(DomainPlaceholder, module, StringComparison.Ordinal);
                if (script.Path.EndsWith(".sh", StringComparison.Ordinal))
                {
                    text = text.Replace("\r\n", "\n", StringComparison.Ordinal);   // a Windows checkout must not break sh
                }

                all.Add(new AgentSkillFile("scripts/" + script.Path, Encoding.UTF8.GetBytes(text), script.Path.EndsWith(".sh", StringComparison.Ordinal), Wrapper: true));
            }

            skills.Add(new AgentSkill(name, front.GetValueOrDefault("description") ?? string.Empty, module, all));
        }

        return skills;
    }

    /// <summary>
    /// Minimal front matter reader for our own SKILL.md files: top-level <c>key: value</c> pairs and one level of
    /// nesting (<c>metadata.module</c>). Values may be quoted.
    /// </summary>
    internal static Dictionary<string, string> FrontMatter(string markdown)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length == 0 || lines[0].Trim() != "---")
        {
            return result;
        }

        string? parent = null;
        foreach (var line in lines.Skip(1))
        {
            if (line.Trim() == "---")
            {
                break;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0 || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var indented = line.StartsWith(' ') || line.StartsWith('\t');
            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim().Trim('"', '\'');
            if (!indented)
            {
                parent = value.Length == 0 ? key : null;
                if (value.Length > 0)
                {
                    result[key] = value;
                }
            }
            else if (parent is not null)
            {
                result[$"{parent}.{key}"] = value;
            }
        }

        return result;
    }

    /// <summary>
    /// The files of <paramref name="skill"/> as they are written out: SKILL.md names the executable to run directly
    /// (<paramref name="executable"/>, or <see cref="DefaultCommand"/> on PATH); the optional wrappers and
    /// <see cref="ExecutableFile"/> (for them) only when <paramref name="wrappers"/> is set.
    /// </summary>
    public static IEnumerable<AgentSkillFile> FilesOf(AgentSkill skill, string? executable, bool wrappers = true)
    {
        var run = $"{Command(executable)} skill {skill.Module}";
        foreach (var file in skill.Files)
        {
            if (file.Path == "SKILL.md")
            {
                yield return file with { Content = Render(file.Content, run, "on the settings page of simple-architecture-mcp, installed on this computer") };
            }
            else if (wrappers || !file.Wrapper)
            {
                yield return file;
            }
        }

        if (wrappers && executable is not null)
        {
            yield return new AgentSkillFile(ExecutableFile, Encoding.UTF8.GetBytes(executable + "\n"), Wrapper: true);
        }
    }

    /// <summary>
    /// The files of <paramref name="skill"/> for a self-contained skill folder: SKILL.md runs the single-system CLI at
    /// <paramref name="program"/> (inside the folder) and says how the user configures it, plus a <c>.gitignore</c> that
    /// keeps the whole folder (binary, settings) out of the repository. No wrappers.
    /// </summary>
    public static IEnumerable<AgentSkillFile> StandaloneFilesOf(AgentSkill skill, string program)
    {
        var run = Command(program);
        foreach (var file in skill.Files.Where(f => !f.Wrapper))
        {
            yield return file.Path == "SKILL.md"
                ? file with { Content = Render(file.Content, run, $"they run `{run} config` themselves, in a terminal") }
                : file;
        }

        yield return new AgentSkillFile(".gitignore", Encoding.UTF8.GetBytes("# Installed per user (program, settings): never committed.\n*\n"));
    }

    private static byte[] Render(byte[] skillMd, string run, string configure) =>
        Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(skillMd)
            .Replace(RunPlaceholder, run, StringComparison.Ordinal)
            .Replace(ConfigurePlaceholder, configure, StringComparison.Ordinal));

    /// <summary>How SKILL.md writes the program: a bare path, or a quoted one when it contains spaces (<c>"C:\Program Files\…\simple-architecture-mcp.exe"</c>).</summary>
    public static string Command(string? executable) =>
        executable is null ? DefaultCommand : executable.Contains(' ', StringComparison.Ordinal) ? $"\"{executable}\"" : executable;

    /// <summary>A zip with one top-level folder per skill, as clients and claude.ai-style uploads expect.</summary>
    public static byte[] Zip(IEnumerable<AgentSkill> skills, string? executable, bool wrappers = true)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var skill in skills)
            {
                foreach (var file in FilesOf(skill, executable, wrappers))
                {
                    var entry = zip.CreateEntry($"{skill.Name}/{file.Path}", CompressionLevel.Optimal);
                    // Unix mode in the high 16 bits: unzip and most tools then keep run.sh executable.
                    entry.ExternalAttributes = (file.Executable ? 0b111_101_101 : 0b110_100_100) << 16;
                    using var target = entry.Open();
                    target.Write(file.Content);
                }
            }
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// Writes each skill to <c>&lt;root&gt;/&lt;name&gt;/</c>. A folder that is already there is replaced only when its
    /// SKILL.md is one of ours (or <paramref name="force"/>), so an unrelated skill of the same name is never lost.
    /// </summary>
    /// <returns>One line per skill: installed or updated, and where.</returns>
    public static IReadOnlyList<string> Install(IEnumerable<AgentSkill> skills, string root, string? executable, bool force, bool wrappers = true)
    {
        var lines = new List<string>();
        var full = Path.GetFullPath(root);
        foreach (var skill in skills)
        {
            var folder = Path.Combine(full, skill.Name);
            var existed = Directory.Exists(folder) || File.Exists(folder);
            if (existed)
            {
                if (new FileInfo(folder).LinkTarget is not null || new DirectoryInfo(folder).LinkTarget is not null)
                {
                    throw new IOException($"{folder} is a link; remove it first.");
                }

                var skillMd = Path.Combine(folder, "SKILL.md");
                var ours = File.Exists(skillMd) && File.ReadAllText(skillMd).Contains(Marker, StringComparison.Ordinal)
                           && AgentSkillPackages.FrontMatter(File.ReadAllText(skillMd)).GetValueOrDefault("name") == skill.Name;
                if (!ours && !force)
                {
                    throw new IOException($"{folder} exists and is not a simple-architecture-mcp skill. Remove it, or pass --force to replace it.");
                }

                if (File.Exists(folder))
                {
                    File.Delete(folder);
                }
                else
                {
                    Directory.Delete(folder, recursive: true);
                }
            }

            foreach (var file in FilesOf(skill, executable, wrappers))
            {
                var path = Path.Combine(folder, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, file.Content);
                if (file.Executable && !OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                                               | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
            }

            lines.Add($"{(existed ? "updated" : "installed")} {skill.Name} | {folder}");
        }

        return lines;
    }

    /// <summary>
    /// The path of this executable for <see cref="ExecutableFile"/>, or null when running as <c>dotnet …dll</c>
    /// (development), which a wrapper could not start on its own. A Homebrew install gives its version-independent path.
    /// </summary>
    public static string? ThisExecutable()
    {
        var path = Environment.ProcessPath;
        return path is null || string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase)
            ? null
            : StableExecutablePath.For(path);
    }
}
