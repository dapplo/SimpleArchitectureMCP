using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration.Memory;
using Spectre.Console;
using SimpleArchitectureMcp.Server.Core.Modules;
using SimpleArchitectureMcp.Server.Core.Security;
using SimpleArchitectureMcp.Server.Core.Settings;
using SimpleArchitectureMcp.Server.Core.Skills;

namespace SimpleArchitectureMcp.Server.Core.Cli;

/// <summary>
/// A single-system Skill CLI (<c>simple-architecture-jira</c>, ...), installed inside its own skill folder:
/// <code>
/// simple-architecture-jira/      the skill folder, ignored by git (.gitignore: *)
///   SKILL.md                     runs bin/simple-architecture-jira by its full path
///   bin/simple-architecture-jira the program (this one)
///   config.json                  URLs and other settings, no secrets (optional, see <see cref="ConfigFile"/>)
/// </code>
/// or run as it is (a Homebrew install, an extracted download), with its settings in the user's config folder
/// (<c>~/.config/simple-architecture-mcp/jira.json</c>, <c>%APPDATA%\simple-architecture-mcp\jira.json</c>).
/// Tokens go to the operating system's credential store (<see cref="CredentialStore"/>), filed under the base URL
/// they belong to, so a changed URL in config.json finds no token and nothing is sent to another host. Only the user
/// sets them, with <c>config</c> in a terminal; the agent never sees them.
/// </summary>
public static class SingleSkill
{
    public const string ConfigFileName = "config.json";
    public const string BinFolder = "bin";

    private static readonly AsyncLocal<string?> FolderOverride = new();

    /// <summary>Tests: act as if the program were in this skill folder (in the current async flow).</summary>
    internal static void UseFolder(string? folder) => FolderOverride.Value = folder;

    private static readonly AsyncLocal<string?> UserFolderOverride = new();

    /// <summary>Tests: the user's config folder (in the current async flow).</summary>
    internal static void UseUserFolder(string? folder) => UserFolderOverride.Value = folder;

    private static readonly AsyncLocal<bool?> TerminalOverride = new();

    /// <summary>Tests: whether <c>config</c> runs in a terminal (in the current async flow).</summary>
    internal static void UseTerminal(bool? terminal) => TerminalOverride.Value = terminal;

    /// <summary>A person at a terminal: stdin isn't redirected (an agent pipes it).</summary>
    private static bool InTerminal => TerminalOverride.Value ?? !Console.IsInputRedirected;

    private static readonly AsyncLocal<(TextReader Input, TextWriter Output)?> ConsoleOverride = new();

    /// <summary>Tests: answer <c>config</c>'s questions from <paramref name="input"/> (tokens too, one per line).</summary>
    internal static void UseConsole(TextReader? input, TextWriter? output) =>
        ConsoleOverride.Value = input is null || output is null ? null : (input, output);

    private static readonly AsyncLocal<IAnsiConsole?> TerminalUiOverride = new();

    /// <summary>Tests: show <c>config</c>'s terminal UI on this console (Spectre.Console.Testing).</summary>
    internal static void UseTerminalUi(IAnsiConsole? console) => TerminalUiOverride.Value = console;

    /// <summary>The terminal UI where the terminal can show it, else plain lines (<c>--plain</c>, tests, dumb terminals).</summary>
    private static IConfigUi Prompt(bool plain)
    {
        if (TerminalUiOverride.Value is { } ui)
        {
            return new SpectreConfigPrompt(ui);
        }

        if (ConsoleOverride.Value is { } c)
        {
            return new ConfigPrompt(c.Input, c.Output, console: false);
        }

        if (!plain)
        {
            var console = SpectreConfigPrompt.CreateConsole();
            if (SpectreConfigPrompt.Supported(console))
            {
                return new SpectreConfigPrompt(console);
            }
        }

        return new ConfigPrompt(Console.In, new FlushingWriter(Console.Error), console: true);   // prompts show before Enter
    }

    private static readonly AsyncLocal<string?> ProgramOverride = new();

    /// <summary>Tests: the program <c>install</c> copies (in the current async flow).</summary>
    internal static void UseProgram(string? path) => ProgramOverride.Value = path;

    /// <summary>The host for one system: no domain argument, settings from the skill folder and the credential store.</summary>
    public static SkillHost Create(string domain, Action<IServiceCollection, IConfiguration> addModules, IReadOnlyList<CliCommand> commands)
    {
        var self = "simple-architecture-" + domain;
        return new SkillHost(self, addModules, commands)
        {
            Domain = domain,
            Builtins = [SkillCli.Status, Config(self), Install(self)],
            BuildConfiguration = configure => BuildConfiguration(addModules, configure),
            SettingsLocation = _ => $"{ConfigFile()}; tokens: {CredentialStore.Current.Name}",
            ConfigureHint = $"The user runs '{self} config' themselves, in a terminal",
        };
    }

    /// <summary>The skill folder: where SKILL.md is, next to or above this program; else the program's own folder.</summary>
    public static string SkillFolder()
    {
        if (FolderOverride.Value is { } folder)
        {
            return folder;
        }

        var dir = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        if (File.Exists(Path.Combine(dir.FullName, "SKILL.md")))
        {
            return dir.FullName;
        }

        return string.Equals(dir.Name, BinFolder, StringComparison.OrdinalIgnoreCase) && dir.Parent is { } parent
            ? parent.FullName
            : dir.FullName;
    }

    /// <summary>The installed skill folder (SKILL.md next to or above this program), or null when it runs on its own.</summary>
    public static string? InstalledSkillFolder()
    {
        var folder = SkillFolder();
        return FolderOverride.Value is not null || File.Exists(Path.Combine(folder, "SKILL.md")) ? folder : null;
    }

    /// <summary>
    /// The settings file of this program in the user's config folder, next to the server's settings.json
    /// (<c>~/.config/simple-architecture-mcp/jira.json</c>): used when the program isn't installed in a skill folder.
    /// </summary>
    public static string UserConfigFile()
    {
        var folder = UserFolderOverride.Value ?? Path.GetDirectoryName(SettingsStore.DefaultPath())!;
        return Path.Combine(folder, (SkillCli.Host?.Domain ?? "skill") + ".json");
    }

    /// <summary>
    /// The settings file: an installed skill's own config.json when it has one, else the user's file for this program
    /// (shared by the program on PATH and every installed copy). An installed skill without either writes its own.
    /// </summary>
    public static string ConfigFile()
    {
        if (InstalledSkillFolder() is not { } folder)
        {
            return UserConfigFile();
        }

        var own = Path.Combine(folder, ConfigFileName);
        return File.Exists(own) || !File.Exists(UserConfigFile()) ? own : UserConfigFile();
    }

    /// <summary>Credential store entry of a secret setting: one per module setting and base URL.</summary>
    internal static (string Service, string Account) CredentialKey(ModuleDescriptor module, ModuleSetting setting, IConfiguration config)
    {
        var url = config[$"{module.Section}:BaseUrl"];
        var account = Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)
            ? $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath.TrimEnd('/')}".ToLowerInvariant()
            : "default";
        return ($"simple-architecture-mcp/{module.Section}/{setting.Key}", account);
    }

    /// <summary>The modules this program was built with (their settings), without building the services.</summary>
    internal static IReadOnlyList<ModuleDescriptor> Modules(Action<IServiceCollection, IConfiguration> addModules)
    {
        var services = new ServiceCollection();
        addModules(services, new ConfigurationManager());
        return ModuleRegistry.From(services).Modules;
    }

    /// <summary>
    /// The settings file (<see cref="ConfigFile"/>), then the tokens from the credential store, then environment variables (CI). An
    /// appsettings.json in the agent's working directory is never read.
    /// </summary>
    internal static ConfigurationManager BuildConfiguration(Action<IServiceCollection, IConfiguration> addModules, Action<ConfigurationManager>? configure)
    {
        var config = new ConfigurationManager();
        config.AddJsonFile(ConfigFile(), optional: true, reloadOnChange: false);
        configure?.Invoke(config);
        config.AddEnvironmentVariables();

        var secrets = new Dictionary<string, string?>();
        foreach (var module in Modules(addModules))
        {
            foreach (var setting in module.Settings.Where(s => s.Kind == "secret"))
            {
                var key = $"{module.Section}:{setting.Key}";
                if (!string.IsNullOrEmpty(config[key]))
                {
                    continue;   // an environment variable wins
                }

                try
                {
                    var (service, account) = CredentialKey(module, setting, config);
                    if (CredentialStore.Current.Read(service, account) is { } secret)
                    {
                        secrets[key] = secret;
                    }
                }
                catch (CredentialStoreException ex)
                {
                    Console.Error.WriteLine($"warn: {ex.Message}");
                }
            }
        }

        config.Sources.Insert(config.Sources.Count - 1, new MemoryConfigurationSource { InitialData = secrets });
        return config;
    }

    // --- config ------------------------------------------------------------------------------------------------------

    private static CliCommand Config(string self) => new(SkillCli.Verb, "config", "", self,
        "The user sets URL, token and other settings (asks in the terminal, tests the connection). Not for agents.",
        [new("show", CliKind.Bool, "Only show the settings (tokens as set / not set); works without a terminal"),
         new("clear", CliKind.Bool, "Remove the settings and the stored tokens (in a terminal)"),
         new("plain", CliKind.Bool, "Ask line by line instead of the terminal UI (screen readers, simple terminals)")],
        (sp, a, ct) => ConfigAsync(self, sp, a, ct));

    private static async Task<string> ConfigAsync(string self, IServiceProvider sp, CliInvocation a, CancellationToken ct)
    {
        var host = SkillCli.Host;
        var config = sp.GetRequiredService<IConfiguration>();
        var modules = sp.GetRequiredService<ModuleRegistry>().Modules;
        var store = CredentialStore.Current;
        if (a.Bool("show"))
        {
            return Show(modules, config, store);
        }

        if (!InTerminal)
        {
            // --clear too: it deletes the stored tokens, which only the user may do.
            throw new CliUsageException(
                $"'{self} config' {(a.Bool("clear") ? "removes the settings and tokens" : "asks for tokens")}, so the user runs it themselves in a terminal. Agents: don't run it, and never ask for tokens.");
        }

        if (a.Bool("clear"))
        {
            foreach (var module in modules)
            {
                foreach (var setting in module.Settings.Where(s => s.Kind == "secret"))
                {
                    var (service, account) = CredentialKey(module, setting, config);
                    store.Delete(service, account);
                }
            }

            // Named before deleting: once a skill's own config.json is gone, ConfigFile() points at the user's file.
            var removed = ConfigFile();
            File.Delete(removed);
            return $"Removed {removed} and the stored tokens.";
        }

        var file = ConfigFile();
        var root = File.Exists(file) && JsonNode.Parse(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false)) is JsonObject existing ? existing : [];
        var prompt = Prompt(a.Bool("plain"));
        var newSecrets = new List<(ModuleDescriptor Module, ModuleSetting Setting, string Value)>();
        var summary = new List<(string Title, List<(string Label, string Value)> Rows)>();
        var save = false;

        // The plain prompts read the console directly, which Ctrl+C can't interrupt, so it ends the program there;
        // nothing is written before the summary. The terminal UI stops through the token.
        using (var stop = ConsoleOverride.Value is null && TerminalUiOverride.Value is null && !prompt.ObservesCancellation
                   ? ct.Register(() =>
                   {
                       prompt.Stopped();
                       Environment.Exit(CliExit.Cancelled);
                   })
                   : default)
        {
            try
            {
                prompt.Intro(self, file, store.Name);
                var index = 0;
                foreach (var module in modules)
                {
                    prompt.Section(module.Title, ++index, modules.Count);
                    if (root[module.Section] is not JsonObject section)
                    {
                        root[module.Section] = section = [];
                    }

                    var rows = new List<(string, string)>();
                    foreach (var setting in module.Settings.Where(s => s.Kind != "secret"))
                    {
                        var current = section[setting.Key]?.GetValue<string>() ?? config[$"{module.Section}:{setting.Key}"];
                        var value = await prompt.AskAsync(setting, current, ct).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(value))
                        {
                            section.Remove(setting.Key);
                        }
                        else
                        {
                            section[setting.Key] = value.Trim();
                        }

                        rows.Add((setting.Label, !string.IsNullOrWhiteSpace(value) ? value.Trim() : setting.Default is { } d ? $"{d} (default)" : "(not set)"));
                    }

                    // Tokens are filed under the (possibly new) base URL: a token for another URL is never reused.
                    var updated = new ConfigurationManager();
                    updated.AddInMemoryCollection(section.Select(p => KeyValuePair.Create($"{module.Section}:{p.Key}", (string?)p.Value?.GetValue<string>())));
                    foreach (var setting in module.Settings.Where(s => s.Kind == "secret"))
                    {
                        var variable = $"{module.Section}__{setting.Key}";
                        var (service, account) = CredentialKey(module, setting, updated);
                        var saved = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)) ? $"Set by the environment variable {variable}"
                            : store.Read(service, account) is not null ? $"Saved in {store.Name}"
                            : null;
                        var asked = module.SettingHelp?.Invoke(updated.GetSection(module.Section), setting) is { } help ? setting with { Help = help } : setting;
                        var value = await prompt.AskSecretAsync(asked, saved, ct).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(value))
                        {
                            newSecrets.Add((module, setting, value));
                        }

                        rows.Add((setting.Label, value is not null ? $"new, goes to {store.Name}" : saved is null ? "(not set)" : char.ToLowerInvariant(saved[0]) + saved[1..]));
                    }

                    summary.Add((module.Title, rows));
                }

                prompt.Summary(summary);
                save = await prompt.ConfirmAsync("Save these settings?", ct).ConfigureAwait(false);
            }
            catch (ConfigPrompt.StoppedException)
            {
                return "Stopped. Nothing was saved.";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                prompt.Stopped();
                throw;
            }
        }

        if (!save)
        {
            return "Nothing was saved.";
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", ct).ConfigureAwait(false);
        var fresh = BuildConfigurationFromFile(file);
        foreach (var (module, setting, value) in newSecrets)
        {
            var (service, account) = CredentialKey(module, setting, fresh);
            store.Write(service, account, value);
        }

        prompt.Note("Saved. Testing the connection...");
        var (report, ok) = await TestAsync(host, ct).ConfigureAwait(false);
        var text = new StringBuilder($"Saved {file}").Append(newSecrets.Count > 0 ? $"; token(s) in {store.Name}." : ".");
        text.AppendLine().Append(report);
        if (!ok)
        {
            text.AppendLine().Append($"To change a value, run '{self} config' again; Enter keeps the others.");
        }

        return text.ToString();
    }

    private static ConfigurationManager BuildConfigurationFromFile(string file)
    {
        var config = new ConfigurationManager();
        config.AddJsonFile(file, optional: true, reloadOnChange: false);
        return config;
    }

    /// <summary>Builds the services from the saved settings and runs each module's connection test.</summary>
    private static async Task<(string Report, bool Ok)> TestAsync(SkillHost host, CancellationToken ct)
    {
        var config = BuildConfiguration(host.AddModules, null);
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        host.AddModules(services, config);
        await using var sp = services.BuildServiceProvider();
        var lines = new List<string>();
        var ok = true;
        foreach (var module in sp.GetRequiredService<ModuleRegistry>().Modules)
        {
            var status = module.Status(sp);
            if (!status.Active)
            {
                lines.Add($"{module.Title}: not configured ({status.Message}).");
                ok = false;
                continue;
            }

            if (module.Test is null)
            {
                lines.Add($"{module.Title}: {status.Message}");
                continue;
            }

            try
            {
                lines.Add($"{module.Title}: {await module.Test(sp, ct).ConfigureAwait(false)}");
            }
            catch (Exception ex) when (Tools.ErrorText.Describe(ex, module.Title, ct) is { } message)
            {
                lines.Add($"{module.Title}: test failed: {message}");
                ok = false;
            }
        }

        return (string.Join('\n', lines), ok);
    }

    private static string Show(IReadOnlyList<ModuleDescriptor> modules, IConfiguration config, CredentialStore store)
    {
        var text = new StringBuilder($"settings: {ConfigFile()}").AppendLine();
        foreach (var module in modules)
        {
            foreach (var setting in module.Settings)
            {
                var key = $"{module.Section}:{setting.Key}";
                string shown;
                if (setting.Kind != "secret")
                {
                    shown = config[key] is { Length: > 0 } v ? v : "(not set)";
                }
                else if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key.Replace(":", "__", StringComparison.Ordinal))))
                {
                    shown = "set (environment variable)";
                }
                else
                {
                    var (service, account) = CredentialKey(module, setting, config);
                    shown = store.Read(service, account) is null ? "(not set)" : $"set ({store.Name})";
                }

                text.Append(key).Append(" = ").AppendLine(shown);
            }
        }

        return text.ToString().TrimEnd();
    }

    // --- install ----------------------------------------------------------------------------------------------------

    private static CliCommand Install(string self) => new(SkillCli.Verb, "install", "", self,
        "Install this skill (SKILL.md, this program, .gitignore) into a coding agent's skills folder.",
        [new("client", CliKind.Text, "Which agent", Choices: [.. AgentSkillClients.All.Select(c => c.Key)]),
         new("scope", CliKind.Text, "user (all projects) or project", Default: "user", Choices: ["user", "project"]),
         new("project-dir", CliKind.Text, "Project root for --scope project", Default: "."),
         new("dir", CliKind.Text, "Install into this skills folder instead"),
         new("force", CliKind.Bool, "Replace a folder of the same name that isn't ours")],
        (sp, a, ct) => Task.FromResult(InstallSelf(self, a)));

    private static string InstallSelf(string self, CliInvocation a)
    {
        var client = a.Text("client") is { } key ? AgentSkillClients.Find(key) : null;
        if (client is null && a.Text("dir") is not { Length: > 0 })
        {
            throw new CliUsageException("Name the agent with --client, or the skills folder with --dir.");
        }

        var root = a.Text("dir") is { Length: > 0 } dir
            ? Path.GetFullPath(dir)
            : AgentSkillClients.Folder(client!, a.RequiredText("scope") == "project" ? a.RequiredText("project-dir") : null);
        var skill = AgentSkillPackages.LoadEmbedded().FirstOrDefault(s => s.Name == self)
                    ?? throw new InvalidDataException($"{self} has no embedded skill.");
        var folder = Path.Combine(root, skill.Name);
        var existed = Directory.Exists(folder);
        if (existed)
        {
            var skillMd = Path.Combine(folder, "SKILL.md");
            var ours = File.Exists(skillMd) && File.ReadAllText(skillMd).Contains(AgentSkillPackages.Marker, StringComparison.Ordinal);
            if (!ours && !a.Bool("force"))
            {
                throw new IOException($"{folder} exists and is not a simple-architecture-mcp skill. Remove it, or pass --force to replace it.");
            }
        }

        var source = ProgramOverride.Value ?? AgentSkillPackages.ThisExecutable() ?? throw new InvalidOperationException("Run the published program to install it (not 'dotnet run').");
        var program = Path.Combine(folder, BinFolder, Path.GetFileName(source));
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(program), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(source, program, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                                              | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
        }

        foreach (var file in AgentSkillPackages.StandaloneFilesOf(skill, program))
        {
            var path = Path.Combine(folder, file.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, file.Content);
        }

        var command = AgentSkillPackages.Command(program);
        var text = new StringBuilder($"{(existed ? "updated" : "installed")} {skill.Name} | {folder}").AppendLine();
        text.Append(File.Exists(Path.Combine(folder, ConfigFileName)) ? $"Settings kept ({ConfigFileName}). "
            : File.Exists(UserConfigFile()) ? $"Uses your settings in {UserConfigFile()}. "
            : $"Next, in a terminal: {command} config   (URL and token; the token goes to {CredentialStore.Current.Name}). ");
        text.Append("The folder ignores itself in git (.gitignore).");
        if (client is not null)
        {
            text.AppendLine().Append("Start a new ").Append(client.Title).Append(" session to load it. ").Append(client.Activation);
        }

        return text.ToString();
    }
}
