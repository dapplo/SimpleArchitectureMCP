using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using SimpleArchitectureMcp.Server.Core.Cli;
using SimpleArchitectureMcp.Server.Core.Skills;
using SimpleArchitectureMcp.Tests.Confluence;

namespace SimpleArchitectureMcp.Tests.Core;

public sealed partial class SkillCliTests : IDisposable
{
    private const string Token = "ghp_test_secret_123456";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sam-cli-" + Guid.NewGuid().ToString("N")[..8]);

    public SkillCliTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Run(int Exit, string Stdout, string Stderr)
    {
        public JsonElement Json => JsonDocument.Parse(Stdout).RootElement;
    }

    private async Task<Run> RunAsync(FakeHttp? http, Dictionary<string, string?>? settings, string? stdin, params string[] args)
    {
        var values = new Dictionary<string, string?>
        {
            ["SimpleArchitectureMcp:SettingsFile"] = Path.Combine(_dir, "settings.json"),   // never the real user's settings
        };
        foreach (var (k, v) in settings ?? [])
        {
            values[k] = v;
        }

        using var stdout = new MemoryStream();
        using var stderr = new StringWriter();
        var exit = await SkillCli.RunAsync(args, stdout, stderr, () => new StringReader(stdin ?? string.Empty), null,
            c => c.AddInMemoryCollection(values),
            s =>
            {
                if (http is not null)
                {
                    s.AddSingleton<IHttpClientFactory>(http);
                }
            }, Ct);
        return new Run(exit, Encoding.UTF8.GetString(stdout.ToArray()), stderr.ToString());
    }

    private static Dictionary<string, string?> GitHub(string? policy = null) => new()
    {
        ["GitHub:ApiToken"] = Token,
        ["GitHub:DefaultRepo"] = "o/r",
        ["SimpleArchitectureMcp:SkillCli"] = policy,
    };

    private const string Issue = """
        {"number":5,"title":"Grüße ✓","state":"open","body":"b","user":{"login":"bob"},"labels":[{"name":"bug"}],"assignees":[],
         "comments":0,"created_at":"2026-01-02T10:00:00Z","updated_at":"2026-01-05T10:00:00Z","html_url":"https://github.com/o/r/issues/5"}
        """;

    [Fact]
    public async Task Help_lists_domains_and_exit_codes()
    {
        var run = await RunAsync(null, null, null, "--help");

        Assert.Equal(CliExit.Ok, run.Exit);
        Assert.Contains("jira ", run.Stdout);
        Assert.Contains("Exit codes:", run.Stdout);
    }

    [Fact]
    public async Task Read_command_returns_the_service_text_in_a_json_envelope_as_utf8()
    {
        var http = new FakeHttp(new Uri("https://unused/"));
        var q = Uri.EscapeDataString("repo:o/r is:issue is:open");
        http.On("GET", $"/search/issues?q={q}&per_page=20&sort=updated&order=desc", $$"""{"total_count":1,"items":[{{Issue}}]}""");

        var run = await RunAsync(http, GitHub(), null, "github", "search", "--query", "is:open");

        Assert.Equal(CliExit.Ok, run.Exit);
        Assert.Contains("Grüße ✓", run.Stdout);   // raw UTF-8, not \u escapes
        Assert.True(run.Json.GetProperty("ok").GetBoolean());
        Assert.Equal(1, run.Json.GetProperty("v").GetInt32());
        Assert.Equal("github search", run.Json.GetProperty("command").GetString());
        Assert.StartsWith("#5 | open | Grüße ✓ | bug", run.Json.GetProperty("result").GetString());
    }

    [Fact]
    public async Task Markdown_output_prints_only_the_result()
    {
        var http = new FakeHttp(new Uri("https://unused/"));
        http.On("GET", "/repos/o/r/labels?per_page=100", """[{"name":"bug","description":"Broken"}]""");

        var run = await RunAsync(http, GitHub(), null, "github", "list-labels", "--output", "markdown");

        Assert.Equal(CliExit.Ok, run.Exit);
        Assert.Equal("bug | Broken\n", run.Stdout);
    }

    [Fact]
    public async Task Write_without_confirm_changes_nothing_and_returns_a_preview()
    {
        var http = new FakeHttp(new Uri("https://unused/"));

        var run = await RunAsync(http, GitHub(), null, "github", "create-issue", "--title", "New", "--label", "a", "--label", "b");

        Assert.Equal(CliExit.ConfirmationRequired, run.Exit);
        Assert.Empty(http.Requests);
        Assert.Equal("confirmation_required", run.Json.GetProperty("error").GetProperty("code").GetString());
        var preview = run.Json.GetProperty("preview").GetString()!;
        Assert.Contains("--title New", preview);
        Assert.Contains("--label a, b", preview);
    }

    [Fact]
    public async Task Write_with_confirm_calls_the_service()
    {
        var http = new FakeHttp(new Uri("https://unused/"));
        http.On("POST", "/repos/o/r/issues", Issue, HttpStatusCode.Created);

        var run = await RunAsync(http, GitHub(), "Body from stdin ✓", "github", "create-issue", "--title", "New", "--body", "-", "--confirm");

        Assert.Equal(CliExit.Ok, run.Exit);
        var request = Assert.Single(http.Requests);
        Assert.Equal("Body from stdin ✓", JsonDocument.Parse(request.Body!).RootElement.GetProperty("body").GetString());
        Assert.Contains("o/r#5", run.Json.GetProperty("result").GetString());
    }

    [Fact]
    public async Task Readonly_policy_refuses_writes_but_allows_reads()
    {
        var http = new FakeHttp(new Uri("https://unused/"));
        http.On("GET", "/repos/o/r/labels?per_page=100", "[]");

        var write = await RunAsync(http, GitHub("readonly"), null, "github", "create-issue", "--title", "x", "--confirm");
        var read = await RunAsync(http, GitHub("readonly"), null, "github", "list-labels");

        Assert.Equal(CliExit.Unavailable, write.Exit);
        Assert.Equal("disabled", write.Json.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(CliExit.Ok, read.Exit);
    }

    [Fact]
    public async Task Off_policy_refuses_everything()
    {
        var run = await RunAsync(null, GitHub("off"), null, "github", "list-labels");

        Assert.Equal(CliExit.Unavailable, run.Exit);
        Assert.Equal("disabled", run.Json.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Unconfigured_module_exits_3()
    {
        var run = await RunAsync(null, null, null, "jira", "search", "--query", "x");

        Assert.Equal(CliExit.Unavailable, run.Exit);
        Assert.Equal("not_configured", run.Json.GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("github", "search")]                       // missing --query
    [InlineData("github", "search", "--query", "x", "--qery", "y")]
    [InlineData("github", "search", "--query", "x", "stray")]
    [InlineData("github", "get-issue", "--number", "five")]
    [InlineData("github", "update-issue", "--number", "1", "--state", "deleted")]
    [InlineData("nope")]
    [InlineData("github", "nope")]
    [InlineData("github", "search", "--query", "x", "--output", "yaml")]
    public async Task Bad_arguments_exit_2_without_a_stack_trace(params string[] args)
    {
        var run = await RunAsync(null, GitHub(), null, args);

        Assert.Equal(CliExit.Usage, run.Exit);
        Assert.Equal("usage", run.Json.GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain(" at ", run.Stdout + run.Stderr);
    }

    [Fact]
    public async Task Secrets_in_remote_errors_are_redacted()
    {
        var http = new FakeHttp(new Uri("https://unused/"));
        http.On("GET", "/repos/o/r/issues/5", $$"""{"message":"Bad credentials {{Token}}"}""", HttpStatusCode.Unauthorized);

        var run = await RunAsync(http, GitHub(), null, "github", "get-issue", "--number", "5", "--verbose");

        Assert.Equal(CliExit.Remote, run.Exit);
        Assert.DoesNotContain(Token, run.Stdout + run.Stderr);
        Assert.Contains("[redacted]", run.Json.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task Body_files_in_hidden_folders_are_refused()
    {
        var hidden = Path.Combine(_dir, ".ssh");
        Directory.CreateDirectory(hidden);
        var key = Path.Combine(hidden, "id_ed25519");
        await File.WriteAllTextAsync(key, "PRIVATE", Ct);
        var http = new FakeHttp(new Uri("https://unused/"));

        var run = await RunAsync(http, GitHub(), null, "github", "comment", "--number", "5", "--body-file", key, "--confirm");

        Assert.Equal(CliExit.Usage, run.Exit);
        Assert.Equal("invalid_input", run.Json.GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task Transition_lists_without_confirm_but_needs_it_to_change_status()
    {
        var settings = new Dictionary<string, string?> { ["Jira:BaseUrl"] = "https://jira.example.com", ["Jira:ApiToken"] = Token };

        var change = await RunAsync(new FakeHttp(new Uri("https://unused/")), settings, null, "jira", "transition-issue", "--issue-key", "OPS-1", "--transition", "Done");

        Assert.Equal(CliExit.ConfirmationRequired, change.Exit);
        var list = SkillCommands.Find("jira", "transition-issue")!;
        Assert.False(list.IsWrite!(CliInvocation.Parse(list, ["--issue-key", "OPS-1"], () => TextReader.Null)));
    }

    // "- `create-issue --project-key OPS ...`" in a SKILL.md's operation lists.
    [GeneratedRegex(@"^- `([^`]+)`", RegexOptions.Multiline)]
    private static partial Regex OperationLine();

    [GeneratedRegex(@"\[[^\]]*\](\.\.\.)?")]
    private static partial Regex OptionalPart();

    [GeneratedRegex(@"""([^""]*)""|(\S+)")]
    private static partial Regex ShellWord();

    /// <summary>
    /// The generated Windows skill, without any wrapper script, names the .exe and its operations. Every documented
    /// operation, run the way the skill says (the executable's own argument handling, in process), is understood by the
    /// CLI: no .ps1 file and no shell are involved anywhere on that path.
    /// </summary>
    [Fact]
    public async Task Every_operation_documented_in_a_windows_skill_runs_through_the_executable_alone()
    {
        const string exe = @"C:\Program Files\SimpleArchitectureMCP\simple-architecture-mcp.exe";
        var archi = Path.Combine(_dir, "Archi.exe");
        await File.WriteAllTextAsync(archi, "", Ct);
        var settings = new Dictionary<string, string?>
        {
            ["Confluence:BaseUrl"] = "https://wiki.example.com", ["Confluence:ApiToken"] = Token, ["Confluence:DiagramApps"] = "drawio",
            ["Jira:BaseUrl"] = "https://jira.example.com", ["Jira:ApiToken"] = Token,
            ["GitHub:ApiToken"] = Token, ["GitHub:DefaultRepo"] = "o/r",
            ["Archi:ExecutablePath"] = archi, ["Archi:OutputDirectory"] = Path.Combine(_dir, "out"),
        };

        var ran = 0;
        foreach (var skill in AgentSkillPackages.LoadEmbedded())
        {
            var files = AgentSkillPackages.FilesOf(skill, exe, wrappers: false).ToList();
            Assert.DoesNotContain(files, f => f.Path.EndsWith(".ps1", StringComparison.Ordinal) || f.Path.EndsWith(".sh", StringComparison.Ordinal));
            var md = Encoding.UTF8.GetString(files.Single(f => f.Path == "SKILL.md").Content);
            var prefix = $"\"{exe}\" skill {skill.Module} ";
            Assert.Contains("    " + prefix, md);

            var operations = OperationLine().Matches(md.Split("How to run it:")[0]).Select(m => m.Groups[1].Value).ToList();
            if (skill.Module == "migration")
            {
                operations.Add("migrate-issues --target o/r --issue OPS-1 --limit 5");   // its steps are prose
            }

            foreach (var operation in operations)
            {
                var args = new List<string> { skill.Module };
                args.AddRange(ShellWord().Matches(OptionalPart().Replace(operation, " ")).Select(t => t.Groups[1].Success ? t.Groups[1].Value : t.Groups[2].Value));
                var run = await RunAsync(new FakeHttp(new Uri("https://unused/")), settings, null, [.. args]);

                var code = run.Exit == CliExit.Ok ? "ok" : run.Json.GetProperty("error").GetProperty("code").GetString();
                Assert.True(code is not ("usage" or "internal" or "not_configured" or "unavailable"),
                    $"{prefix}{operation} -> exit {run.Exit}: {run.Stdout}");
                ran++;
            }
        }

        Assert.True(ran >= 20, $"only {ran} operations found in the skills");
    }

    [Fact]
    public void Every_command_names_an_existing_mcp_tool_and_unique_options()
    {
        var tools = typeof(SimpleArchitectureMcp.Server.Modules.Jira.JiraTools).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods())
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .Where(n => n is not null)
            .ToHashSet();

        foreach (var command in SkillCommands.All)
        {
            Assert.Contains(command.Tool, tools);
            Assert.Equal(command.Options.Count, command.Options.Select(o => o.Name).Distinct().Count());
            Assert.Matches("^[a-z][a-z-]*$", command.Name);
            Assert.All(command.Options, o => Assert.Matches("^[a-z][a-z-]*$", o.Name));
        }

        Assert.Equal(SkillCommands.All.Count, SkillCommands.All.Select(c => c.FullName).Distinct().Count());
    }

    [Fact]
    public void Parser_handles_equals_bools_lists_and_files()
    {
        var command = SkillCommands.Find("archi", "create-model")!;

        var a = CliInvocation.Parse(command, ["--model-file=m.json", "--no-render", "--overwrite"], () => TextReader.Null);

        Assert.False(a.Bool("render"));
        Assert.True(a.Bool("overwrite"));
        Assert.Contains(a.Given(), g => g == ("model-file", "m.json"));

        var defaults = CliInvocation.Parse(command, ["--model", "{}"], () => TextReader.Null);
        Assert.True(defaults.Bool("render"));
    }
}
