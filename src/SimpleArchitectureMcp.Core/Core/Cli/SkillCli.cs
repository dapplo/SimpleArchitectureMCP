using System.Text;
using SimpleArchitectureMcp.Server.Core.Modules;
using SimpleArchitectureMcp.Server.Core.Security;
using SimpleArchitectureMcp.Server.Core.Settings;
using SimpleArchitectureMcp.Server.Core.Skills;
using SimpleArchitectureMcp.Server.Core.Tools;

namespace SimpleArchitectureMcp.Server.Core.Cli;

/// <summary>
/// <c>simple-architecture-mcp skill …</c>: a supported, non-interactive command-line interface to selected
/// capabilities, for Agent Skills in coding agents that cannot (or may not) use MCP. It is not an MCP client or proxy:
/// it builds the same module services as the server (<see cref="SkillHost.AddModules"/>), runs one command and exits.
/// Credentials stay in the product's own settings; results go to stdout as one JSON object (or Markdown), logs to
/// stderr, and every remote write needs <c>--confirm</c>. See docs/skills.md.
/// </summary>
public static class SkillCli
{
    public const string Verb = "skill";

    /// <summary><c>SimpleArchitectureMcp:SkillCli</c>: <c>on</c> (default), <c>readonly</c> (no remote writes) or <c>off</c>.</summary>
    public const string PolicyKey = "SimpleArchitectureMcp:SkillCli";

    /// <summary>Which program this is and which modules it has; set by the entry point before <see cref="RunAsync(string[])"/>.</summary>
    private static SkillHost _host = null!;
    private static readonly AsyncLocal<SkillHost?> ScopedHost = new();

    /// <summary>What this program offers: set once at startup.</summary>
    public static SkillHost Host { get => ScopedHost.Value ?? _host; set => _host = value; }

    /// <summary>Tests: another host in the current async flow (call it in the test itself).</summary>
    internal static void UseHost(SkillHost? host) => ScopedHost.Value = host;

    private static string Self => Host.Self;

    private static readonly AsyncLocal<IProgress<WorkProgress>?> ScopedProgress = new();

    /// <summary>
    /// Progress for long commands (exports): a status line on stderr when it is a terminal, else null, so an agent that
    /// runs the command gets only the result.
    /// </summary>
    public static IProgress<WorkProgress>? Progress { get => ScopedProgress.Value; internal set => ScopedProgress.Value = value; }

    /// <summary>Entry point from Program.cs. Console output is UTF-8 (a Windows console is switched to it for the run); anything a library writes to Console.Out goes to stderr.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        using var codePage = ConsoleText.UseUtf8();   // before SetOut: a Windows console shows the UTF-8 we write
        var stdout = Console.OpenStandardOutput();
        SecretRedactor redactor = SecretRedactor.None;
        var stderr = new RedactingWriter(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true }, () => redactor);
        Console.SetOut(stderr);
        Console.SetError(stderr);

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        var progress = TerminalProgress.ForConsole(stderr);
        Progress = progress;
        try
        {
            return await RunAsync(args, stdout, stderr, () => new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)),
                r => redactor = r, configure: null, services: null, cts.Token, progress).ConfigureAwait(false);
        }
        finally
        {
            progress?.Clear();
            await stderr.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <param name="useRedactor">Receives the redactor once configuration is known (so stderr can use it too).</param>
    /// <param name="configure">Tests: extra configuration sources, added last.</param>
    /// <param name="services">Tests: replace services (e.g. HTTP handlers) before the provider is built.</param>
    internal static async Task<int> RunAsync(string[] args, Stream stdout, TextWriter stderr, Func<TextReader> stdin,
        Action<SecretRedactor>? useRedactor, Action<ConfigurationManager>? configure, Action<IServiceCollection>? services, CancellationToken ct,
        TerminalProgress? progress = null)
    {
        var redactor = SecretRedactor.None;
        stderr = new RedactingWriter(stderr, () => redactor);   // --verbose details and errors, not only logs
        Globals global;
        try
        {
            global = Globals.Extract(args);
        }
        catch (CliUsageException ex)
        {
            CliOutput.Write(stdout, stderr, CliResult.Fail(CliExit.Usage, null, "usage", ex.Message), markdown: false, SecretRedactor.None);
            return CliExit.Usage;
        }

        CliResult result;
        try
        {
            result = await DispatchAsync(global, stdout, stderr, stdin, configure, services, r =>
            {
                redactor = r;
                useRedactor?.Invoke(r);
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = Map(ex, null, global.Verbose, stderr, ct);
        }

        if (result.Exit == CliExit.Ok && result.Command == HelpCommand)
        {
            // Help is for reading: plain text in both output modes.
            stdout.Write(Encoding.UTF8.GetBytes(result.Result + "\n"));
            stdout.Flush();
            return CliExit.Ok;
        }

        progress?.Clear();   // the status line goes before the result is printed

        // config and install are run by the user in a terminal: plain text, not the agents' JSON.
        var forPeople = Host.Domain is not null && result.Command is "config" or "install";
        CliOutput.Write(stdout, stderr, result, global.Markdown || forPeople, redactor);
        await stderr.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        return result.Exit;
    }

    private const string HelpCommand = "help";

    private static async Task<CliResult> DispatchAsync(Globals global, Stream stdout, TextWriter stderr, Func<TextReader> stdin,
        Action<ConfigurationManager>? configure, Action<IServiceCollection>? replace, Action<SecretRedactor> useRedactor, CancellationToken ct)
    {
        var rest = global.Rest;
        if (rest.Count == 0 || rest[0] is "help")
        {
            return Help(GeneralHelp());
        }

        var config = Host.BuildConfiguration?.Invoke(configure) ?? BuildConfiguration(configure);
        var policy = (config[PolicyKey] ?? "on").Trim().ToLowerInvariant();
        if (policy is not ("on" or "readonly" or "off"))
        {
            return CliResult.Fail(CliExit.Usage, null, "invalid_setting", $"{PolicyKey} must be on, readonly or off, not '{policy}'.");
        }

        // Built-ins (not reachable through a skill's wrapper, which always passes its own domain first).
        var builtin = Host.Builtins.FirstOrDefault(b => b.Name.Equals(rest[0], StringComparison.OrdinalIgnoreCase));
        CliCommand? command;
        IReadOnlyList<string> options;
        if (builtin is not null)
        {
            command = builtin;
            options = [.. rest.Skip(1)];
        }
        else if (Host.Domain is { } only)
        {
            // A single-system CLI: simple-architecture-jira search … (no domain argument).
            if (rest[0].StartsWith("--", StringComparison.Ordinal))
            {
                return global.Help ? Help(GeneralHelp()) : throw new CliUsageException($"Name a command. See '{Self} --help'.");
            }

            command = Host.Find(only, rest[0])
                      ?? throw new CliUsageException($"Unknown command '{rest[0]}'. Commands: {string.Join(", ", Host.Commands.Select(c => c.Name))}; also {string.Join(", ", Host.Builtins.Select(b => b.Name))}.");
            options = [.. rest.Skip(1)];
        }
        else
        {
            var domain = rest[0].ToLowerInvariant();
            if (!Host.Domains.Contains(domain))
            {
                throw new CliUsageException($"Unknown domain or command '{rest[0]}'. Domains: {string.Join(", ", Host.Domains)}; also {string.Join(", ", Host.Builtins.Select(b => b.Name))}. See '{Self} --help'.");
            }

            if (rest.Count == 1 || rest[1].StartsWith("--", StringComparison.Ordinal))
            {
                return global.Help || rest.Count == 1 ? Help(DomainHelp(domain)) : throw new CliUsageException($"Name a command: {Self} {domain} <command>. See '{Self} {domain} --help'.");
            }

            command = Host.Find(domain, rest[1])
                      ?? throw new CliUsageException($"Unknown command '{domain} {rest[1]}'. Commands: {string.Join(", ", Host.Commands.Where(c => c.Domain == domain).Select(c => c.Name))}.");
            options = [.. rest.Skip(2)];
        }

        if (global.Help)
        {
            return Help(CommandHelp(command));
        }

        if (policy == "off")
        {
            return CliResult.Fail(CliExit.Unavailable, Shown(command), "disabled",
                $"The Skill CLI is turned off ({PolicyKey}=off), usually by an administrator. Don't work around it.");
        }

        var invocation = CliInvocation.Parse(command, options, stdin);

        var collection = new ServiceCollection();
        collection.AddSingleton<IConfiguration>(config);
        collection.AddLogging(b =>
        {
            b.AddProvider(new StderrLoggerProvider());   // stdout is for results only; stderr goes through the redactor
            b.SetMinimumLevel(global.Verbose ? LogLevel.Information : LogLevel.Warning);
        });
        Host.AddModules(collection, config);   // same services as the MCP tools; no MCP SDK, no transport
        replace?.Invoke(collection);

        await using var sp = collection.BuildServiceProvider();
        var registry = sp.GetRequiredService<ModuleRegistry>();
        useRedactor(SecretRedactor.From(config, registry.Modules));

        try
        {
            return await RunCommandAsync(command, invocation, sp, registry, config, policy, global, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return Map(ex, command, global.Verbose, stderr, ct);
        }
    }

    private static async Task<CliResult> RunCommandAsync(CliCommand command, CliInvocation invocation, IServiceProvider sp, ModuleRegistry registry,
        IConfiguration config, string policy, Globals global, CancellationToken ct)
    {
        if (command.Domain == Verb)
        {
            return CliResult.Success(Shown(command), await command.Run(sp, invocation, ct).ConfigureAwait(false));
        }

        if (registry.Modules.FirstOrDefault(m => command.Tool.StartsWith(m.ToolPrefix, StringComparison.Ordinal)) is { } module
            && module.Status(sp) is { Active: false } status)
        {
            return CliResult.Fail(CliExit.Unavailable, Shown(command), "not_configured",
                $"{module.Title} is not configured ({status.Message}). {Host.ConfigureHint}; never ask for tokens.");
        }

        if (await registry.ToolUnavailableAsync(command.Tool, sp, ct).ConfigureAwait(false) is { } why)
        {
            return CliResult.Fail(CliExit.Unavailable, Shown(command), "unavailable", why);
        }

        if (command.IsWrite?.Invoke(invocation) == true)
        {
            if (policy == "readonly")
            {
                return CliResult.Fail(CliExit.Unavailable, Shown(command), "disabled",
                    $"Writes are turned off ({PolicyKey}=readonly). Only read commands work.");
            }

            if (!global.Confirm)
            {
                var preview = command.Preview is null ? DefaultPreview(invocation) : await command.Preview(sp, invocation, ct).ConfigureAwait(false);
                return CliResult.Fail(CliExit.ConfirmationRequired, Shown(command), "confirmation_required",
                    $"Nothing was changed. This command writes to {command.Service}: show the user the preview, and only after they agree, run it again with --confirm.",
                    preview);
            }
        }

        return CliResult.Success(Shown(command), await command.Run(sp, invocation, ct).ConfigureAwait(false));
    }

    private static string DefaultPreview(CliInvocation invocation)
    {
        var text = new StringBuilder("Would run ").Append(Shown(invocation.Command));
        foreach (var (name, value) in invocation.Given())
        {
            var shown = value.Length > 120 ? value[..117] + "..." : value;
            text.Append("\n  --").Append(name).Append(' ').Append(shown.Replace('\n', ' '));
        }

        return text.ToString();
    }

    /// <summary>Maps a failure to an exit code and a short message; stack traces only with --verbose.</summary>
    internal static CliResult Map(Exception ex, CliCommand? command, bool verbose, TextWriter stderr, CancellationToken ct)
    {
        var name = command is null ? null : Shown(command);
        if (ex is CliUsageException)
        {
            return CliResult.Fail(CliExit.Usage, name, "usage", ex.Message);
        }

        if (ex is OperationCanceledException && ct.IsCancellationRequested)
        {
            return CliResult.Fail(CliExit.Cancelled, name, "cancelled", "Cancelled.");
        }

        if (ex is INotConfiguredError)
        {
            return CliResult.Fail(CliExit.Unavailable, name, "not_configured", ex.Message);
        }

        if (verbose)
        {
            stderr.WriteLine(ex.ToString());
        }

        if (ErrorText.Describe(ex, command?.Service ?? "simple-architecture-mcp", ct) is not { } message)
        {
            return CliResult.Fail(CliExit.Internal, name, "internal",
                $"Unexpected error ({ex.GetType().Name}). Run again with --verbose for details on stderr.");
        }

        return ex switch
        {
            HttpIOException => CliResult.Fail(CliExit.Remote, name, "remote_error", message),
            ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException
                => CliResult.Fail(CliExit.Usage, name, "invalid_input", message),
            TimeoutException or OperationCanceledException
                => CliResult.Fail(CliExit.Remote, name, "timeout", message),
            _ => CliResult.Fail(CliExit.Remote, name, "remote_error", message),
        };
    }

    /// <summary>appsettings.json next to the executable, the per-user settings file, then environment variables, as for the server.</summary>
    internal static ConfigurationManager BuildConfiguration(Action<ConfigurationManager>? configure)
    {
        var config = new ConfigurationManager();
        // Only the executable's own folder: an appsettings.json in the agent's working directory (a cloned repository)
        // must not redirect requests that carry the user's tokens.
        config.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true, reloadOnChange: false);
        config.AddEnvironmentVariables();
        configure?.Invoke(config);   // tests: before the settings file, so they can point it elsewhere
        SettingsStore.AddTo(config);
        return config;
    }

    /// <summary>The command's name in output: without the domain in a single-system CLI.</summary>
    private static string Shown(CliCommand command) => Host.Domain is not null ? command.Name : command.FullName;

    // --- built-in commands ------------------------------------------------------------------------------------------

    /// <summary><c>status</c>: shared by every host.</summary>
    public static CliCommand Status => new(Verb, "status", "", "simple-architecture-mcp", "Which modules are configured, and whether writes are allowed.", [], StatusAsync);

    /// <summary>The full program's built-ins: status, install and package (every module's skills).</summary>
    internal static CliCommand[] FullBuiltins() =>
    [
        Status,
        new(Verb, "install", "", "simple-architecture-mcp",
            "Install the Agent Skills of the configured modules into a coding agent's skills folder.",
            [new("client", CliKind.Text, "Which agent", Required: true, Choices: [.. AgentSkillClients.All.Select(c => c.Key)]),
             new("scope", CliKind.Text, "user (all projects) or project", Default: "user", Choices: ["user", "project"]),
             new("project-dir", CliKind.Text, "Project root for --scope project", Default: "."),
             new("with-executable-path", CliKind.Bool, "--scope project: write this executable's path instead of calling it on PATH (for this machine only)"),
             new("dir", CliKind.Text, "Install into this skills folder instead"),
             new("all", CliKind.Bool, "Also skills of modules that aren't configured"),
             new("force", CliKind.Bool, "Replace a folder of the same name that isn't ours"),
             new("wrappers", CliKind.Bool, "Include the optional scripts/run.sh and run.ps1 wrappers", Default: "true")],
            InstallAsync),
        new(Verb, "package", "", "simple-architecture-mcp", "Write the Agent Skills to a .zip (one folder per skill).",
            [new("out", CliKind.Text, ".zip file, or folder", Required: true),
             new("all", CliKind.Bool, "Also skills of modules that aren't configured"),
             new("with-executable-path", CliKind.Bool, "Write this executable's path into each skill (for this machine only)"),
             new("wrappers", CliKind.Bool, "Include the optional scripts/run.sh and run.ps1 wrappers", Default: "true")],
            PackageAsync),
    ];

    private static Task<string> StatusAsync(IServiceProvider sp, CliInvocation _, CancellationToken ct)
    {
        var config = sp.GetRequiredService<IConfiguration>();
        var registry = sp.GetRequiredService<ModuleRegistry>();
        var text = new StringBuilder();
        text.Append("skill cli: ").Append((config[PolicyKey] ?? "on").Trim().ToLowerInvariant()).AppendLine();
        foreach (var m in registry.Modules)
        {
            var status = m.Status(sp);
            text.Append(m.Name).Append(" | ").Append(status.Active ? "active" : "inactive").Append(" | ").Append(status.Message).AppendLine();
        }

        text.Append("settings: ").Append(Host.SettingsLocation?.Invoke(config)
            ?? (config["SimpleArchitectureMcp:SettingsFile"] is { Length: > 0 } p ? Path.GetFullPath(p) : SettingsStore.DefaultPath()));
        return Task.FromResult(text.ToString());
    }

    private static IReadOnlyList<AgentSkill> Selected(IServiceProvider sp, bool all)
    {
        var skills = AgentSkillPackages.LoadEmbedded();
        if (all)
        {
            return skills;
        }

        var active = sp.GetRequiredService<ModuleRegistry>().ActiveModules(sp).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var chosen = skills.Where(s => active.Contains(s.Module)).ToList();
        return chosen.Count > 0
            ? chosen
            : throw new CliNotConfiguredException("No module is configured yet, so no skill would work. Configure one on the settings page first, or pass --all.");
    }

    private static Task<string> InstallAsync(IServiceProvider sp, CliInvocation a, CancellationToken ct)
    {
        var client = AgentSkillClients.Find(a.RequiredText("client"))!;
        var project = a.Text("dir") is not { Length: > 0 } && a.RequiredText("scope") == "project";
        var folder = a.Text("dir") is { Length: > 0 } dir
            ? Path.GetFullPath(dir)
            : AgentSkillClients.Folder(client, project ? a.RequiredText("project-dir") : null);
        // Skills in a repository are committed and used on other machines, so they call the program by name on PATH.
        var executable = project && !a.Bool("with-executable-path") ? null : AgentSkillPackages.ThisExecutable();
        var lines = AgentSkillPackages.Install(Selected(sp, a.Bool("all")), folder, executable, a.Bool("force"), a.Bool("wrappers"));
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            text.AppendLine(line);
        }

        text.Append(executable is null
            ? project
                ? "The skills call simple-architecture-mcp on PATH, so they work for everyone who clones the repository and has it on PATH."
                : "Note: running from a development build, so the skills call simple-architecture-mcp on PATH."
            : $"The skills run {executable} directly; no script is needed.");
        text.AppendLine().Append("Start a new ").Append(client.Title).Append(" session to load them. ").Append(client.Activation);
        return Task.FromResult(text.ToString());
    }

    private static async Task<string> PackageAsync(IServiceProvider sp, CliInvocation a, CancellationToken ct)
    {
        var file = LocalSavePath.Validate(a.RequiredText("out"), "simple-architecture-mcp-skills.zip", [".zip"], "--out");
        var skills = Selected(sp, a.Bool("all"));
        var zip = AgentSkillPackages.Zip(skills, a.Bool("with-executable-path") ? AgentSkillPackages.ThisExecutable() : null, a.Bool("wrappers"));
        Directory.CreateDirectory(file.DirectoryName!);
        await File.WriteAllBytesAsync(file.FullName, zip, ct).ConfigureAwait(false);
        return $"{file.FullName} ({Math.Max(1, zip.Length / 1024)} KB): {string.Join(", ", skills.Select(s => s.Name))}";
    }

    // --- help -------------------------------------------------------------------------------------------------------

    private static CliResult Help(string text) => CliResult.Success(HelpCommand, text);

    internal static string GeneralHelp()
    {
        if (Host.Domain is not null)
        {
            return SingleHelp();
        }

        var text = new StringBuilder();
        text.AppendLine("simple-architecture-mcp skill: command-line interface for Agent Skills (coding agents without MCP).");
        text.AppendLine();
        text.AppendLine($"Usage: {Self} <domain> <command> [--option value]... [--confirm] [--output json|markdown] [--verbose]");
        text.AppendLine($"       {Self} <domain> [<command>] --help");
        text.AppendLine();
        text.AppendLine("Domains:");
        foreach (var domain in Host.Domains)
        {
            text.Append("  ").Append(domain.PadRight(11)).AppendLine(string.Join(", ", Host.Commands.Where(c => c.Domain == domain).Select(c => c.Name)));
        }

        text.AppendLine();
        text.AppendLine("Other:");
        foreach (var b in Host.Builtins)
        {
            text.Append("  ").Append(b.Name.PadRight(11)).AppendLine(b.Summary);
        }

        text.AppendLine();
        text.AppendLine("Output: one JSON object on stdout, {\"v\":1,\"ok\":true,\"command\":…,\"result\":\"…\"} or");
        text.AppendLine("{\"v\":1,\"ok\":false,…,\"error\":{\"code\":…,\"message\":…}}. --output markdown prints only the result text. Logs go to stderr.");
        text.AppendLine("Writes change nothing without --confirm: they exit 4 with a preview. Credentials come from the settings page, never from arguments.");
        text.Append(ExitCodes);
        return text.ToString();
    }

    private const string ExitCodes =
        "Exit codes: 0 ok, 1 internal error, 2 bad arguments or input, 3 not configured / unavailable / disabled, 4 needs --confirm, 5 remote system failed, 130 cancelled.";

    /// <summary>Help of a single-system CLI: its commands, then its built-ins.</summary>
    private static string SingleHelp()
    {
        var text = new StringBuilder();
        text.AppendLine($"Usage: {Self} <command> [--option value]... [--confirm] [--output json|markdown] [--verbose]");
        text.AppendLine($"       {Self} <command> --help");
        text.AppendLine();
        text.AppendLine("Commands:");
        foreach (var c in Host.Commands)
        {
            text.Append("  ").Append(c.Name.PadRight(17)).Append(c.IsWrite is null ? string.Empty : "[write] ").AppendLine(c.Summary);
        }

        text.AppendLine();
        foreach (var b in Host.Builtins)
        {
            text.Append("  ").Append(b.Name.PadRight(17)).AppendLine(b.Summary);
        }

        text.AppendLine();
        text.AppendLine("Output: one JSON object on stdout ({\"v\":1,\"ok\":…}); --output markdown prints only the result text. Logs go to stderr.");
        text.AppendLine($"Writes change nothing without --confirm: they exit 4 with a preview. Credentials: '{Self} config', run by the user in a terminal.");
        text.Append(ExitCodes);
        return text.ToString();
    }

    internal static string DomainHelp(string domain)
    {
        var text = new StringBuilder($"{Self} {domain} <command> [--option value]...").AppendLine().AppendLine();
        foreach (var c in Host.Commands.Where(c => c.Domain == domain))
        {
            text.Append("  ").Append(c.Name.PadRight(17)).Append(c.IsWrite is null ? string.Empty : "[write] ").AppendLine(c.Summary);
        }

        return text.Append($"\n'{Self} {domain} <command> --help' shows its options.").ToString();
    }

    internal static string CommandHelp(CliCommand command)
    {
        var self = command.Domain == Verb || Host.Domain is not null ? $"{Self} {command.Name}" : $"{Self} {command.FullName}";
        var text = new StringBuilder(self).Append(command.IsWrite is null ? string.Empty : " (writes: needs --confirm)").Append(": ")
            .AppendLine(command.Summary);
        foreach (var o in command.Options)
        {
            var form = o.Kind switch
            {
                CliKind.Bool => $"--{o.Name}",
                CliKind.List => $"--{o.Name} <value>...",
                CliKind.LongText => $"--{o.Name} <text>|- | --{o.Name}-file <path>",
                CliKind.Int => $"--{o.Name} <n>",
                _ => $"--{o.Name} <value>",
            };
            text.Append("  ").Append(form.PadRight(30)).Append(' ').Append(o.Help);
            if (o.Required)
            {
                text.Append(" (required)");
            }

            if (o.Default is not null)
            {
                text.Append(" (default ").Append(o.Default).Append(')');
            }

            text.AppendLine();
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>Options that apply to every command, wherever they appear on the command line.</summary>
    private sealed record Globals(IReadOnlyList<string> Rest, bool Markdown, bool Confirm, bool Verbose, bool Help)
    {
        public static Globals Extract(string[] args)
        {
            var rest = new List<string>();
            bool markdown = false, confirm = false, verbose = false, help = false;
            for (var i = 0; i < args.Length; i++)
            {
                var a = args[i];
                switch (a.ToLowerInvariant())
                {
                    case "--confirm":
                        confirm = true;
                        break;
                    case "--verbose":
                        verbose = true;
                        break;
                    case "--help" or "-h" or "-?":
                        help = true;
                        break;
                    case "--output" when i + 1 < args.Length:
                        markdown = Output(args[++i]);
                        break;
                    case var s when s.StartsWith("--output=", StringComparison.Ordinal):
                        markdown = Output(a["--output=".Length..]);
                        break;
                    default:
                        rest.Add(a);
                        break;
                }
            }

            if (help && rest.Count == 0)
            {
                rest.Add("help");
            }

            return new Globals(rest, markdown, confirm, verbose, help);
        }

        private static bool Output(string value) => value.ToLowerInvariant() switch
        {
            "json" => false,
            "markdown" or "md" or "text" => true,
            _ => throw new CliUsageException($"--output must be json or markdown, not '{value}'."),
        };
    }
}

/// <summary>Nothing to work with yet (no module configured). Exit code 3.</summary>
public sealed class CliNotConfiguredException(string message) : InvalidOperationException(message), INotConfiguredError;

/// <summary>The program running the Skill CLI: its command name and the modules it was built with.</summary>
/// <param name="Self">How users call it, e.g. <c>simple-architecture-mcp skill</c>.</param>
/// <param name="AddModules">Registers the module services (no MCP tools).</param>
/// <param name="Commands">The commands of those modules (<see cref="SkillCommands"/>).</param>
public sealed record SkillHost(string Self, Action<IServiceCollection, IConfiguration> AddModules, IReadOnlyList<CliCommand> Commands)
{
    /// <summary>simple-architecture-mcp with every module.</summary>
    public static SkillHost All => new("simple-architecture-mcp skill", CoreModules.AddAll, SkillCommands.All) { Builtins = SkillCli.FullBuiltins() };

    /// <summary>Set for a single-system CLI (<c>simple-architecture-jira</c>): its commands need no domain argument.</summary>
    public string? Domain { get; init; }

    /// <summary>Commands of the program itself (status, install, ...).</summary>
    public IReadOnlyList<CliCommand> Builtins { get; init; } = [SkillCli.Status];

    /// <summary>Where settings come from; null: appsettings.json next to the executable, the settings file, environment.</summary>
    public Func<Action<ConfigurationManager>?, ConfigurationManager>? BuildConfiguration { get; init; }

    /// <summary>For <c>status</c>: where the settings are; null: the settings file.</summary>
    public Func<IConfiguration, string>? SettingsLocation { get; init; }

    /// <summary>What a not_configured error tells the agent to tell the user.</summary>
    public string ConfigureHint { get; init; } = "The user sets it up on the simple-architecture-mcp settings page";

    public IEnumerable<string> Domains => Commands.Select(c => c.Domain).Distinct();

    public CliCommand? Find(string domain, string name) =>
        Commands.FirstOrDefault(c => c.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase) && c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
